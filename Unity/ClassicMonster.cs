using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;
using UnityEngine.AI;
using Random = System.Random;

namespace DoomLoader.Unity
{
    /// <summary>
    /// A Doom monster as Doom drew and ran it: 8-rotation sprites, Doom's health, speed, pain chance, attacks
    /// (hitscan rays with puffs, fireballs, rockets, bites, the lost soul's charge), reaction time, retaliation when
    /// hurt, infighting, sight/sound wake-ups, blood and death animations.
    /// It walks the level's NavMesh; H3VR2 bullets and fragments hurt it through IGetHit, melee through IGetBluntHit.
    /// </summary>
    public sealed class ClassicMonster : MonoBehaviour, Footlong.Ballistics.IGetHit, Footlong.IGetBluntHit
    {
        // ------------------------------------------------------------------ shared level context (set by MonsterManager)

        public static readonly List<ClassicMonster> All = new List<ClassicMonster>();
        public static SpriteIndex Sprites;
        public static AmmoSystem Ammo;
        public static ManualLogSource Log;
        public static DoomMap Map;
        public static LevelGeometryBuilder Builder;
        public static Transform Root;
        public static float S = 1f / 32f;
        public static int Layer;
        public static readonly ClassicRules.DamageTuning Tuning = new ClassicRules.DamageTuning();
        public static int HitsToLog = 20; // calibration: the first hits each level are logged with their raw energy
        public static Func<int, float> CeilingOf;   // sector -> current ceiling (doors move)
        public static SoundFlood Flood;
        private static readonly Random Rng = new Random();
        private static float _lastAlert = -10f;
        private static readonly FrameStep[] ChargeLoop = FrameStep.Parse("C4*,D4*");
        private static readonly FrameStep[] VileHeal = FrameStep.Parse("[10*,\\10*,]10*"); // S_VILE_HEAL1-3

        public ClassicDef Def;
        public int ThingIndex;
        public bool Ambush;
        public bool IsDead { get; private set; }
        /// <summary>When H3VR2's ballistics last delivered a hit (ShotCheck's backup hitscan skips those shots).</summary>
        public float LastHitTime = -100f;
        /// <summary>ShotCheck applied this shot instantly; H3VR2's own bullet arriving until then is the same shot.</summary>
        public float SuppressRealUntil = -100f;

        private enum Mode { Look, Chase, Melee, Missile, Pain, Death, Charge, Raise, Heal }
        private Mode _mode;
        private int _actionIndex;         // which '!' of the current sequence comes next (mancubus volleys, arch-vile steps)
        private VileFlame _flame;
        private FrameStep[] _seq;
        private int _step;
        private float _stepEnd;
        private int _health;
        private bool _justAttacked, _justHit;
        private int _moveCount, _reaction;
        private float _facing;            // Doom degrees (0 = east, counter-clockwise)
        private float _nextRepath, _nextLook, _nextLight, _nextShimmer;
        private int _light = 160;
        private float _chargeUntil;
        private Vector3 _chargeVel;
        private Vector2 _wander;          // Doom's zig-zag: an offset (units) from the target while still far off

        // Infighting: whom this monster is after (null = the player) and how long it sticks with a new target.
        private ClassicMonster _target;
        private float _thresholdUntil;

        private NavMeshAgent _agent;
        private CapsuleCollider _col;
        private BoxCollider _hitBox;
        private MeshFilter _mf;
        private MeshRenderer _mr;
        private Transform _spriteT;
        private MaterialPropertyBlock _mpb;

        // ------------------------------------------------------------------ spawning

        public static ClassicMonster Spawn(ClassicDef def, int thingIndex, Thing thing, Vector3 navPos, int agentType)
        {
            var go = new GameObject("Classic_" + def.Sprite + "_" + thingIndex);
            go.layer = Layer;
            go.transform.SetParent(Root, true);
            go.transform.position = navPos;

            // Doom's 40-unit-wide body (1.25 m for a zombieman) stops shots well beside the sprite. The capsule (what you
            // and other monsters bump into) is kept to a narrow core; the hitbox is the sprite itself (see SpriteHitbox).
            var col = go.AddComponent<CapsuleCollider>();
            col.radius = Mathf.Min(def.Radius * S * 0.4f, def.Height * S * 0.5f);
            col.height = def.Height * S;
            col.center = new Vector3(0f, def.Height * S * 0.5f, 0f);

            var spr = new GameObject("Sprite");
            spr.layer = Layer;
            spr.transform.SetParent(go.transform, false);
            var mf = spr.AddComponent<MeshFilter>();
            var mr = spr.AddComponent<MeshRenderer>();
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
            var hitBox = spr.AddComponent<BoxCollider>();

            var agent = go.AddComponent<NavMeshAgent>();
            agent.agentTypeID = agentType;
            agent.radius = Mathf.Clamp(def.Radius * S, 0.2f, 1.5f);
            agent.height = def.Height * S;
            agent.speed = def.UnitsPerSecond * S;
            agent.acceleration = 60f;
            agent.angularSpeed = 0f;
            agent.updateRotation = false;
            agent.autoBraking = false;
            agent.stoppingDistance = (def.Radius + ClassicRules.PlayerRadius) * S;
            agent.obstacleAvoidanceType = ObstacleAvoidanceType.LowQualityObstacleAvoidance;

            var m = go.AddComponent<ClassicMonster>();
            m.Def = def; m.ThingIndex = thingIndex; m._health = def.Health;
            m.Ambush = (thing.Flags & 8) != 0;
            m._facing = thing.Angle;
            m._reaction = ClassicRules.ReactionTics;
            spr.AddComponent<SpriteHitbox>().Owner = m;
            m._agent = agent; m._col = col; m._hitBox = hitBox; m._mf = mf; m._mr = mr; m._spriteT = spr.transform;
            if (agent.isOnNavMesh) agent.isStopped = true;
            m.StartSeq(def.Look, Mode.Look);
            // Doom staggers idle animations: each monster starts a few tics into its look state.
            m._stepEnd = Time.time + (float)Rng.NextDouble() * 10f / 35f;
            m._nextLook = Time.time + (float)Rng.NextDouble() * 0.3f;
            return m;
        }

        public static void ClearAll()
        {
            foreach (var m in All.ToArray()) if (m != null) Destroy(m.gameObject);
            All.Clear();
            ClassicProjectile.ClearAll();
            DoomFx.ClearAll();
        }

        private void OnEnable() { All.Add(this); }
        private void OnDisable() { All.Remove(this); }

        public Vector3 Feet { get { return transform.position - Vector3.up * (_agent != null && _agent.enabled ? _agent.baseOffset : 0f); } }
        public Vector3 Center { get { return transform.position + Vector3.up * (Def.Height * S * 0.5f); } }
        /// <summary>Where Doom fires from: 32 units up (missiles) / the middle of the body (hitscan).</summary>
        private Vector3 Muzzle { get { return transform.position + Vector3.up * (Mathf.Min(32f, Def.Height * 0.6f) * S); } }

        // ------------------------------------------------------------------ targets (player or, when infighting, a monster)

        private bool TargetIsMonster { get { return _target != null && !_target.IsDead && _target.gameObject.activeInHierarchy; } }

