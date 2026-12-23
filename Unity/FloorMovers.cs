using System;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;
using UnityEngine.AI;

namespace DoomLoader.Unity
{
    /// <summary>Doom's teleport fog (TFOG). H3VR2 port: needs the sprite helpers of DLH3VR's AmmoSystem, which isn't
    /// ported yet, so only the sound plays (see the callers).</summary>
    public static class TeleportFog
    {
        public static void Spawn(Vector3 worldFloor) { }
    }

    /// <summary>Moves a "Floor_N" group: raising/lowering floors (move and stay) and lifts (down, wait, back up).</summary>
    public sealed class FloorMover : MonoBehaviour
    {
        private enum State { Idle, Moving, Wait, Return }

        public FloorMoverInfo Info;
        public float MetersPerUnit;
        private State _state = State.Idle;
        private float _height = float.NaN, _target, _speed, _returnTo, _waitUntil;
        private bool _lift;
        private const float LiftWait = 105f / 35f; // PLATWAIT = 3 s

        public bool Busy { get { return _state != State.Idle; } }
        private float Height { get { return float.IsNaN(_height) ? Info.Original : _height; } }
        /// <summary>The floor's height right now (Doom units).</summary>
        public float CurrentHeight { get { return Height; } }

        /// <summary>A floor came to rest (sector index): the monsters' NavMesh is rebuilt for its new height.</summary>
        public static event Action<int> Settled;
        private void RaiseSettled() { var h = Settled; if (h != null) h(Info.Sector); }

        /// <summary>A floor starts moving: monsters standing on it become riders until it stops.</summary>
        public static event Action<FloorMover> Started;
        private void RaiseStarted() { var h = Started; if (h != null) h(this); }

        /// <summary>World height of the floor's top right now.</summary>
        public float TopWorldY { get { return TopY; } }

        public bool Trigger(int target, float speed, bool lift)
        {
            if (Busy) return false;
            _height = Height;
            if (Mathf.Approximately(_height, target)) return false;
            _target = Mathf.Clamp(target, Info.Low, Info.High);
            _speed = speed; _lift = lift; _returnTo = _height;
            _state = State.Moving;
            DoomSfx.Play(lift ? "DSPSTART" : "DSSTNMOV", SoundPos(), 0.8f);
            RaiseStarted();
            return true;
        }

        /// <summary>Jump straight to a height (used when a level is rebuilt after a floor already moved).</summary>
        public void SnapTo(int height)
        {
            _height = Mathf.Clamp(height, Info.Low, Info.High);
            var p = transform.localPosition;
            p.y = (_height - Info.Original) * MetersPerUnit;
            transform.localPosition = p;
            if (Rb != null) Rb.position = transform.position;
            _state = State.Idle;
            RaiseSettled();
        }

        // ------------------------------------------------------------------ physics: move through the rigidbody, carry riders

        private Rigidbody _rb;
        private Rigidbody Rb
        {
            get
            {
                if (_rb == null)
                {
                    _rb = GetComponent<Rigidbody>() ?? gameObject.AddComponent<Rigidbody>();
                    _rb.isKinematic = true; _rb.useGravity = false;
                    _rb.interpolation = RigidbodyInterpolation.Interpolate;
                }
                return _rb;
            }
        }

        private bool _haveFootprint;
        private Vector2 _footMin, _footMax; // world XZ of the floor's top
        private readonly Collider[] _hits = new Collider[64];
        private readonly HashSet<Rigidbody> _carried = new HashSet<Rigidbody>();

        /// <summary>The floor's footprint, from its own geometry (the edge walls hang below it, inside the same XZ).</summary>
        private void FindFootprint()
        {
            _haveFootprint = true;
            bool any = false;
            foreach (var mc in GetComponentsInChildren<MeshCollider>())
            {
                if (mc.sharedMesh == null) continue;
                var b = mc.sharedMesh.bounds;
                for (int c = 0; c < 8; c++)
                {
                    var w = mc.transform.TransformPoint(new Vector3((c & 1) == 0 ? b.min.x : b.max.x, (c & 2) == 0 ? b.min.y : b.max.y, (c & 4) == 0 ? b.min.z : b.max.z));
                    if (!any) { _footMin = _footMax = new Vector2(w.x, w.z); any = true; }
                    else { _footMin = Vector2.Min(_footMin, new Vector2(w.x, w.z)); _footMax = Vector2.Max(_footMax, new Vector2(w.x, w.z)); }
                }
            }
            if (!any) _footMin = _footMax = new Vector2(transform.position.x, transform.position.z);
        }

