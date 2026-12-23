using System.Collections;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// Doom's exploding barrels: solid, shootable (by you), 20 health, and a 128-unit blast that hurts you,
    /// monsters and other barrels (chain reactions), throws loose objects around, and needs a clear line from the barrel.
    /// </summary>
    public sealed class Barrel : MonoBehaviour, Footlong.Ballistics.IGetHit, Footlong.IGetBluntHit
    {
        public static readonly List<Barrel> All = new List<Barrel>();
        /// <summary>Barrels already blown up on the current map (thing indices), so a rescale rebuild doesn't bring them back.</summary>
        public static readonly HashSet<int> Exploded = new HashSet<int>();
        public static string ExplodedMap;

        public AmmoSystem Ammo;
        public GameObject Sprite;
        public int ThingIndex;
        public int Light;
        public float MetersPerUnit;
        public int Layer;
        public ManualLogSource Log;

        private int _health = BarrelRules.Health;
        private bool _dead;
        private float _nextFrame;
        private int _frame;

        private void OnEnable() { All.Add(this); }
        private void OnDisable() { All.Remove(this); }

        private void Update()
        {
            var body = Rig.Body;
            if (Sprite != null && body != null && body.Head != null) AmmoSystem.Billboard(Sprite.transform, body.Head.position);
            if (_dead || Time.time < _nextFrame) return;
            _nextFrame = Time.time + 6f / 35f; // BAR1 A/B, 6 tics each
            _frame ^= 1;
            Ammo.SetSpriteFrame(Sprite, _frame == 0 ? "BAR1A0" : "BAR1B0", Light);
        }

        /// <summary>H3VR2 hits: bullets, pellets, fragments, blades. Each counts as one Doom hit (5-15), pellets as their share of Doom's shell.</summary>
        public void OnHit(in Footlong.Ballistics.HitSummary hit) { LastHitTime = Time.time; if (!_dead && Time.time >= SuppressRealUntil) Hurt(Mathf.Max(10, ShotCheck.PelletDamage(hit))); }
        public float SuppressRealUntil = -100f;
        public float LastHitTime = -100f;
        public bool Dead { get { return _dead; } }

        public void BluntHit(Footlong.BluntHitSummary summary) { if (!_dead && summary.strength > 3f) Hurt(10); }

        public void Hurt(int doomDamage)
        {
            if (_dead || doomDamage <= 0) return;
            _health -= doomDamage;
            if (_health <= 0) StartCoroutine(Explode());
        }

        private IEnumerator Explode()
        {
            _dead = true;
            Exploded.Add(ThingIndex);
            var col = GetComponent<Collider>();
            if (col != null) col.enabled = false; // Doom: a dying barrel is no longer solid
            float tic = 1f / 35f;
            Ammo.SetSpriteFrame(Sprite, "BEXPA0", -1);
            yield return new WaitForSeconds(5 * tic);
            Ammo.SetSpriteFrame(Sprite, "BEXPB0", -1);
            DoomSfx.Play("DSBAREXP", Center(), 1f);
            yield return new WaitForSeconds(5 * tic);
            Ammo.SetSpriteFrame(Sprite, "BEXPC0", -1);
            Blast(Center(), MetersPerUnit, Layer, this);
            yield return new WaitForSeconds(5 * tic);
            Ammo.SetSpriteFrame(Sprite, "BEXPD0", -1);
            yield return new WaitForSeconds(10 * tic);
            Ammo.SetSpriteFrame(Sprite, "BEXPE0", -1);
            yield return new WaitForSeconds(10 * tic);
            Destroy(gameObject);
        }

        private Vector3 Center() { return transform.position + Vector3.up * (BarrelRules.Height * 0.5f * MetersPerUnit); }

        // ------------------------------------------------------------------ the blast

        /// <summary>Doom's A_Explode around <paramref name="center"/>: 128 damage at the middle, minus one per unit of distance.</summary>
        public static void Blast(Vector3 center, float s, int layer, Barrel source, ClassicMonster attacker = null, int blast = BarrelRules.BlastDamage)
        {
            int mask = 1 << layer;

            // You.
            var body = Rig.Body;
            if (body != null && body.Head != null)
            {
                var chest = body.Head.position - Vector3.up * 0.4f;
                if (InReach(center, chest, s, 16, mask, blast))
                {
                    int dmg = BarrelRules.DamageAt((chest.x - center.x) / s, (chest.z - center.z) / s, 16, blast);
                    if (ThingFlags.Skill == 1) dmg /= 2; // I'm Too Young To Die halves damage taken
                    if (dmg > 0) Rig.HurtDoom(dmg, center);
                }
            }

            // Classic (sprite) monsters.
            foreach (var cm in ClassicMonster.All.ToArray())
            {
                if (cm == null || cm.IsDead || cm.Def.DoomType == 16 || cm.Def.DoomType == 7) continue; // Doom: bosses ignore splash
                var p = cm.Center;
                if (!InReach(center, p, s, cm.Def.Radius, mask, blast)) continue;
                int dmg = BarrelRules.DamageAt((p.x - center.x) / s, (p.z - center.z) / s, cm.Def.Radius, blast);
                if (dmg > 0) cm.Hurt(dmg, attacker, p); // a Cyberdemon's rocket makes its victims turn on it
            }


            // Other barrels (chain reactions).
            foreach (var b in All.ToArray())
            {
                if (b == null || b == source || b._dead) continue;
                var p = b.Center();
                if (!InReach(center, p, s, BarrelRules.Radius, mask, blast)) continue;
                b.Hurt(BarrelRules.DamageAt((p.x - center.x) / s, (p.z - center.z) / s, BarrelRules.Radius, blast));
            }

            // Loose objects (guns, magazines, bodies) get thrown about.
            float r = blast * s;
            var seen = new HashSet<Rigidbody>();
            foreach (var c in Physics.OverlapSphere(center, r, ~0, QueryTriggerInteraction.Ignore))
            {
                var rb = c.attachedRigidbody;
                if (rb == null || rb.isKinematic || !seen.Add(rb)) continue;
                rb.AddExplosionForce(6f, center, r, 0.5f, ForceMode.Impulse);
            }
        }

        /// <summary>Within the blast square (and roughly the same height), with nothing solid in between.</summary>
        private static bool InReach(Vector3 center, Vector3 target, float s, float targetRadius, int mask, int blast)
        {
            float reach = (blast + targetRadius) * s;
            if (Mathf.Abs(target.x - center.x) > reach || Mathf.Abs(target.z - center.z) > reach) return false;
            if (Mathf.Abs(target.y - center.y) > reach) return false;
            foreach (var hit in Physics.RaycastAll(center, target - center, (target - center).magnitude, mask, QueryTriggerInteraction.Ignore))
                if (hit.collider.GetComponent<Barrel>() == null && hit.collider.GetComponent<ClassicMonster>() == null && hit.collider.GetComponent<DoomDecoration>() == null) return false;
            return true;
        }

        // ------------------------------------------------------------------ placement

        /// <summary>Places the map's barrels (thing 2035).</summary>
        public static int SpawnAll(DoomMap map, LevelGeometryBuilder builder, AmmoSystem ammo, Transform root, float s, int layer, ManualLogSource log)
        {
            if (ExplodedMap != map.Name) { Exploded.Clear(); ExplodedMap = map.Name; }
            int n = 0;
            for (int ti = 0; ti < map.Things.Count; ti++)
            {
                var t = map.Things[ti];
                if (t.Type != BarrelRules.DoomType || !ThingFlags.Present(t.Flags) || Exploded.Contains(ti)) continue;
                int sec = builder.SectorAt(t.X, t.Y);
                if (sec < 0) continue;
                var S = map.Sectors[sec];

                var go = new GameObject("Barrel_" + ti);
                go.layer = layer;
                go.transform.SetParent(root, false);
                go.transform.localPosition = new Vector3(t.X * s, S.Floor * s, t.Y * s);
                var col = go.AddComponent<CapsuleCollider>();
                col.radius = BarrelRules.Radius * s;
                col.height = BarrelRules.Height * s;
                col.center = new Vector3(0f, BarrelRules.Height * 0.5f * s, 0f);

                var sprite = ammo.MakeSprite("BAR1A0", Vector3.zero, S.Light);
                if (sprite == null) { Object.Destroy(go); continue; }
                sprite.transform.SetParent(go.transform, false);
                sprite.transform.localPosition = Vector3.zero;

                var b = go.AddComponent<Barrel>();
                b.Ammo = ammo; b.Sprite = sprite; b.ThingIndex = ti; b.Light = S.Light; b.MetersPerUnit = s; b.Layer = layer; b.Log = log;
                ammo.AttachToFloor(go.transform); // a barrel on a lift rides it
                n++;
            }
            if (n > 0) log.LogInfo("Placed " + n + " barrels.");
            return n;
        }

        public static void ResetMap() { Exploded.Clear(); ExplodedMap = null; }
    }
}