        private Vector3 TargetPoint(Rig.BodyRef body) { return TargetIsMonster ? _target.Center : PlayerChest(body); }
        private Vector3 TargetFeet(Rig.BodyRef body) { return TargetIsMonster ? _target.Feet : PlayerFeet(body); }
        private float TargetRadius { get { return TargetIsMonster ? _target.Def.Radius : ClassicRules.PlayerRadius; } }

        private void HurtTarget(int dmg)
        {
            if (TargetIsMonster) _target.Hurt(dmg, this, _target.Center);
            else HurtPlayer(dmg);
        }

        // ------------------------------------------------------------------ the state machine

        private void StartSeq(FrameStep[] seq, Mode mode)
        {
            _mode = mode;
            _seq = seq != null && seq.Length > 0 ? seq : Def.Chase;
            _step = -1;
            _actionIndex = 0;
            NextStep();
        }

        private void NextStep()
        {
            _step++;
            if (_step >= _seq.Length) { SeqDone(); return; }
            var st = _seq[_step];
            _stepEnd = st.Tics < 0 ? float.MaxValue : Time.time + st.Tics / 35f;
            if (_mode == Mode.Chase) ChaseStep();
            if (st.Action && _seq == null) return;
            if (st.Action)
            {
                var seqNow = _seq;
                if (_mode == Mode.Death) DeathAction(); else DoAction();
                if (_seq == seqNow) _actionIndex++;
            }
        }

        private void SeqDone()
        {
            switch (_mode)
            {
                case Mode.Look: _step = -1; NextStep(); return; // loop
                case Mode.Chase: _step = -1; NextStep(); return;
                case Mode.Missile:
                    // A_SpidRefire / A_CPosRefire: keep shooting while the target is in sight, now and then stopping.
                    if (Def.RefireFrom >= 0 && Def.RefireFrom < _seq.Length && Refire()) { _step = Def.RefireFrom - 1; NextStep(); return; }
                    _justAttacked = true;
                    StartSeq(Def.Chase, Mode.Chase);
                    return;
                case Mode.Raise:
                case Mode.Heal:
                    StartSeq(Def.Chase, Mode.Chase);
                    return;
                case Mode.Melee:
                    _justAttacked = true;
                    StartSeq(Def.Chase, Mode.Chase);
                    return;
                case Mode.Pain: StartSeq(Def.Chase, Mode.Chase); return;
                case Mode.Charge: _seq = ChargeLoop; _step = -1; NextStep(); return; // the charge itself decides when it ends
                case Mode.Death:
                    _step = _seq.Length - 1; _stepEnd = float.MaxValue;
                    if (Def.NoCorpse) gameObject.SetActive(false); // lost souls burst and leave nothing
                    return;
            }
        }

        private void Update()
        {
            if (Root == null) return;
            var body = Rig.Body;
            if (body == null || body.Head == null) return;

            int guard = 0;
            while (Time.time >= _stepEnd && _seq != null && gameObject.activeSelf && guard++ < 8) NextStep();

            if (_target != null && !TargetIsMonster) _target = null; // infighting target died: back to the player

            if (_mode == Mode.Look && Time.time >= _nextLook)
            {
                _nextLook = Time.time + 0.2f;
                if (SeesPlayer(body, true)) Wake();
            }
            if (_mode == Mode.Chase && _agent.enabled && _agent.isOnNavMesh && Time.time >= _nextRepath)
            {
                _nextRepath = Time.time + 0.3f;
                NavMeshHit hit;
                if (Time.time < _lureUntil) _agent.SetDestination(_lure);
                else
                {
                    var goal = TargetFeet(body);
                    // Doom monsters zig-zag toward you rather than gliding in a straight line; close in, they come straight.
                    if (HorizontalUnits(goal) > 256f) goal += new Vector3(_wander.x, 0f, _wander.y) * S;
                    if (MonsterManager.Sample(goal, out hit, 3f, NavMesh.AllAreas)) _agent.SetDestination(hit.position);
                }
                _agent.isStopped = false;
            }
            if (_mode == Mode.Charge) UpdateCharge(body);
            if (_ride != null)
            {
                // Riding a lift: off the NavMesh, standing on the moving floor until it stops.
                var p = transform.position;
                p.y = _ride.TopWorldY;
                transform.position = p;
            }
            else if (Def.Float && !IsDead && _mode != Mode.Charge) UpdateHover(body);
            Draw(body.Head.position);
        }

        private void Wake()
        {
            if (_mode != Mode.Look || IsDead) return;
            if (Def.SightSounds.Length > 0) DoomSfx.Play(Def.SightSounds[Rng.Next(Def.SightSounds.Length)], Center, 1f);
            StartSeq(Def.Chase, Mode.Chase);
        }

        /// <summary>A_Chase: count down reaction time, move, maybe attack, maybe growl.</summary>
        private void ChaseStep()
        {
            var body = Rig.Body;
            if (body == null) return;
            if (_reaction > 0) _reaction--;
            if (Def.Attack == AttackKind.VileFire && TryRaiseCorpse()) return;
            var target = TargetPoint(body);
            FaceTowards(_agent.enabled && _agent.velocity.sqrMagnitude > 0.01f ? transform.position + _agent.velocity : target);

            if (_justAttacked) { _justAttacked = false; NewChaseDir(); return; }
            double dist = HorizontalUnits(target);

            if (Def.Melee != null && InMeleeRange(target))
            {
                if (Def.Attack == AttackKind.None && Def.MeleeSound != null) DoomSfx.Play(Def.MeleeSound, Center, 1f); // demon's attack sound
                StartAttack(Def.Melee, Mode.Melee);
                return;
            }
            if (Def.Missile != null && _moveCount <= 0 && CheckMissileRange(body, dist))
            {
                StartAttack(Def.Missile, Mode.Missile);
                return;
            }
            if (--_moveCount < 0) NewChaseDir();
            if (Def.ActiveSound != null && Rng.Next(256) < 3) DoomSfx.Play(Def.ActiveSound, Center, 0.8f);
        }

        /// <summary>P_NewChaseDir: a fresh step count, and a new random lean for the zig-zag.</summary>
        private void NewChaseDir()
        {
            _moveCount = Rng.Next(16);
            var side = new Vector2((float)(Rng.NextDouble() * 2 - 1), (float)(Rng.NextDouble() * 2 - 1));
            _wander = side.sqrMagnitude > 1e-4f ? side.normalized * (64f + (float)Rng.NextDouble() * 96f) : Vector2.zero;
        }

        /// <summary>P_CheckMissileRange: needs sight; always yes right after being hurt; never while still reacting;
        /// otherwise the further away, the less likely.</summary>
        private bool CheckMissileRange(Rig.BodyRef body, double dist)
        {
            if (!SeesTarget(body)) return false;
            if (_justHit) { _justHit = false; return true; }
            if (_reaction > 0) return false;
            return Rng.Next(256) >= Def.MissileThreshold(dist);
        }

        private bool InMeleeRange(Vector3 target)
        {
            double dist = HorizontalUnits(target);
            return dist < ClassicRules.MeleeRange - 20 + TargetRadius && Mathf.Abs(target.y - Center.y) < Def.Height * S;
        }

        private void StartAttack(FrameStep[] seq, Mode mode)
        {
            if (_agent.enabled && _agent.isOnNavMesh) _agent.isStopped = true;
            var body = Rig.Body;
            if (body != null) FaceTowards(TargetPoint(body));
            StartSeq(seq, mode);
        }