        /// <summary>World height of the floor's top right now.</summary>
        private float TopY { get { return transform.parent != null ? transform.parent.TransformPoint(new Vector3(0f, Height * MetersPerUnit, 0f)).y : Height * MetersPerUnit; } }

        /// <summary>Loose physics objects resting on the floor (guns, magazines, rounds...) move with it by <paramref name="dy"/>.
        /// Held items, things on your quickbelt, Sosigs and the player are left alone (they look after themselves).</summary>
        private void CarryRiders(float dy, float vy)
        {
            if (!_haveFootprint) FindFootprint();
            var size = _footMax - _footMin;
            if (size.x < 0.05f || size.y < 0.05f) return;
            float top = TopY - dy; // where the riders were resting before this step
            var center = new Vector3((_footMin.x + _footMax.x) * 0.5f, top + 0.6f, (_footMin.y + _footMax.y) * 0.5f);
            var half = new Vector3(size.x * 0.5f - 0.02f, 0.62f, size.y * 0.5f - 0.02f);
            int n = Physics.OverlapBoxNonAlloc(center, half, _hits, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            _carried.Clear();
            for (int i = 0; i < n; i++)
            {
                var rb = _hits[i].attachedRigidbody;
                if (rb == null || rb == _rb || rb.isKinematic || !_carried.Add(rb)) continue;
                if (rb.transform.IsChildOf(transform)) continue;
                var held = rb.GetComponentInParent<Footlong.Interactable>();
                if (held != null && held.IsBeingHeld) continue;
                var stored = rb.GetComponentInParent<Footlong.Storable>();
                if (stored != null && (stored.IsInStorage || stored.IsHarnessed)) continue;
                if (rb.GetComponentInParent<Footlong.Player>() != null || rb.GetComponentInParent<Footlong.Sosig>() != null) continue;
                if (rb.position.y < top - 0.1f) continue; // under the floor's top, not on it
                rb.position += Vector3.up * dy;
                var v = rb.linearVelocity;
                if (vy > 0f ? v.y < vy : v.y > vy) v.y = vy; // ride the floor instead of sinking into it or being left behind
                rb.linearVelocity = v;
                rb.WakeUp();
            }
        }

        private void FixedUpdate()
        {
            switch (_state)
            {
                case State.Moving:
                    if (MoveTo(_target))
                    {
                        DoomSfx.Play(_lift ? "DSPSTOP" : "DSPSTOP", SoundPos(), 0.8f);
                        if (_lift) { _state = State.Wait; _waitUntil = Time.time + LiftWait; }
                        else _state = State.Idle;
                        RaiseSettled();
                    }
                    break;
                case State.Wait:
                    if (Time.time >= _waitUntil) { _state = State.Return; DoomSfx.Play("DSPSTART", SoundPos(), 0.8f); RaiseStarted(); }
                    break;
                case State.Return:
                    if (MoveTo(_returnTo)) { _state = State.Idle; DoomSfx.Play("DSPSTOP", SoundPos(), 0.8f); RaiseSettled(); }
                    break;
            }
        }

        private bool MoveTo(float target)
        {
            float before = _height;
            _height = Mathf.MoveTowards(_height, target, _speed * Time.fixedDeltaTime);
            float dy = (_height - before) * MetersPerUnit;
            if (dy != 0f)
            {
                CarryRiders(dy, dy / Time.fixedDeltaTime);
                // Through the rigidbody, so physics sees a moving floor (contacts get its velocity) rather than a teleport.
                var local = transform.localPosition;
                local.y = (_height - Info.Original) * MetersPerUnit;
                Rb.MovePosition(transform.parent != null ? transform.parent.TransformPoint(local) : local);
            }
            return Mathf.Approximately(_height, target);
        }

        private Vector3 SoundPos()
        {
            var r = GetComponentInChildren<Renderer>();
            return r != null ? r.bounds.center : transform.position;
        }
    }

    /// <summary>
    /// Fires line specials: walk-over lines when the player's path crosses them, switch lines when a hand touches the
    /// wall. Drives floors, remote doors, exits and teleporters, and flips switch textures with Doom's sounds.
    /// </summary>
    public sealed class LineTriggers : MonoBehaviour
    {
        public ManualLogSource Log;
        public float TouchRange = 0.15f;
        public bool RequireKeys;