        /// <summary>The '!' frame of an attack: shoot, throw, bite or charge.</summary>
        private void DoAction()
        {
            var body = Rig.Body;
            if (body == null || IsDead) return;
            var aimAt = TargetPoint(body);
            FaceTowards(aimAt);
            bool melee = Def.Melee != null && InMeleeRange(aimAt);

            if (melee && (_mode == Mode.Melee || (Def.Attack == AttackKind.Projectile && !Def.MissileOnly)))
            {
                if (Def.MeleeSound != null && Def.Attack != AttackKind.None) DoomSfx.Play(Def.MeleeSound, Center, 1f);
                HurtTarget(Def.MeleeMul * (Rng.Next(Def.MeleeDice) + 1));
                return;
            }
            if (_mode == Mode.Melee) return; // the target stepped away: Doom's demon bites air

            switch (Def.Attack)
            {
                case AttackKind.Hitscan:
                    if (Def.AttackSound != null) DoomSfx.Play(Def.AttackSound, Center, 1f);
                    for (int i = 0; i < Def.Bullets; i++) FireBullet(body, aimAt);
                    break;
                case AttackKind.Projectile:
                    float[] volley = null;
                    if (Def.Volleys != null && Def.Volleys.Length > 0)
                    {
                        volley = Def.Volleys[Math.Min(_actionIndex, Def.Volleys.Length - 1)];
                        if (volley == null) { if (Def.AttackSound != null) DoomSfx.Play(Def.AttackSound, Center, 1f); break; } // A_FatRaise
                    }
                    var aim = aimAt;
                    // Doom's A_FaceTarget: a partially invisible player is harder to aim at.
                    if (!TargetIsMonster && InvisibilityPatch.Invisible)
                        aim = Muzzle + Quaternion.Euler(0f, (float)ClassicRules.SpreadDegrees(Rng, true) * 0.5f, 0f) * (aim - Muzzle);
                    if (volley == null) ClassicProjectile.Fire(Def.Projectile, Muzzle, aim, this);
                    else foreach (var yaw in volley) ClassicProjectile.Fire(Def.Projectile, Muzzle, aim, this, yaw);
                    break;
                case AttackKind.SpawnSoul:
                    ShootSkull(_facing);
                    break;
                case AttackKind.VileFire:
                    VileStep(body);
                    break;
                case AttackKind.Charge:
                    if (Def.AttackSound != null) DoomSfx.Play(Def.AttackSound, Center, 1f);
                    _chargeVel = (aimAt - Center).normalized * (20f * 35f * S);
                    _chargeUntil = Time.time + 1.2f;
                    if (_agent.enabled) _agent.enabled = false;
                    _mode = Mode.Charge;
                    break;
            }
        }

        /// <summary>One hitscan bullet: a real ray with Doom's sideways spread. It hits the first thing along it — the
        /// player, a monster that's in the way (which then turns on the shooter), or a wall, which gets a bullet puff.</summary>
        private void FireBullet(Rig.BodyRef body, Vector3 aimAt)
        {
            var from = Muzzle;
            var dir = aimAt - from;
            dir = Quaternion.Euler(0f, (float)ClassicRules.SpreadDegrees(Rng, !TargetIsMonster && InvisibilityPatch.Invisible), 0f) * dir;
            dir.Normalize();
            float range = ClassicRules.MissileRange * S;
            int dmg = ClassicRules.BulletDamage(Rng);

            // Nearest solid thing along the ray (walls, barrels, monsters other than me).
            RaycastHit best = new RaycastHit(); bool any = false;
            foreach (var h in Physics.RaycastAll(from, dir, range, 1 << Layer, QueryTriggerInteraction.Ignore))
            {
                if (h.collider.gameObject == gameObject || h.collider.GetComponent<DoomDecoration>() != null) continue; // bullets pass scenery
                if (!any || h.distance < best.distance) { best = h; any = true; }
            }
            // The player, as a vertical capsule.
            float playerT;
            bool hitsPlayer = RayHitsPlayer(body, from, dir, out playerT) && playerT <= range && (!any || playerT < best.distance);
            if (hitsPlayer) { HurtPlayer(dmg); return; }
            if (!any) return;

            var m = best.collider.GetComponent<ClassicMonster>();
            if (m != null) { m.Hurt(dmg, this, best.point); return; }
            var b = best.collider.GetComponent<Barrel>();
            if (b != null) { b.Hurt(dmg); DoomFx.Puff(best.point - dir * 0.05f); return; }
            DoomFx.Puff(best.point - dir * 0.05f);
        }

        private static bool RayHitsPlayer(Rig.BodyRef body, Vector3 from, Vector3 dir, out float t)
        {
            t = 0f;
            var head = body.Head.position;
            var feet = PlayerFeet(body);
            float r = ClassicRules.PlayerRadius * S;
            // Closest approach in the horizontal plane, then check the height at that point.
            var o = new Vector2(from.x - head.x, from.z - head.z);
            var d = new Vector2(dir.x, dir.z);
            float dd = d.sqrMagnitude;
            if (dd < 1e-6f) return false;
            float tc = -Vector2.Dot(o, d) / dd;
            if (tc < 0f) return false;
            float miss = (o + d * tc).magnitude;
            if (miss > r) return false;
            float back = Mathf.Sqrt(r * r - miss * miss) / Mathf.Sqrt(dd);
            t = Mathf.Max(0f, tc - back);
            float y = from.y + dir.y * t;
            return y >= feet.y - 0.1f && y <= head.y + 0.15f;
        }

        /// <summary>The target to steer a homing missile at: a monster when infighting, else null (= you).</summary>
        public ClassicMonster CurrentMonsterTarget { get { return TargetIsMonster ? _target : null; } }

        private bool Refire()
        {
            var body = Rig.Body;
            if (body == null || IsDead) return false;
            FaceTowards(TargetPoint(body));
            if (Rng.Next(256) < Def.RefireStop) return false;
            return SeesTarget(body);
        }

        // ------------------------------------------------------------------ pain elemental

        /// <summary>A_PainShootSkull: a lost soul pops out in front (at most 20 in the level) and flies straight at the target.
        /// If a wall is in the way it dies at once.</summary>
        private void ShootSkull(float angleDeg)
        {
            ClassicDef soulDef;
            if (!ClassicDef.ByType.TryGetValue(3006, out soulDef)) return;
            int souls = 0;
            foreach (var m in All) if (m != null && !m.IsDead && m.Def.DoomType == 3006) souls++;
            if (souls > 20) return;

            float prestep = 4f + 3f * (Def.Radius + soulDef.Radius) / 2f;
            var dir = new Vector3(Mathf.Cos(angleDeg * Mathf.Deg2Rad), 0f, Mathf.Sin(angleDeg * Mathf.Deg2Rad));
            var feet = Feet + dir * (prestep * S) + Vector3.up * (8f * S);
            NavMeshHit nh;
            var nav = MonsterManager.Sample(feet, out nh, 4f, NavMesh.AllAreas) ? nh.position : feet;
            ClassicMonster soul;
            try { soul = Spawn(soulDef, -1, new Thing { Angle = (int)angleDeg }, nav, _agent.agentTypeID); }
            catch (Exception ex) { if (Log != null) Log.LogError("Lost soul spawn failed: " + ex.Message); return; }
            soul._target = _target;
            var body = Rig.Body;
            soul.LaunchCharge(feet, body != null ? TargetPoint(body) : feet + dir);
            if (!Clear(Center, soul.Center)) soul.Hurt(10000, null, soul.Center); // spawned inside a wall
        }