        /// <summary>Called on an exit line (argument: secret exit).</summary>
        public Action<bool> OnExit;
        /// <summary>Called on a teleporter line with the destination.</summary>
        public Action<LineTrigger> OnTeleport;
        /// <summary>Material for a wall texture at a light level (used to flip switch textures).</summary>
        public Func<string, int, Material> MaterialFor;

        private DoomMap _map;
        private Transform _root;
        private float _s;
        private readonly List<LineTrigger> _triggers = new List<LineTrigger>();
        private readonly Dictionary<int, FloorMover> _movers = new Dictionary<int, FloorMover>();
        private readonly Dictionary<int, DoorController> _doors = new Dictionary<int, DoorController>();
        private readonly HashSet<int> _used = new HashSet<int>();
        private readonly Dictionary<int, float> _cooldown = new Dictionary<int, float>();
        private readonly Dictionary<int, List<SwitchPart>> _switchParts = new Dictionary<int, List<SwitchPart>>();
        private readonly List<KeyValuePair<float, int>> _flipBack = new List<KeyValuePair<float, int>>();
        private bool _havePrev;
        private Vector2 _prev;
        private string _mapName;

        private sealed class SwitchPart { public Renderer R; public string Tex; public int Light; }

        public void Init(DoomMap map, LevelGeometry geo, Transform root, float s,
                         Dictionary<int, FloorMover> movers, Dictionary<int, DoorController> doors)
        {
            _map = map; _root = root; _s = s;
            _triggers.Clear(); _triggers.AddRange(geo.Triggers);
            _movers.Clear(); foreach (var kv in movers) _movers[kv.Key] = kv.Value;
            _doors.Clear(); foreach (var kv in doors) _doors[kv.Key] = kv.Value;
            _cooldown.Clear(); _flipBack.Clear();
            _havePrev = false;

            // Switch surfaces are named "Switch_<line>|<texture>|<light>" by the LevelBuilder.
            _switchParts.Clear();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!r.name.StartsWith("Switch_")) continue;
                var parts = r.name.Substring(7).Split('|');
                int line, light;
                if (parts.Length < 3 || !int.TryParse(parts[0], out line) || !int.TryParse(parts[2], out light)) continue;
                List<SwitchPart> list;
                if (!_switchParts.TryGetValue(line, out list)) _switchParts[line] = list = new List<SwitchPart>();
                list.Add(new SwitchPart { R = r, Tex = parts[1], Light = light });
            }

            if (_mapName != map.Name) { _used.Clear(); _mapName = map.Name; }
            else
            {
                // Same map rebuilt (rescale): one-shot lines already used keep their effect.
                foreach (var t in _triggers)
                {
                    if (!_used.Contains(t.Line)) continue;
                    FlipSwitch(t.Line);
                    if (t.Action == TriggerAction.Floor && !t.Lift)
                        foreach (int sec in t.Sectors) { FloorMover mv; if (_movers.TryGetValue(sec, out mv)) mv.SnapTo(t.FloorTarget[sec]); }
                    if (t.Action == TriggerAction.Door)
                        foreach (int sec in t.Sectors) { DoorController dc; if (_doors.TryGetValue(sec, out dc)) dc.Remote(t.Door, 10000f); }
                }
            }

            int sw = 0, walk = 0;
            foreach (var t in _triggers) if (t.IsSwitch) sw++; else walk++;
            Log.LogInfo(_triggers.Count + " line triggers (" + sw + " switches, " + walk + " walk-over), " + _movers.Count + " moving floors, " + _doors.Count + " doors.");
        }

        public void Clear() { _triggers.Clear(); _movers.Clear(); _doors.Clear(); _root = null; }

        /// <summary>New game: every once-only line works again.</summary>
        public void ResetUsed() { _used.Clear(); _mapName = null; }

        /// <summary>Forget the last position (after a teleport) so the jump isn't treated as walking across lines.</summary>
        public void ResetPath() { _havePrev = false; }

        private Vector2 DoomXY(Vector3 world)
        {
            var l = _root.InverseTransformPoint(world);
            return new Vector2(l.x / _s, l.z / _s);
        }