        /// <summary>A_SkullAttack straight away, from <paramref name="feet"/> (used for the pain elemental's souls).</summary>
        private void LaunchCharge(Vector3 feet, Vector3 aimAt)
        {
            if (_agent.enabled) _agent.enabled = false;
            transform.position = feet;
            if (Def.AttackSound != null) DoomSfx.Play(Def.AttackSound, Center, 1f);
            FaceTowards(aimAt);
            _chargeVel = (aimAt - Center).normalized * (20f * 35f * S);
            _chargeUntil = Time.time + 1.2f;
            _mode = Mode.Charge; _seq = ChargeLoop; _step = 0; _stepEnd = Time.time + ChargeLoop[0].Tics / 35f;
            _reaction = 0;
        }

        /// <summary>'!' frames of a death: the pain elemental's A_PainDie throws three souls out as it bursts.</summary>
        private void DeathAction()
        {
            if (Def.Attack == AttackKind.SpawnSoul)
                for (int i = 1; i <= 3; i++) ShootSkull(_facing + 90f * i);
        }

        // ------------------------------------------------------------------ arch-vile

        /// <summary>The arch-vile's attack: 0 = A_VileStart (its cackle), 1 = A_VileTarget (fire on the target),
        /// 2 = A_VileAttack (20 damage and a 70-unit blast from the fire, if it can still see you).</summary>
        private void VileStep(Rig.BodyRef body)
        {
            switch (_actionIndex)
            {
                case 0:
                    DoomSfx.Play("DSVILATK", Center, 1f);
                    break;
                case 1:
                    if (_flame != null) Destroy(_flame.gameObject);
                    _flame = VileFlame.Start(this, TargetIsMonster ? _target : null);
                    break;
                case 2:
                    if (_flame == null || !SeesTarget(body)) break;
                    DoomSfx.Play("DSBAREXP", TargetPoint(body), 1f);
                    HurtTarget(20);
                    Barrel.Blast(_flame.transform.position + Vector3.up * 0.3f, S, Layer, null, this, 70);
                    break;
            }
        }

        /// <summary>A_VileChase: a corpse within reach (and able to come back) is raised, and the vile plays its heal frames.</summary>
        private bool TryRaiseCorpse()
        {
            foreach (var c in All)
            {
                if (c == null || c == this || !c.IsDead || c.Def.NoRaise || !c.gameObject.activeInHierarchy) continue;
                if (c._mode != Mode.Death || c._stepEnd != float.MaxValue) continue; // still falling
                double reach = Def.Radius + c.Def.Radius + Def.Speed;
                if (HorizontalUnits(c.transform.position) > reach || Mathf.Abs(c.transform.position.y - transform.position.y) > 1f) continue;
                FaceTowards(c.transform.position);
                if (_agent.enabled && _agent.isOnNavMesh) _agent.isStopped = true;
                DoomSfx.Play("DSSLOP", c.Center, 1f);
                c.Resurrect();
                StartSeq(VileHeal, Mode.Heal);
                return true;
            }
            return false;
        }

        /// <summary>Back from the dead: full health, back on its feet (its death animation backwards), then after you.</summary>
        public void Resurrect()
        {
            if (!IsDead) return;
            IsDead = false;
            _health = Def.Health;
            _target = null; _thresholdUntil = 0f; _justHit = false;
            transform.SetParent(Root, true); // a corpse on a lift was parented to it
            _col.enabled = true;
            if (_hitBox != null) _hitBox.enabled = true;
            _agent.enabled = true;
            NavMeshHit hit;
            if (MonsterManager.Sample(transform.position, out hit, 2f, NavMesh.AllAreas)) _agent.Warp(hit.position);
            _agent.baseOffset = 0f;
            if (_agent.isOnNavMesh) _agent.isStopped = true;
            _reaction = ClassicRules.ReactionTics;
            _nextRepath = 0f;
            StartSeq(Def.Raise, Mode.Raise);
        }

        // ------------------------------------------------------------------ lost soul charge / floating

        private void UpdateCharge(Rig.BodyRef body)
        {
            var step = _chargeVel * Time.deltaTime;
            float r = Def.Radius * S;
            var p = Center;
            bool stop = Time.time > _chargeUntil;
            // Into the target?
            if (!stop)
            {
                bool into = TargetIsMonster
                    ? Vector3.Distance(p + step, _target.Center) < r + _target.Def.Radius * S
                    : DistToPlayer(body, p + step) < r + ClassicRules.PlayerRadius * S;
                if (into) { HurtTarget(Def.ChargeMul * (Rng.Next(8) + 1)); stop = true; }
            }
            // Into a wall (or another monster)?
            if (!stop)
            {
                RaycastHit hit;
                if (Physics.SphereCast(p, r * 0.8f, step.normalized, out hit, step.magnitude + 0.01f, 1 << Layer, QueryTriggerInteraction.Ignore) && !IsSelf(hit.collider))
                {
                    var m = hit.collider.GetComponent<ClassicMonster>();
                    if (m != null) m.Hurt(Def.ChargeMul * (Rng.Next(8) + 1), this, hit.point);
                    stop = true;
                }
                else transform.position += step;
            }
            if (!stop) return;
            NavMeshHit nh;
            _agent.enabled = true;
            if (MonsterManager.Sample(Feet, out nh, 4f, NavMesh.AllAreas))
            {
                float height = transform.position.y - nh.position.y;
                _agent.Warp(nh.position);
                _agent.baseOffset = Mathf.Max(0f, height);
            }
            StartSeq(Def.Chase, Mode.Chase);
        }

        private void UpdateHover(Rig.BodyRef body)
        {
            if (!_agent.enabled || !_agent.isOnNavMesh) return;
            float floorY = transform.position.y - _agent.baseOffset;
            // Doom floaters drift toward their target's height (eye level for you).
            float targetY = TargetIsMonster ? _target.Center.y : body.Head.position.y - 0.3f;
            float want = targetY - Def.Height * S * 0.5f - floorY;
            float ceil = float.MaxValue;
            var local = Root.InverseTransformPoint(transform.position) / S;
            int sec = Builder.SectorAt(local.x, local.z);
            if (sec >= 0)
            {
                float c = CeilingOf != null ? CeilingOf(sec) : Map.Sectors[sec].Ceiling;
                ceil = Root.TransformPoint(new Vector3(0f, c * S, 0f)).y - floorY - Def.Height * S;
            }
            want = Mathf.Clamp(want, 0f, Mathf.Max(0f, ceil));
            _agent.baseOffset = Mathf.MoveTowards(_agent.baseOffset, want, 4f * 35f * S * Time.deltaTime); // FLOATSPEED
        }

        // ------------------------------------------------------------------ taking damage

        /// <summary>H3VR2 bullet / fragment hits (the ballistics system calls IGetHit on the collider it hit), converted
        /// from the projectile's energy at impact on DLH3VR's square-root curve (a 9mm, ~500 J, does Tuning.NineMil).</summary>
        public void OnHit(in Footlong.Ballistics.HitSummary hit)
        {
            if (IsDead) return;
            LastHitTime = Time.time;
            if (Time.time < SuppressRealUntil) return; // this shot was already counted by the instant hitscan
            float raw = hit.TotalEnergy;
            int pellets = ShotCheck.PelletDamage(hit);
            int pts = pellets > 0 ? pellets : ClassicRules.HitDamage(raw, ClassicRules.HitKind.Bullet, Tuning);
            if (pts <= 0) return;
            if (HitsToLog > 0 && Log != null)
            {
                HitsToLog--;
                Log.LogInfo("Classic hit: " + Def.Sprite + " took " + pts + " (" + (pellets > 0 ? hit.Hits.Length + " pellets" : "bullet") + ", " + raw.ToString("0") + " J, " + hit.TotalMass.ToString("0.0000") + " mass), health " + Mathf.Max(0, _health - pts) + "/" + Def.Health);
            }
            var at = hit.AveragePoint != Vector3.zero ? hit.AveragePoint : Center;
            Hurt(pts, null, at);
        }

        /// <summary>H3VR2 melee (blades, blunt weapons, fists): Doom points = the hit's strength (H3VR2's own scale; a Sosig
        /// ignores under 3, a solid swing is 10-20, about Doom's fist at 2-20) times Tuning.Melee.</summary>
        public void BluntHit(Footlong.BluntHitSummary summary)
        {
            if (IsDead) return;
            int pts = Mathf.RoundToInt(summary.strength * Tuning.Melee);
            if (BerserkPatch.Berserk) pts = Mathf.RoundToInt(pts * BerserkPatch.Multiplier);
            if (pts <= 0) return;
            if (HitsToLog > 0 && Log != null)
            {
                HitsToLog--;
                Log.LogInfo("Classic hit: " + Def.Sprite + " took " + pts + " (melee, strength " + summary.strength.ToString("0.0") + "), health " + Mathf.Max(0, _health - pts) + "/" + Def.Health);
            }
            Hurt(pts, null, summary.position != Vector3.zero ? summary.position : Center);
        }

        public void Hurt(int dmg) { Hurt(dmg, null, Center); }
        private float _painSoundUntil;

        /// <summary>P_DamageMobj. <paramref name="source"/> = the monster responsible (null = you or the world).</summary>
        public void Hurt(int dmg, ClassicMonster source, Vector3 at)
        {
            if (IsDead || dmg <= 0) return;
            if (Def.DoomType == 3006) DoomFx.Puff(at); else DoomFx.Blood(at, dmg); // lost souls don't bleed
            _health -= dmg;
            if (_health <= 0) { Die(); return; }

            // Fight back: the attacker becomes the target (and sticks for a while); you are the default target.
            if (source != null && source != this && Time.time >= _thresholdUntil)
            {
                _target = source;
                _thresholdUntil = Time.time + ClassicRules.ThresholdSeconds;
            }
            else if (source == null && Time.time >= _thresholdUntil) _target = null;
            _justHit = true; // the next missile check fires straight back

            if (_mode == Mode.Look) Wake();
            if (_mode != Mode.Charge && Rng.Next(256) < Def.PainChance)
            {
                if (_agent.enabled && _agent.isOnNavMesh) _agent.isStopped = true;
                // Doom gives each monster one sound at a time (a new one cuts the old off), so a shotgun blast's
                // pellets are heard as one pain sound, not seven stacked.
                if (Time.time >= _painSoundUntil) { DoomSfx.Play(Def.PainSound, Center, 1f); _painSoundUntil = Time.time + 0.2f; }
                StartSeq(Def.Pain, Mode.Pain);
            }
        }

        private void Die()
        {
            IsDead = true;
            if (_flame != null) { Destroy(_flame.gameObject); _flame = null; }
            _ride = null; // a corpse on a lift is parented to it below instead
            if (_agent.enabled && _agent.isOnNavMesh) _agent.isStopped = true;
            float hover = _agent.enabled ? _agent.baseOffset : 0f;
            _agent.enabled = false;
            if (hover > 0f && !Def.NoCorpse)
            {
                // Floaters drop to the floor as they die.
                RaycastHit hit;
                if (Physics.Raycast(transform.position + Vector3.up * 0.1f, Vector3.down, out hit, 20f, 1 << Layer, QueryTriggerInteraction.Ignore))
                    transform.position = hit.point;
            }
            _col.enabled = false;
            if (_hitBox != null) _hitBox.enabled = false;
            if (Ammo != null && !Def.NoCorpse) Ammo.AttachToFloor(transform); // a corpse on a lift rides it
            bool gib = Def.XDeath != null && Def.XDeath.Length > 0 && _health < -Def.Health;
            if (gib) DoomSfx.Play("DSSLOP", Center, 1f);
            else if (Def.DeathSounds.Length > 0) DoomSfx.Play(Def.DeathSounds[Rng.Next(Def.DeathSounds.Length)], Center, 1f);
            StartSeq(gib ? Def.XDeath : Def.Death, Mode.Death);
        }

        // ------------------------------------------------------------------ noise

        /// <summary>The player fired: wake every monster in a sector the noise reaches (Doom's P_NoiseAlert).</summary>
        public static void Alert(Vector3 worldPos)
        {
            if (Root == null || Flood == null || Time.time - _lastAlert < 0.25f) return;
            _lastAlert = Time.time;
            var local = Root.InverseTransformPoint(worldPos) / S;
            int start = Builder.SectorAt(local.x, local.z);
            if (start < 0) return;
            var heard = Flood.Flood(start, Open);
            if (HeardAt != null)
                for (int i = 0; i < heard.Length && i < HeardAt.Length; i++) if (heard[i]) HeardAt[i] = Time.time;
            foreach (var m in All.ToArray())
            {
                if (m == null || m.IsDead || m._mode != Mode.Look || m.Ambush) continue;
                var ml = Root.InverseTransformPoint(m.transform.position) / S;
                int sec = Builder.SectorAt(ml.x, ml.z);
                if (sec >= 0 && heard[sec]) m.Wake();
            }
        }

        /// <summary>Per sector: when it last heard your gunfire (Sosigs in closets use this to know they're awake).</summary>
        public static float[] HeardAt;

        public static bool HeardRecently(Vector3 world)
        {
            if (HeardAt == null || Root == null || Builder == null) return false;
            var l = Root.InverseTransformPoint(world) / S;
            int sec = Builder.SectorAt(l.x, l.z);
            return sec >= 0 && sec < HeardAt.Length && Time.time - HeardAt[sec] < 60f;
        }

        // ------------------------------------------------------------------ teleporters

        // ------------------------------------------------------------------ riding lifts

        private FloorMover _ride;
        public bool Riding { get { return _ride != null; } }

        /// <summary>The floor under this monster started moving: ride it. Its NavMesh is about to be wrong (it was built
        /// for the floor's old height), so the monster leaves it and just stands on the floor until it stops.</summary>
        public void BeginRide(FloorMover floor)
        {
            if (IsDead || Def.Float || _mode == Mode.Charge || floor == null) return;
            _ride = floor;
            if (_agent.enabled) { if (_agent.isOnNavMesh) _agent.isStopped = true; _agent.enabled = false; }
        }

        /// <summary>The floor stopped and the NavMesh caught up: back onto it at the new height.</summary>
        public void EndRide()
        {
            if (_ride == null) return;
            var top = _ride.TopWorldY;
            _ride = null;
            if (IsDead) return;
            var p = transform.position; p.y = top;
            transform.position = p;
            _agent.enabled = true;
            NavMeshHit hit;
            if (MonsterManager.Sample(p, out hit, 1.5f, NavMesh.AllAreas)) _agent.Warp(hit.position);
            _agent.baseOffset = 0f;
            _nextRepath = 0f;
        }