        private void Update()
        {
            if (_root == null) return;
            var body = Rig.Body;
            if (body == null || body.Head == null) return;

            for (int i = _flipBack.Count - 1; i >= 0; i--)
                if (Time.time >= _flipBack[i].Key) { FlipSwitch(_flipBack[i].Value); _flipBack.RemoveAt(i); }

            UpdateMonsters();

            var cur = DoomXY(body.Head.position);
            // A jump of more than ~2 m in one frame is a teleport/respawn, not walking: don't trigger lines along it.
            bool walked = _havePrev && (cur - _prev).magnitude * _s < 2f;

            foreach (var t in _triggers)
            {
                if (_used.Contains(t.Line) || t.MonsterOnly) continue;
                var l = _map.Linedefs[t.Line];
                var a = _map.Vertices[l.V1]; var b = _map.Vertices[l.V2];
                var A = new Vector2((float)a.X, (float)a.Y); var B = new Vector2((float)b.X, (float)b.Y);
                bool fire = false;

                if (t.IsWalk)
                {
                    fire = walked && SegmentsCross(_prev, cur, A, B);
                    // Teleporters only work from the front (right-hand) side, as in Doom.
                    if (fire && t.Action == TriggerAction.Teleport && Cross(B - A, _prev - A) >= 0f) fire = false;
                }
                else
                {
                    float cd;
                    if (_cooldown.TryGetValue(t.Line, out cd) && Time.time < cd) continue;
                    foreach (var h in Rig.Hands)
                    {
                        if (h == null) continue;
                        if (DistToSegment(DoomXY(h.position), A, B) * _s < TouchRange) { fire = true; break; }
                    }
                }

                if (!fire) continue;
                var where = _root.TransformPoint(new Vector3((A.x + B.x) * 0.5f * _s, 0f, (A.y + B.y) * 0.5f * _s));
                where.y = body.Head.position.y;
                bool did = Fire(t, where);

                if (t.IsSwitch)
                {
                    _cooldown[t.Line] = Time.time + 1f;
                    if (did || !t.Repeats)
                    {
                        DoomSfx.Play(t.Action == TriggerAction.Exit ? "DSSWTCHX" : "DSSWTCHN", where);
                        FlipSwitch(t.Line);
                        if (t.Repeats) _flipBack.Add(new KeyValuePair<float, int>(Time.time + 1f, t.Line));
                    }
                }
                if (!t.Repeats && did) _used.Add(t.Line);
                if (did) Log.LogInfo("Line " + t.Line + " (special " + t.Special + ", " + t.Action + ") used");
                if (did && t.Action == TriggerAction.Teleport) { _havePrev = false; return; }
            }

            _prev = cur; _havePrev = true;
        }

        // ------------------------------------------------------------------ monster teleporters

        /// <summary>Live monsters (Sosig or classic), supplied by the monster manager.</summary>
        public Func<List<MonsterManager.MonsterHandle>> Monsters;

        private sealed class MonsterTrack
        {
            public Vector2 Prev;
            public float NextLure;
            public int LureLine = -1;
            public bool LureBack;     // heading for the far side (second leg)
        }

        private readonly Dictionary<object, MonsterTrack> _tracks = new Dictionary<object, MonsterTrack>();
        private float _nextMonsterTick;