        public bool IsAwake { get { return !IsDead && _mode != Mode.Look; } }
        public NavMeshAgent Agent { get { return _agent; } }

        private Vector3 _lure;
        private float _lureUntil;

        /// <summary>Walk here instead of toward the target for a moment (led onto a monster teleporter).</summary>
        public void SteerTo(Vector3 p)
        {
            _lure = p; _lureUntil = Time.time + 1.5f;
            if (_mode == Mode.Chase && _agent.enabled && _agent.isOnNavMesh) { _agent.SetDestination(p); _agent.isStopped = false; }
        }

        /// <summary>A teleport line moved this monster (it arrives facing the destination's way).</summary>
        public void TeleportTo(Vector3 floor, float doomAngle)
        {
            NavMeshHit hit;
            var p = MonsterManager.Sample(floor, out hit, 2f, NavMesh.AllAreas) ? hit.position : floor;
            if (_agent.enabled) _agent.Warp(p); else transform.position = p;
            if (!float.IsNaN(doomAngle)) _facing = doomAngle; // NaN: keep facing (put back on a moved floor)
            if (_agent.enabled && !Def.Float) _agent.baseOffset = 0f;
            _lureUntil = 0f;
            _nextRepath = 0f;
        }

        private static bool Open(int a, int b)
        {
            float ca = CeilingOf != null ? CeilingOf(a) : Map.Sectors[a].Ceiling;
            float cb = CeilingOf != null ? CeilingOf(b) : Map.Sectors[b].Ceiling;
            return Mathf.Min(ca, cb) - Mathf.Max(Map.Sectors[a].Floor, Map.Sectors[b].Floor) > 0f;
        }

        // ------------------------------------------------------------------ helpers

        private bool SeesPlayer(Rig.BodyRef body, bool frontOnly)
        {
            var eye = transform.position + Vector3.up * (Def.Height * S * 0.75f);
            var head = body.Head.position;
            if (frontOnly)
            {
                // Doom's P_LookForPlayers: only in front, unless the player is within melee range.
                double dist = HorizontalUnits(head);
                float toPlayer = Mathf.Atan2(head.z - eye.z, head.x - eye.x) * Mathf.Rad2Deg;
                if (Mathf.Abs(Mathf.DeltaAngle(_facing, toPlayer)) > 90f && dist > ClassicRules.MeleeRange) return false;
            }
            return Clear(eye, head);
        }

        private bool SeesTarget(Rig.BodyRef body)
        {
            if (!TargetIsMonster) return SeesPlayer(body, false);
            return Clear(transform.position + Vector3.up * (Def.Height * S * 0.75f), _target.Center);
        }

        /// <summary>No level geometry in between (monsters and barrels don't block sight).</summary>
        public static bool Clear(Vector3 a, Vector3 b)
        {
            var d = b - a;
            foreach (var h in Physics.RaycastAll(a, d, d.magnitude, 1 << Layer, QueryTriggerInteraction.Ignore))
                if (h.collider.GetComponent<ClassicMonster>() == null && h.collider.GetComponent<Barrel>() == null && h.collider.GetComponent<DoomDecoration>() == null) return false;
            return true;
        }

        private bool IsSelf(Collider c) { return c != null && (c.gameObject == gameObject || c.transform.IsChildOf(transform)); }

        private double HorizontalUnits(Vector3 p)
        {
            var d = p - transform.position; d.y = 0;
            return d.magnitude / S;
        }

        private void FaceTowards(Vector3 p)
        {
            var d = p - transform.position;
            if (d.x * d.x + d.z * d.z > 1e-6f) _facing = Mathf.Atan2(d.z, d.x) * Mathf.Rad2Deg;
        }

        public static Vector3 PlayerChest(Rig.BodyRef body) { return body.Head.position - Vector3.up * 0.35f; }

        private static Vector3 PlayerFeet(Rig.BodyRef body)
        {
            return Rig.Feet;
        }

        /// <summary>Distance from a point to the player's body (a vertical segment from the feet to the head).</summary>
        public static float DistToPlayer(Rig.BodyRef body, Vector3 p)
        {
            var head = body.Head.position;
            var feet = PlayerFeet(body);
            float y = Mathf.Clamp(p.y, Mathf.Min(feet.y, head.y), Mathf.Max(feet.y, head.y));
            return Vector3.Distance(p, new Vector3(head.x, y, head.z));
        }

        public static void HurtPlayer(int doomDamage)
        {
            var body = Rig.Body;
            if (body == null || doomDamage <= 0) return;
            if (ThingFlags.Skill == 1) doomDamage = Math.Max(1, doomDamage / 2);
            Rig.HurtDoom(doomDamage, body.Head.position + body.Head.forward);
        }

        // ------------------------------------------------------------------ drawing

        private void Draw(Vector3 eye)
        {
            if (_seq == null || _step < 0 || _step >= _seq.Length) return;
            var st = _seq[_step];
            if (Time.time >= _nextLight)
            {
                _nextLight = Time.time + 0.25f;
                var local = Root.InverseTransformPoint(transform.position) / S;
                int sec = Builder.SectorAt(local.x, local.z);
                if (sec >= 0) _light = Map.Sectors[sec].Light;
            }
            float viewToThing = Mathf.Atan2(transform.position.z - eye.z, transform.position.x - eye.x) * Mathf.Rad2Deg;
            int rot = ClassicRules.Rotation(viewToThing, _facing);
            SpriteIndex.Entry e;
            if (!Sprites.TryGet(Def.Sprite, st.Frame, rot, out e)) return;
            bool shadow = Def.Shadow && !IsDead;
            Material mat; Mesh mesh;
            if (Ammo.SpriteParts(e.Lump, st.Bright ? -1 : _light, out mat, out mesh, e.Flip, shadow, true))
            {
                if (_mf.sharedMesh != mesh && _hitBox != null)
                {
                    // The hitbox follows the frame: the drawn sprite's outline (trimmed a little), 15 cm deep.
                    var b = mesh.bounds;
                    _hitBox.center = new Vector3(b.center.x, b.center.y, 0f);
                    _hitBox.size = new Vector3(b.size.x * 0.8f, b.size.y * 0.95f, 0.15f);
                }
                _mf.sharedMesh = mesh;
                _mr.sharedMaterial = mat;
            }
            // The Spectre's fuzz: a shimmering, barely-there silhouette.
            if (shadow && Time.time >= _nextShimmer)
            {
                _nextShimmer = Time.time + 1f / 35f;
                if (_mpb == null) _mpb = new MaterialPropertyBlock();
                _mpb.SetColor("_Color", new Color(0.02f, 0.02f, 0.03f, 0.2f + (float)Rng.NextDouble() * 0.35f));
                _mr.SetPropertyBlock(_mpb);
            }
            else if (!shadow && _mpb != null) { _mr.SetPropertyBlock(null); _mpb = null; }
            AmmoSystem.Billboard(_spriteT, eye);
        }
    }

    /// <summary>A monster's fireball / plasma ball / rocket: flies straight, explodes on walls, the player, monsters or barrels.</summary>
    public sealed class ClassicProjectile : MonoBehaviour
    {
        private static readonly List<ClassicProjectile> All = new List<ClassicProjectile>();
        private static readonly Random Rng = new Random();

        private ProjectileDef _def;
        private Vector3 _vel;
        private ClassicMonster _source;
        private MeshFilter _mf;
        private MeshRenderer _mr;
        private FrameStep[] _seq;
        private int _step;
        private float _stepEnd, _dieAt;
        private bool _exploding;
        private bool _homing;
        private ClassicMonster _homeOn;   // null = you
        private float _nextTrace;

        public static void Fire(ProjectileDef def, Vector3 from, Vector3 target, ClassicMonster source, float yawDeg = 0f)
        {
            if (def == null) return;
            var go = new GameObject("Missile_" + def.Sprite);
            go.transform.SetParent(ClassicMonster.Root, true);
            go.transform.position = from;
            var p = go.AddComponent<ClassicProjectile>();
            p._def = def;
            // Doom angles turn counter-clockwise seen from above; Unity's yaw turns clockwise.
            p._vel = Quaternion.Euler(0f, -yawDeg, 0f) * (target - from).normalized * (def.Speed * 35f * ClassicMonster.S);
            p._source = source;
            // A_Tracer only acts on tics where gametic & 3 == 0; missiles spawned on the wrong parity never steer.
            p._homing = def.Homing && Rng.Next(2) == 0;
            p._homeOn = source != null ? source.CurrentMonsterTarget : null;
            p._nextTrace = Time.time + 4f / 35f;
            var spr = new GameObject("Sprite");
            spr.transform.SetParent(go.transform, false);
            p._mf = spr.AddComponent<MeshFilter>();
            p._mr = spr.AddComponent<MeshRenderer>();
            p._mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            p._seq = def.Fly; p._step = 0; p._stepEnd = Time.time + def.Fly[0].Tics / 35f;
            p._dieAt = Time.time + 12f;
            if (def.FireSound != null) DoomSfx.Play(def.FireSound, from, 1f);
            All.Add(p);
        }

        public static void ClearAll()
        {
            foreach (var p in All.ToArray()) if (p != null) Destroy(p.gameObject);
            All.Clear();
        }

        private void OnDestroy() { All.Remove(this); }

        private void Update()
        {
            var body = Rig.Body;
            if (body == null || body.Head == null) return;
            while (Time.time >= _stepEnd)
            {
                _step++;
                if (_step >= _seq.Length)
                {
                    if (_exploding) { Destroy(gameObject); return; }
                    _step = 0;
                }
                _stepEnd = _seq[_step].Tics < 0 ? float.MaxValue : Time.time + _seq[_step].Tics / 35f;
            }
            if (!_exploding) Fly(body);
            Draw(body.Head.position);
        }

        private void Fly(Rig.BodyRef body)
        {
            if (Time.time > _dieAt) { Destroy(gameObject); return; }
            float s = ClassicMonster.S;
            var step = _vel * Time.deltaTime;
            var pos = transform.position;
            float r = _def.Radius * s;
            int dmg = _def.DamageMul * (Rng.Next(8) + 1);
            if (_homing && Time.time >= _nextTrace) { _nextTrace = Time.time + 4f / 35f; Trace(body, pos); step = _vel * Time.deltaTime; }

            if (ClassicMonster.DistToPlayer(body, pos + step) < r + ClassicRules.PlayerRadius * s)
            {
                ClassicMonster.HurtPlayer(dmg);
                Explode(pos + step);
                return;
            }
            RaycastHit best = new RaycastHit(); bool any = false;
            foreach (var h in Physics.SphereCastAll(pos, r, step.normalized, step.magnitude, 1 << ClassicMonster.Layer, QueryTriggerInteraction.Ignore))
            {
                if (_source != null && h.collider.gameObject == _source.gameObject) continue;
                if (!any || h.distance < best.distance) { best = h; any = true; }
            }
            if (any)
            {
                var hitPoint = pos + step.normalized * best.distance;
                var m = best.collider.GetComponent<ClassicMonster>();
                // Doom: a monster's missile explodes on its own kind but doesn't hurt it (no infighting there).
                if (m != null && (_source == null || !ClassicRules.SameSpecies(_source.Def.DoomType, m.Def.DoomType)))
                    m.Hurt(dmg, _source, hitPoint);
                var b = best.collider.GetComponent<Barrel>();
                if (b != null) b.Hurt(dmg);
                Explode(hitPoint);
                return;
            }
            transform.position = pos + step;
        }

        /// <summary>A_Tracer: a puff of smoke, then turn (at most 16.875°) toward the target and ease up or down to it.</summary>
        private void Trace(Rig.BodyRef body, Vector3 pos)
        {
            float s = ClassicMonster.S;
            DoomFx.Puff(pos - _vel.normalized * 0.1f);
            if (_homeOn != null && (_homeOn.IsDead || !_homeOn.gameObject.activeInHierarchy)) { _homing = false; return; }
            var dest = _homeOn != null ? _homeOn.Center : ClassicMonster.PlayerChest(body);
            var flat = new Vector3(_vel.x, 0f, _vel.z);
            var want = new Vector3(dest.x - pos.x, 0f, dest.z - pos.z);
            if (want.sqrMagnitude < 1e-6f || flat.sqrMagnitude < 1e-6f) return;
            float speed = _def.Speed * 35f * s;
            float turn = Mathf.DeltaAngle(Mathf.Atan2(flat.x, flat.z) * Mathf.Rad2Deg, Mathf.Atan2(want.x, want.z) * Mathf.Rad2Deg); // Unity yaw (clockwise)
            turn = Mathf.Clamp(turn, -16.875f, 16.875f);
            var dir = Quaternion.Euler(0f, turn, 0f) * flat.normalized;
            // Vertical: aim for the target's height, changing by 1/8 unit per tic each adjustment.
            float tics = Mathf.Max(1f, want.magnitude / s / _def.Speed);
            float slope = (dest.y - pos.y) / s / tics;           // units per tic wanted
            float vz = _vel.y / s / 35f;                          // units per tic now
            vz += slope < vz ? -0.125f : 0.125f;
            _vel = dir * speed + Vector3.up * (vz * 35f * s);
        }

        private void Explode(Vector3 at)
        {
            _exploding = true;
            transform.position = at - _vel.normalized * 0.1f;
            if (_def.HitSound != null) DoomSfx.Play(_def.HitSound, at, 1f);
            if (_def.Blast > 0) Barrel.Blast(at, ClassicMonster.S, ClassicMonster.Layer, null, _source);
            _seq = _def.Explode; _step = 0; _stepEnd = Time.time + _seq[0].Tics / 35f;
        }

        private void Draw(Vector3 eye)
        {
            var st = _seq[_step];
            float viewToThing = Mathf.Atan2(transform.position.z - eye.z, transform.position.x - eye.x) * Mathf.Rad2Deg;
            float facing = Mathf.Atan2(_vel.z, _vel.x) * Mathf.Rad2Deg;
            SpriteIndex.Entry e;
            string sprite = _exploding && _def.ExplodeSprite != null ? _def.ExplodeSprite : _def.Sprite;
            if (!ClassicMonster.Sprites.TryGet(sprite, st.Frame, ClassicRules.Rotation(viewToThing, facing), out e)) return;
            Material mat; Mesh mesh;
            if (ClassicMonster.Ammo.SpriteParts(e.Lump, -1, out mat, out mesh, e.Flip, false, true))
            {
                _mf.sharedMesh = mesh;
                _mr.sharedMaterial = mat;
                // Centre the sprite on the missile.
                _mf.transform.localPosition = -Vector3.up * mesh.bounds.center.y;
            }
            AmmoSystem.Billboard(transform, eye);
        }
    }