        /// <summary>
        /// Doom monsters use teleport lines (39/97, and the monster-only 125/126) when they walk over them from the front.
        /// Awake monsters that can't reach you on foot (sealed monster closets) are steered over the nearest such line,
        /// the way Doom's wandering closet monsters eventually step onto it.
        /// </summary>
        private void UpdateMonsters()
        {
            if (Monsters == null || Time.time < _nextMonsterTick) return;
            _nextMonsterTick = Time.time + 0.1f;
            var body = Rig.Body;
            var handles = Monsters();
            var seen = new HashSet<object>();

            foreach (var h in handles)
            {
                seen.Add(h.Key);
                var cur = DoomXY(h.Feet);
                MonsterTrack tr;
                if (!_tracks.TryGetValue(h.Key, out tr)) { _tracks[h.Key] = new MonsterTrack { Prev = cur }; continue; }

                bool teleported = false;
                if ((cur - tr.Prev).magnitude * _s < 3f)
                {
                    foreach (var t in _triggers)
                    {
                        if (!t.MonstersUse || _used.Contains(t.Line)) continue;
                        Vector2 A, B; LineEnds(t.Line, out A, out B);
                        if (!SegmentsCross(tr.Prev, cur, A, B)) continue;
                        if (t.Action != TriggerAction.Teleport)
                        {
                            // Lifts (10, 88) and the W1 door (4): a monster walking over the line sets it off, as in Doom.
                            var where = _root.TransformPoint(new Vector3((A.x + B.x) * 0.5f * _s, 0f, (A.y + B.y) * 0.5f * _s));
                            where.y = h.Feet.y + 1f;
                            bool did = Fire(t, where);
                            if (did && !t.Repeats) _used.Add(t.Line);
                            if (did) Log.LogInfo("Line " + t.Line + " (special " + t.Special + ") set off by a monster");
                            continue;
                        }
                        if (!t.HasDest || Cross(B - A, tr.Prev - A) >= 0f) continue; // teleporters: front side only
                        if (!DestFree(t, h, handles, body)) continue;
                        var from = h.Feet;
                        var dest = _root.TransformPoint(new Vector3(t.DestX * _s, t.DestFloor * _s, t.DestY * _s));
                        h.Teleport(dest, t.DestAngle);
                        TeleportFog.Spawn(from); TeleportFog.Spawn(dest);
                        DoomSfx.Play("DSTELEPT", from); DoomSfx.Play("DSTELEPT", dest);
                        if (!t.Repeats) _used.Add(t.Line);
                        tr.Prev = new Vector2(t.DestX, t.DestY);
                        tr.LureLine = -1; tr.LureBack = false;
                        teleported = true;
                        break;
                    }
                }
                if (!teleported) tr.Prev = cur;
                if (!teleported && h.Awake) Lure(h, tr, body);
            }

            // Forget monsters that are gone.
            if (_tracks.Count > seen.Count)
            {
                var dead = new List<object>();
                foreach (var k in _tracks.Keys) if (!seen.Contains(k)) dead.Add(k);
                foreach (var k in dead) _tracks.Remove(k);
            }
        }

        private void LineEnds(int line, out Vector2 A, out Vector2 B)
        {
            var l = _map.Linedefs[line];
            var a = _map.Vertices[l.V1]; var b = _map.Vertices[l.V2];
            A = new Vector2((float)a.X, (float)a.Y); B = new Vector2((float)b.X, (float)b.Y);
        }

        /// <summary>Doom refuses a monster teleport onto someone (it tries again next time).</summary>
        private bool DestFree(LineTrigger t, MonsterManager.MonsterHandle self, List<MonsterManager.MonsterHandle> all, Rig.BodyRef body)
        {
            var d = new Vector2(t.DestX, t.DestY);
            foreach (var o in all)
                if (o.Key != self.Key && (DoomXY(o.Feet) - d).magnitude < 40f) return false;
            if (body != null && body.Head != null && (DoomXY(body.Head.position) - d).magnitude < 40f) return false;
            return true;
        }