    /// <summary>The arch-vile's fire (MT_FIRE): burns on its target, between it and the vile, until its animation ends.</summary>
    public sealed class VileFlame : MonoBehaviour
    {
        private static readonly FrameStep[] Frames = FrameStep.Parse(
            "A2*,B2*,A2*,B2*,C2*,B2*,C2*,B2*,C2*,D2*,C2*,D2*,E2*,D2*,E2*,D2*,E2*,F2*,E2*,F2*,G2*,H2*,G2*,H2*,G2*,H2*");
        private ClassicMonster _vile, _on;
        private int _step;
        private float _next;
        private MeshFilter _mf;
        private MeshRenderer _mr;

        public static VileFlame Start(ClassicMonster vile, ClassicMonster on)
        {
            var go = new GameObject("VileFire");
            go.transform.SetParent(ClassicMonster.Root, true);
            var f = go.AddComponent<VileFlame>();
            f._vile = vile; f._on = on;
            var spr = new GameObject("Sprite");
            spr.transform.SetParent(go.transform, false);
            f._mf = spr.AddComponent<MeshFilter>();
            f._mr = spr.AddComponent<MeshRenderer>();
            f._mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            f._next = Time.time + Frames[0].Tics / 35f;
            f.Follow();
            f.SetFrame();
            DoomSfx.Play("DSFLAMST", go.transform.position, 1f);
            return f;
        }

        private void Follow()
        {
            var body = Rig.Body;
            Vector3 feet;
            if (_on != null) feet = _on.Feet;
            else if (body != null && body.Head != null)
                feet = Rig.Feet;
            else return;
            var toVile = _vile != null ? _vile.transform.position - feet : Vector3.zero;
            toVile.y = 0f;
            // A_Fire: 24 units in front of the target.
            transform.position = feet + (toVile.sqrMagnitude > 1e-6f ? toVile.normalized * (24f * ClassicMonster.S) : Vector3.zero);
        }

        private void SetFrame()
        {
            SpriteIndex.Entry e;
            if (!ClassicMonster.Sprites.TryGet("FIRE", Frames[_step].Frame, 1, out e)) return;
            Material mat; Mesh mesh;
            if (ClassicMonster.Ammo.SpriteParts(e.Lump, -1, out mat, out mesh, e.Flip, false, true)) { _mf.sharedMesh = mesh; _mr.sharedMaterial = mat; }
        }

        private void Update()
        {
            if (_on != null && (_on.IsDead || !_on.gameObject.activeInHierarchy)) { Destroy(gameObject); return; }
            Follow();
            while (Time.time >= _next)
            {
                if (++_step >= Frames.Length) { Destroy(gameObject); return; }
                _next += Frames[_step].Tics / 35f;
                if (_step == 10) DoomSfx.Play("DSFLAME", transform.position, 0.8f); // A_FireCrackle
                SetFrame();
            }
            var body = Rig.Body;
            if (body != null && body.Head != null) AmmoSystem.Billboard(transform, body.Head.position);
        }
    }

    /// <summary>Doom's little hit effects: bullet puffs (PUFF, rising) and blood (BLUD, falling).</summary>
    public sealed class DoomFx : MonoBehaviour
    {
        private static readonly List<DoomFx> All = new List<DoomFx>();
        private static readonly Random Rng = new Random();

        private string _sprite;
        private string _frames;
        private int _frame;
        private float _next, _tics;
        private bool _bright;
        private float _vy;        // m/s
        private float _gravity;   // m/s²
        private MeshFilter _mf;
        private MeshRenderer _mr;

        /// <summary>S_PUFF: PUFF A-D, 4 tics each, fullbright, drifting up 1 unit per tic.</summary>
        public static void Puff(Vector3 at)
        {
            Spawn("PUFF", "ABCD", 4f, true, at + Vector3.up * ((Rng.Next(256) - Rng.Next(256)) / 64f * ClassicMonster.S), 35f * ClassicMonster.S, 0f);
        }

        /// <summary>P_SpawnBlood: BLUD C-B-A, 8 tics each; small hits start further along (smaller splash).
        /// It's thrown up 2 units per tic and falls back with gravity.</summary>
        public static void Blood(Vector3 at, int damage)
        {
            char start = ClassicRules.BloodStartFrame(damage);
            string frames = start == 'C' ? "CBA" : start == 'B' ? "BA" : "A";
            Spawn("BLUD", frames, 8f - Rng.Next(4), false, at + Vector3.up * ((Rng.Next(256) - Rng.Next(256)) / 64f * ClassicMonster.S),
                  2f * 35f * ClassicMonster.S, 35f * 35f * ClassicMonster.S);
        }

        private static void Spawn(string sprite, string frames, float tics, bool bright, Vector3 at, float vy, float gravity)
        {
            if (ClassicMonster.Ammo == null || ClassicMonster.Root == null || All.Count > 120) return;
            var go = new GameObject("Fx_" + sprite);
            go.transform.SetParent(ClassicMonster.Root, true);
            go.transform.position = at;
            var fx = go.AddComponent<DoomFx>();
            fx._sprite = sprite; fx._frames = frames; fx._tics = tics; fx._bright = bright; fx._vy = vy; fx._gravity = gravity;
            var spr = new GameObject("Sprite");
            spr.transform.SetParent(go.transform, false);
            fx._mf = spr.AddComponent<MeshFilter>();
            fx._mr = spr.AddComponent<MeshRenderer>();
            fx._mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            fx._next = Time.time + tics / 35f;
            fx.SetFrame();
            All.Add(fx);
        }

        public static void ClearAll()
        {
            foreach (var f in All.ToArray()) if (f != null) Destroy(f.gameObject);
            All.Clear();
        }

        private void OnDestroy() { All.Remove(this); }

        private void SetFrame()
        {
            Material mat; Mesh mesh;
            if (ClassicMonster.Ammo.SpriteParts(_sprite + _frames[_frame] + "0", _bright ? -1 : 160, out mat, out mesh, false, false, true))
            {
                _mf.sharedMesh = mesh;
                _mr.sharedMaterial = mat;
                _mf.transform.localPosition = -Vector3.up * mesh.bounds.center.y;
            }
        }

        private void Update()
        {
            var body = Rig.Body;
            if (body != null && body.Head != null) AmmoSystem.Billboard(transform, body.Head.position);
            _vy -= _gravity * Time.deltaTime;
            transform.position += Vector3.up * (_vy * Time.deltaTime);
            if (Time.time < _next) return;
            _next = Time.time + _tics / 35f;
            if (++_frame >= _frames.Length) { Destroy(gameObject); return; }
            SetFrame();
        }
    }

    /// <summary>On a monster's sprite: H3VR2's ballistics call IGetHit on the collider they hit, so hits on the sprite's
    /// box are passed to the monster.</summary>
    public sealed class SpriteHitbox : MonoBehaviour, Footlong.Ballistics.IGetHit, Footlong.IGetBluntHit
    {
        public ClassicMonster Owner;
        public void OnHit(in Footlong.Ballistics.HitSummary hit) { if (Owner != null) Owner.OnHit(in hit); }
        public void BluntHit(Footlong.BluntHitSummary summary) { if (Owner != null) Owner.BluntHit(summary); }
    }
}