        private void Lure(MonsterManager.MonsterHandle h, MonsterTrack tr, Rig.BodyRef body)
        {
            if (h.Agent == null || !h.Agent.enabled || !h.Agent.isOnNavMesh || body == null || body.Head == null) return;
            if (Time.time < tr.NextLure) return;
            tr.NextLure = Time.time + 1f;

            if (tr.LureLine < 0)
            {
                // Only when you can't be reached on foot.
                NavMeshHit ph;
                if (!MonsterManager.Sample(body.Head.position - Vector3.up * 1.4f, out ph, 3f, NavMesh.AllAreas)) return;
                var path = new NavMeshPath();
                if (NavMesh.CalculatePath(h.Agent.nextPosition, ph.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete)
                    return;

                // The nearest monster teleporter this monster can walk to (approaching from its front side).
                float best = float.MaxValue;
                foreach (var t in _triggers)
                {
                    if (!t.MonstersUse || !t.HasDest || _used.Contains(t.Line)) continue;
                    var front = LurePoint(t.Line, false);
                    float dist = (front - h.Feet).magnitude;
                    if (dist > best || dist > 40f) continue;
                    var p = new NavMeshPath();
                    NavMeshHit fh;
                    if (!MonsterManager.Sample(front, out fh, 1f, NavMesh.AllAreas)) continue;
                    if (!NavMesh.CalculatePath(h.Agent.nextPosition, fh.position, NavMesh.AllAreas, p) || p.status != NavMeshPathStatus.PathComplete) continue;
                    // ...and only toward a destination from which you can be reached.
                    NavMeshHit dh;
                    var dest = _root.TransformPoint(new Vector3(t.DestX * _s, t.DestFloor * _s, t.DestY * _s));
                    if (!MonsterManager.Sample(dest, out dh, 2f, NavMesh.AllAreas)) continue;
                    var dp = new NavMeshPath();
                    if (!NavMesh.CalculatePath(dh.position, ph.position, NavMesh.AllAreas, dp) || dp.status != NavMeshPathStatus.PathComplete) continue;
                    best = dist; tr.LureLine = t.Line; tr.LureBack = false;
                }
                if (tr.LureLine < 0) return;
            }

            // Leg 1: to the front of the line. Leg 2: across it.
            var target = LurePoint(tr.LureLine, tr.LureBack);
            if (!tr.LureBack && (target - h.Feet).magnitude < 0.6f) { tr.LureBack = true; target = LurePoint(tr.LureLine, true); }
            NavMeshHit th;
            if (MonsterManager.Sample(target, out th, 1f, NavMesh.AllAreas)) h.Steer(th.position);
            else tr.LureLine = -1;
        }

        /// <summary>A point 24 units in front of (or behind) the middle of a line, at floor level of that side.</summary>
        private Vector3 LurePoint(int line, bool back)
        {
            Vector2 A, B; LineEnds(line, out A, out B);
            var d = B - A;
            var n = new Vector2(-d.y, d.x).normalized; // points to the back side
            var p = (A + B) * 0.5f + n * (back ? 24f : -24f);
            var l = _map.Linedefs[line];
            int side = back ? l.Back : l.Front;
            float floor = side >= 0 ? _map.Sectors[_map.Sidedefs[side].Sector].Floor : 0;
            return _root.TransformPoint(new Vector3(p.x * _s, floor * _s, p.y * _s));
        }

        private bool Fire(LineTrigger t, Vector3 where)
        {
            switch (t.Action)
            {
                case TriggerAction.Floor:
                    {
                        bool any = false;
                        foreach (int sec in t.Sectors)
                        {
                            FloorMover mv; int target;
                            if (_movers.TryGetValue(sec, out mv) && t.FloorTarget.TryGetValue(sec, out target) && mv.Trigger(target, t.Speed, t.Lift)) any = true;
                        }
                        return any;
                    }
                case TriggerAction.Door:
                    {
                        if (t.Key != DoorKey.None && RequireKeys && (DoorController.Player == null || !DoorController.Player.HasKey(t.Key)))
                        {
                            DoomSfx.Play("DSNOWAY", where);
                            Hud.Message("You need a " + KeyDef.ColorName(t.Key) + " key to activate this object");
                            return false;
                        }
                        bool any = false;
                        foreach (int sec in t.Sectors) { DoorController dc; if (_doors.TryGetValue(sec, out dc) && dc.Remote(t.Door, t.Speed)) any = true; }
                        return any;
                    }
                case TriggerAction.Exit:
                    if (OnExit != null) OnExit(t.SecretExit);
                    return true;
                case TriggerAction.Teleport:
                    if (!t.HasDest || OnTeleport == null) return false;
                    DoomSfx.Play("DSTELEPT", where);
                    OnTeleport(t);
                    return true;
            }
            return false;
        }

        /// <summary>Swap SW1xxxx <-> SW2xxxx on a switch line's surfaces.</summary>
        private void FlipSwitch(int line)
        {
            List<SwitchPart> parts;
            if (MaterialFor == null || !_switchParts.TryGetValue(line, out parts)) return;
            foreach (var p in parts)
            {
                if (p.R == null) continue;
                string other = p.Tex.StartsWith("SW1") ? "SW2" + p.Tex.Substring(3) : p.Tex.StartsWith("SW2") ? "SW1" + p.Tex.Substring(3) : null;
                if (other == null) continue;
                var mat = MaterialFor(other, p.Light);
                if (mat == null) continue;
                p.R.sharedMaterial = mat;
                p.Tex = other;
            }
        }

        private static float Cross(Vector2 a, Vector2 b) { return a.x * b.y - a.y * b.x; }

        private static bool SegmentsCross(Vector2 p1, Vector2 p2, Vector2 q1, Vector2 q2)
        {
            if ((p2 - p1).sqrMagnitude < 1e-6f) return false;
            float d1 = Cross(q2 - q1, p1 - q1), d2 = Cross(q2 - q1, p2 - q1);
            float d3 = Cross(p2 - p1, q1 - p1), d4 = Cross(p2 - p1, q2 - p1);
            return ((d1 > 0) != (d2 > 0)) && ((d3 > 0) != (d4 > 0));
        }

        private static float DistToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a; float len2 = ab.sqrMagnitude;
            float t = len2 > 1e-6f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / len2) : 0f;
            return (p - (a + ab * t)).magnitude;
        }
    }
}

