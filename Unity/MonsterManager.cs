using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx.Logging;
using DoomLoader.Doom;
using DoomLoader.Game;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

namespace DoomLoader.Unity
{
    /// <summary>
    /// DLH3VR's MonsterManager, classic half only (H3VR2 port: no Sosigs). Builds a runtime NavMesh from the level's
    /// collision (doors monsters can open left out so paths run through them; lifts followed as they move), spawns
    /// Doom's monsters as <see cref="ClassicMonster"/> sprites at their THINGS, lets them ride lifts and use teleport
    /// lines, drops their clips / shells as H3VR2 magazines, and wakes them when a gun goes off.
    /// </summary>
    public sealed class MonsterManager : MonoBehaviour
    {
        public ManualLogSource Log;
        public AmmoSystem Ammo;
        public SpriteIndex Sprites;
        public Weapons Weapons;
        public AmmoBox Box;
        /// <summary>Chance (0-1) that a zombieman / shotgun guy / chaingunner also drops its gun.</summary>
        public float WeaponDropChance = 0.25f;
        /// <summary>Doom sector -> current ceiling height (doors), for hearing and floating.</summary>
        public Func<int, float> CeilingOf;
        private readonly System.Random _dropRng = new System.Random();

        /// <summary>NavMesh.SamplePosition, but only accepting a point at about the height asked for (the host scene's
        /// own NavMesh, hundreds of meters under the Doom level, must not capture monsters).</summary>
        public static bool Sample(Vector3 p, out NavMeshHit hit, float radius, int areaMask)
        {
            if (!NavMesh.SamplePosition(p, out hit, radius, areaMask)) return false;
            return Mathf.Abs(hit.position.y - p.y) <= Mathf.Max(radius, 1f);
        }

        public static List<Vector3> LivePositions()
        {
            var r = new List<Vector3>();
            foreach (var c in ClassicMonster.All) if (c != null && !c.IsDead) r.Add(c.Feet);
            return r;
        }

        public sealed class MonsterHandle
        {
            public object Key;
            public Vector3 Feet;
            public bool Awake;
            public NavMeshAgent Agent;
            public Action<Vector3, float> Teleport; // world floor point, Doom angle
            public Action<Vector3> Steer;           // walk to this point
        }

        public List<MonsterHandle> Handles()
        {
            var r = new List<MonsterHandle>();
            foreach (var m in _monsters)
            {
                var c = m.Classic;
                if (m.Dead || c == null || c.IsDead) continue;
                r.Add(new MonsterHandle { Key = c, Feet = c.Feet, Awake = c.IsAwake, Agent = c.Agent, Teleport = c.TeleportTo, Steer = c.SteerTo });
            }
            return r;
        }

        private sealed class Monster
        {
            public ClassicMonster Classic;
            public int DoomType;
            public int ThingIndex;
            public bool Dead;
        }

        private readonly List<Monster> _monsters = new List<Monster>();
        private NavMeshDataInstance _navInstance;
        private NavMeshData _navData;
        private Coroutine _job;
        private int _generation;
        private float _nextPoll;
        private string _killedMap;
        private readonly HashSet<int> _killed = new HashSet<int>();

        public void ResetKills() { _killed.Clear(); _killedMap = null; }
        public int KilledCount { get { return _killed.Count; } }
        public int SpawnedCount { get { return _monsters.Count; } }

        public void Begin(DoomMap map, LevelGeometryBuilder builder, Transform levelRoot, float s)
        {
            Clear();
            if (_killedMap != map.Name) { _killed.Clear(); _killedMap = map.Name; }
            _job = StartCoroutine(BuildAndSpawn(map, builder, levelRoot, s, ++_generation));
        }

        public void Clear()
        {
            if (_job != null) { StopCoroutine(_job); _job = null; }
            _generation++;
            _monsters.Clear();
            ClassicMonster.ClearAll();
            Listening = false;
            if (_navInstance.valid) NavMesh.RemoveNavMeshData(_navInstance);
            _navInstance = default(NavMeshDataInstance);
            _navData = null;
            _navDirty = false; _navRebuilding = false; _navRoot = null;
            BuiltHeight.Clear();
            _classicRiders.Clear();
        }

        // ------------------------------------------------------------------ NavMesh that follows lifts and doors

        public static Dictionary<int, FloorMover> Movers = new Dictionary<int, FloorMover>();
        private static readonly Dictionary<int, float> BuiltHeight = new Dictionary<int, float>();
        private NavMeshBuildSettings _navSettings;
        private Bounds _navBounds;
        private Transform _navRoot;
        private bool _navDirty, _navRebuilding;
        private float _navRebuildAfter;
        private int _doorRebuilds, _navRebuildsLogged;

        private static List<NavMeshBuildSource> CollectSources(Transform root, out Bounds bounds)
        {
            bounds = new Bounds();
            var sources = new List<NavMeshBuildSource>();
            var stat = root.Find("Static");
            if (stat == null) return sources;
            var colliders = new List<MeshCollider>(stat.GetComponentsInChildren<MeshCollider>());
            foreach (Transform child in root)
            {
                if (child.name.StartsWith("Floor_")) colliders.AddRange(child.GetComponentsInChildren<MeshCollider>());
                var dc = child.GetComponent<DoorController>();
                if (dc != null && !dc.MonstersCanOpen && dc.IsClosed) colliders.AddRange(child.GetComponentsInChildren<MeshCollider>());
            }
            bool haveBounds = false;
            foreach (var mc in colliders)
            {
                if (mc.sharedMesh == null) continue;
                var m4 = mc.transform.localToWorldMatrix;
                sources.Add(new NavMeshBuildSource { shape = NavMeshBuildSourceShape.Mesh, sourceObject = mc.sharedMesh, transform = m4, area = 0 });
                var mb = mc.sharedMesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    var p = m4.MultiplyPoint3x4(new Vector3(
                        (corner & 1) == 0 ? mb.min.x : mb.max.x, (corner & 2) == 0 ? mb.min.y : mb.max.y, (corner & 4) == 0 ? mb.min.z : mb.max.z));
                    if (!haveBounds) { bounds = new Bounds(p, Vector3.zero); haveBounds = true; } else bounds.Encapsulate(p);
                }
            }
            return sources;
        }

        private static float MoverTravel()
        {
            float t = 0f;
            foreach (var kv in Movers) if (kv.Value != null) t = Mathf.Max(t, kv.Value.Info.High - kv.Value.Info.Low);
            return t;
        }

        private static void RecordBuiltHeights()
        {
            BuiltHeight.Clear();
            foreach (var kv in Movers) if (kv.Value != null) BuiltHeight[kv.Key] = kv.Value.CurrentHeight;
        }

        public void OnMoverSettled(int sector)
        {
            float built; FloorMover fm;
            if (!Movers.TryGetValue(sector, out fm) || fm == null) return;
            if (BuiltHeight.TryGetValue(sector, out built) && Mathf.Abs(built - fm.CurrentHeight) < 0.5f) { EndRides(sector); return; }
            _navDirty = true;
            _navRebuildAfter = Time.time + 0.1f;
        }

        public void OnDoorChanged(DoorController dc)
        {
            if (dc == null || dc.MonstersCanOpen || _navData == null) return;
            _navDirty = true;
            _navRebuildAfter = Time.time + 0.1f;
            _doorRebuilds++;
        }

        private readonly Dictionary<int, List<ClassicMonster>> _classicRiders = new Dictionary<int, List<ClassicMonster>>();

        public void OnMoverStarted(FloorMover fm)
        {
            if (fm == null || ClassicMonster.Builder == null || _navRoot == null) return;
            int sector = fm.Info.Sector;
            float top = fm.TopWorldY, s = ClassicMonster.S;
            List<ClassicMonster> cr;
            if (!_classicRiders.TryGetValue(sector, out cr)) _classicRiders[sector] = cr = new List<ClassicMonster>();
            foreach (var m in _monsters)
            {
                if (m.Dead || m.Classic == null || m.Classic.IsDead || m.Classic.Riding || m.Classic.Def.Float) continue;
                var pos = m.Classic.Feet;
                var local = _navRoot.InverseTransformPoint(pos) / s;
                if (ClassicMonster.Builder.SectorAt(local.x, local.z) != sector || Mathf.Abs(pos.y - top) > 1.0f) continue;
                m.Classic.BeginRide(fm);
                if (!cr.Contains(m.Classic)) cr.Add(m.Classic);
            }
        }

        private int EndRides(int sector)
        {
            int n = 0;
            List<ClassicMonster> cr;
            if (_classicRiders.TryGetValue(sector, out cr))
            {
                foreach (var c in cr) if (c != null && c.Riding) { c.EndRide(); n++; }
                cr.Clear();
            }
            return n;
        }

        private void UpdateNavRebuild()
        {
            if (!_navDirty || _navRebuilding || _job != null || _navData == null || _navRoot == null || Time.time < _navRebuildAfter) return;
            _navDirty = false;
            StartCoroutine(RebuildNav(_generation));
        }

        private IEnumerator RebuildNav(int gen)
        {
            _navRebuilding = true;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Bounds unused;
            var sources = CollectSources(_navRoot, out unused);
            var op = NavMeshBuilder.UpdateNavMeshDataAsync(_navData, _navSettings, sources, _navBounds);
            while (!op.isDone) { if (gen != _generation) { _navRebuilding = false; yield break; } yield return null; }
            var moved = new HashSet<int>();
            foreach (var kv in Movers)
            {
                float built;
                if (kv.Value != null && (!BuiltHeight.TryGetValue(kv.Key, out built) || Mathf.Abs(built - kv.Value.CurrentHeight) >= 0.5f)) moved.Add(kv.Key);
            }
            RecordBuiltHeights();
            int relocated = 0;
            foreach (int sec in moved) relocated += EndRides(sec);
            relocated += RelocateMonsters(moved);
            int doors = _doorRebuilds; _doorRebuilds = 0;
            if (_navRebuildsLogged++ < 20)
                Log.LogInfo("NavMesh updated (" + moved.Count + " moved floor(s), " + doors + " door(s)) in " + sw.ElapsedMilliseconds + " ms" +
                            (relocated > 0 ? "; " + relocated + " monster(s) put back on their floor" : "") + ".");
            _navRebuilding = false;
        }

        private int RelocateMonsters(HashSet<int> moved)
        {
            if (moved.Count == 0 || ClassicMonster.Builder == null || _navRoot == null) return 0;
            int n = 0;
            float s = ClassicMonster.S;
            foreach (var m in _monsters)
            {
                if (m.Dead || m.Classic == null || m.Classic.IsDead) continue;
                var pos = m.Classic.Feet;
                var local = _navRoot.InverseTransformPoint(pos) / s;
                int sec = ClassicMonster.Builder.SectorAt(local.x, local.z);
                FloorMover fm;
                if (sec < 0 || !moved.Contains(sec) || !Movers.TryGetValue(sec, out fm) || fm == null) continue;
                var floor = new Vector3(pos.x, _navRoot.TransformPoint(new Vector3(0f, fm.CurrentHeight * s, 0f)).y, pos.z);
                NavMeshHit hit;
                if (!Sample(floor, out hit, 1.5f, NavMesh.AllAreas)) continue;
                m.Classic.TeleportTo(hit.position, float.NaN);
                n++;
            }
            return n;
        }

        /// <summary>How far (m) the floor under a point has moved since the NavMesh was built.</summary>
        public static float MoverOffset(Vector3 feet)
        {
            if (Movers.Count == 0 || ClassicMonster.Builder == null || ClassicMonster.Root == null) return 0f;
            var local = ClassicMonster.Root.InverseTransformPoint(feet) / ClassicMonster.S;
            int sec = ClassicMonster.Builder.SectorAt(local.x, local.z);
            FloorMover fm; float built;
            if (sec < 0 || !Movers.TryGetValue(sec, out fm) || fm == null || !BuiltHeight.TryGetValue(sec, out built)) return 0f;
            return (fm.CurrentHeight - built) * ClassicMonster.S;
        }

        // ------------------------------------------------------------------ spawning

        private IEnumerator BuildAndSpawn(DoomMap map, LevelGeometryBuilder builder, Transform root, float s, int gen)
        {
            var classic = new Dictionary<int, ClassicDef>();
            var noSprites = new List<string>();
            foreach (var kv in ClassicDef.ByType)
            {
                SpriteIndex.Entry probe;
                if (Sprites != null && Sprites.TryGet(kv.Value.Sprite, 'A', 1, out probe)) classic[kv.Key] = kv.Value;
                else noSprites.Add(kv.Value.Sprite);
            }
            if (noSprites.Count > 0) Log.LogInfo("No sprites in this WAD for: " + string.Join(", ", noSprites.ToArray()) + " (Doom 1 / Freedoom lack some DOOM II monsters).");

            var order = new List<int>();
            for (int ti = 0; ti < map.Things.Count; ti++)
            {
                var th = map.Things[ti];
                if (!_killed.Contains(ti) && classic.ContainsKey(th.Type) && ThingFlags.Present(th.Flags) && builder.SectorAt(th.X, th.Y) >= 0) order.Add(ti);
            }
            if (order.Count == 0) { Log.LogInfo("No monsters to spawn on " + map.Name + "."); _job = null; yield break; }

            // Let the new level settle (and the previous one finish being destroyed) before reading its geometry.
            yield return new WaitForFixedUpdate();
            yield return null;
            if (gen != _generation || root == null) yield break;

            const int agentType = 0; // Unity's built-in "Humanoid" agent type; the settings below size it for Doom
            var settings = NavMesh.GetSettingsByID(agentType);
            settings.agentClimb = Mathf.Max(settings.agentClimb, 24f * s + 0.02f); // Doom monsters step 24 units
            settings.agentHeight = 56f * s - 0.12f;                                // 56-unit closets and lifts
            settings.agentRadius = Mathf.Clamp(20f * s, 0.2f, 0.45f);
            settings.minRegionArea = 0.05f;

            if (root.Find("Static") == null) { Log.LogError("Level has no Static group; cannot build NavMesh."); yield break; }
            Bounds bounds;
            var sources = CollectSources(root, out bounds);
            if (sources.Count == 0) { Log.LogError("No collision geometry for the NavMesh."); yield break; }
            bounds.Expand(new Vector3(2f, 2f + MoverTravel() * s * 2f, 2f));

            var sw = System.Diagnostics.Stopwatch.StartNew();
            _navData = new NavMeshData(agentType);
            _navInstance = NavMesh.AddNavMeshData(_navData);
            var op = NavMeshBuilder.UpdateNavMeshDataAsync(_navData, settings, sources, bounds);
            while (!op.isDone) { if (gen != _generation) yield break; yield return null; }
            _navSettings = settings; _navBounds = bounds; _navRoot = root;
            RecordBuiltHeights();
            int covered = Coverage(map, builder, root, s, order);
            Log.LogInfo("NavMesh for " + map.Name + " built in " + sw.ElapsedMilliseconds + " ms (" + sources.Count + " sources); covers " + covered + "/" + Math.Min(order.Count, 10) + " sampled spawn points.");
            if (covered == 0)
            {
                Log.LogWarning("NavMesh doesn't cover the spawn points; rebuilding synchronously.");
                if (_navInstance.valid) NavMesh.RemoveNavMeshData(_navInstance);
                _navData = NavMeshBuilder.BuildNavMeshData(settings, sources, bounds, Vector3.zero, Quaternion.identity);
                _navInstance = NavMesh.AddNavMeshData(_navData);
                yield return null;
                covered = Coverage(map, builder, root, s, order);
                Log.LogInfo("Rebuilt NavMesh covers " + covered + "/" + Math.Min(order.Count, 10) + " sampled spawn points.");
            }
            if (gen != _generation || root == null) yield break;

            ClassicMonster.Sprites = Sprites; ClassicMonster.Ammo = Ammo; ClassicMonster.Log = Log;
            ClassicMonster.Map = map; ClassicMonster.Builder = builder; ClassicMonster.Root = root; ClassicMonster.S = s;
            ClassicMonster.Layer = root.Find("Static").gameObject.layer;
            ClassicMonster.CeilingOf = CeilingOf;
            ClassicMonster.Flood = new SoundFlood(map);
            ClassicMonster.HeardAt = new float[map.Sectors.Count];
            for (int i = 0; i < ClassicMonster.HeardAt.Length; i++) ClassicMonster.HeardAt[i] = -1000f;
            Listening = true;

            int spawned = 0, failed = 0;
            foreach (int ti in order)
            {
                var t = map.Things[ti];
                var cdef = classic[t.Type];
                int sec = builder.SectorAt(t.X, t.Y);
                var floor = root.TransformPoint(new Vector3(t.X * s, map.Sectors[sec].Floor * s, t.Y * s));
                NavMeshHit hit;
                bool placed = Sample(floor, out hit, 1.5f, NavMesh.AllAreas);
                if (!placed && Sample(floor, out hit, 6f, NavMesh.AllAreas) && Mathf.Abs(hit.position.y - floor.y) < 24f * s) placed = true;
                if (!placed)
                {
                    if (++failed <= 8) Log.LogInfo("  could not place " + cdef.Sprite + " (thing " + ti + ", sector " + sec + ") on the NavMesh");
                    continue;
                }
                ClassicMonster cm = null;
                try { cm = ClassicMonster.Spawn(cdef, ti, t, hit.position, agentType); }
                catch (Exception ex) { Log.LogError("Classic monster spawn failed: " + ex); }
                if (cm == null) { failed++; continue; }
                _monsters.Add(new Monster { Classic = cm, DoomType = t.Type, ThingIndex = ti });
                spawned++;
            }
            Log.LogInfo("Spawned " + spawned + " classic monsters on " + map.Name + (failed > 0 ? " (" + failed + " not on the NavMesh)" : "") + ".");
            _job = null;
        }

        private int Coverage(DoomMap map, LevelGeometryBuilder builder, Transform root, float s, List<int> order)
        {
            int ok = 0;
            for (int i = 0; i < order.Count && i < 10; i++)
            {
                var t = map.Things[order[i]];
                int sec = builder.SectorAt(t.X, t.Y);
                if (sec < 0) continue;
                var p = root.TransformPoint(new Vector3(t.X * s, map.Sectors[sec].Floor * s, t.Y * s));
                NavMeshHit hit;
                if (Sample(p, out hit, 4f, NavMesh.AllAreas) && Mathf.Abs(hit.position.y - p.y) < 24f * s) ok++;
            }
            return ok;
        }

        // ------------------------------------------------------------------ deaths and drops

        private void Update()
        {
            if (Time.time < _nextPoll) return;
            _nextPoll = Time.time + 0.25f;
            UpdateNavRebuild();
            for (int i = _monsters.Count - 1; i >= 0; i--)
            {
                var m = _monsters[i];
                if (m.Dead && m.Classic != null && !m.Classic.IsDead) m.Dead = false; // raised by an arch-vile
                if (m.Dead) continue;
                if (m.Classic == null) { m.Dead = true; continue; }
                if (!m.Classic.IsDead) continue;
                m.Dead = true;
                _killed.Add(m.ThingIndex);
                DropFor(m.DoomType, m.Classic.Feet);
            }
        }

        /// <summary>Doom's drops (zombieman: clip, shotgun guy: shotgun, chaingunner: chaingun) as H3VR2 items: a magazine
        /// for that slot's gun, sometimes the gun itself.</summary>
        private void DropFor(int doomType, Vector3 pos)
        {
            MonsterDef md;
            if (Weapons == null || !MonsterDef.ByType.TryGetValue(doomType, out md)) return;
            NavMeshHit hit;
            if (Sample(pos, out hit, 2f, NavMesh.AllAreas)) pos = hit.position;
            int slot = md.WeaponDrop == DropWeapon.Shotgun ? 2001 : md.WeaponDrop == DropWeapon.Chaingun ? 2002 : 0;
            if (md.DropType != 0 && md.DropAmount > 0)
            {
                if (Box != null && Weapons.UseAmmoBox) Box.DropPickup(md.DropType, md.DropAmount, BesideCorpse(pos));
                else Weapons.DropAmmo(slot, BesideCorpse(pos));
            }
            if (md.WeaponDrop != DropWeapon.None && _dropRng.NextDouble() < WeaponDropChance) Weapons.DropGun(slot, pos);
        }

        private Vector3 BesideCorpse(Vector3 pos)
        {
            float s = ClassicMonster.S > 0f ? ClassicMonster.S : 1f / 32f;
            float a = (float)(_dropRng.NextDouble() * Math.PI * 2);
            var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
            float dist = 20f * s;
            RaycastHit hit;
            if (Physics.Raycast(pos + Vector3.up * 0.3f, dir, out hit, dist + 0.15f, 1 << ClassicMonster.Layer, QueryTriggerInteraction.Ignore) && hit.collider.GetComponent<ClassicMonster>() == null)
                dist = Mathf.Max(0f, hit.distance - 0.15f);
            return pos + dir * dist;
        }

        // ------------------------------------------------------------------ gunfire wakes monsters

        /// <summary>While a level's monsters are up, gunshots alert them (see <see cref="GunfirePatch"/>).</summary>
        public static bool Listening;

        /// <summary>
        /// H3VR2 tells its AI about every gunshot: FirearmBase calls AIManager.SoundEvent(profile, muzzle position,
        /// Team.Friendly) (Sosigs hear the player that way). The same call wakes Doom's monsters (DLH3VR used
        /// FVRSceneSettings.ShotFiredEvent). Patched by hand in <see cref="Install"/> so a missing method only logs.
        /// </summary>
        public static class GunfirePatch
        {
            /// <summary>For TubeMod.TryPatch, which reports a failure and takes the patch out again.</summary>
            public static void Install(Harmony h)
            {
                var m = AccessTools.Method(typeof(Footlong.AIManager), "SoundEvent",
                    new[] { typeof(Footlong.Content.PerceivableSoundProfile), typeof(Vector3), typeof(Footlong.AIManager.Team) });
                if (m == null) throw new MissingMethodException("AIManager.SoundEvent(profile, position, team)");
                h.Patch(m, postfix: new HarmonyMethod(typeof(GunfirePatch), "Postfix"));
            }

            private static void Postfix(Vector3 position, Footlong.AIManager.Team team)
            {
                if (!Listening || team != Footlong.AIManager.Team.Friendly) return;
                try { ClassicMonster.Alert(position); } catch (Exception) { }
                try { if (ShotCheck.Instance != null) ShotCheck.Instance.OnShot(position); } catch (Exception) { }
            }
        }
    }

    /// <summary>
    /// Doom-style hitscan backing up H3VR2's ballistics. On every shot of yours (the gunfire hook gives the muzzle
    /// position) a ray goes out of that gun's muzzle; if the first thing it meets is a monster or a barrel and H3VR2's
    /// own bullet hasn't hit it by the time it would have arrived, the hit is applied here. The first shots are
    /// logged with what the ray met, to see what H3VR2's bullets run into.
    /// </summary>
    public sealed class ShotCheck : MonoBehaviour
    {
        public static ShotCheck Instance;
        public ManualLogSource Log;
        public Weapons Weapons;
        public bool Enabled = true;
        public int ShotsToLog = 15;
        private readonly RaycastHit[] _hits = new RaycastHit[32];

        private void Awake() { Instance = this; }

        public void OnShot(Vector3 muzzlePos)
        {
            if (!MonsterManager.Listening) return;
            Transform muzzle = null; Footlong.FirearmBase gunRoot = null;
            float bestD = 0.35f;
            foreach (var g in FindObjectsByType<Footlong.FirearmBase>(FindObjectsSortMode.None))
            {
                Footlong.FirearmModules.Barrel[] barrels = null;
                try { barrels = g.GetBarrels(); } catch (Exception) { }
                if (barrels == null) continue;
                foreach (var b in barrels)
                {
                    var mt = b != null ? b.MuzzleTransform : null;
                    if (mt == null) continue;
                    float d = Vector3.Distance(mt.position, muzzlePos);
                    if (d < bestD) { bestD = d; muzzle = mt; gunRoot = g; }
                }
            }
            if (muzzle == null) { if (ShotsToLog > 0) { ShotsToLog--; Log.LogInfo("Shot check: no barrel at the muzzle position."); } return; }
            DoomAmmo type = DoomAmmo.Bullets;
            Footlong.Content.ItemDef gunDef = null;
            try { gunDef = AmmoBox.DefOf(gunRoot); if (gunDef != null && Weapons != null) type = Weapons.AmmoTypeOf(gunDef); } catch (Exception) { }
            int barrelCount = 1;
            try { var bs = gunRoot != null ? gunRoot.GetBarrels() : null; if (bs != null) barrelCount = bs.Length; } catch (Exception) { }
            if (type == DoomAmmo.Shells) { _shellAt = Time.time; _shellSuper = barrelCount >= 2; _shellPellets = PelletsOf(gunDef); }
            if (!Enabled) return;
            var dir = muzzle.forward;
            var origin = muzzle.position;
            var playerRoot = Rig.Player != null ? Rig.Player.transform : null;

            int n = Physics.RaycastNonAlloc(origin, dir, _hits, 300f, ~0, QueryTriggerInteraction.Ignore);
            Array.Sort(_hits, 0, n, Comparer<RaycastHit>.Create((a, b) => a.distance.CompareTo(b.distance)));
            Collider first = null; float dist = 0f;
            for (int i = 0; i < n; i++)
            {
                var c = _hits[i].collider;
                if (c == null) continue;
                if (gunRoot != null && c.transform.IsChildOf(gunRoot.transform.root)) continue; // the gun itself
                if (playerRoot != null && c.transform.IsChildOf(playerRoot)) continue;           // you
                var it = c.GetComponentInParent<Footlong.Interactable>();
                if (it != null && it.IsBeingHeld) continue;                                        // what you hold
                first = c; dist = _hits[i].distance; break;
            }
            ClassicMonster cm = null; Barrel barrel = null;
            if (first != null)
            {
                var hb = first.GetComponent<SpriteHitbox>();
                cm = hb != null ? hb.Owner : first.GetComponentInParent<ClassicMonster>();
                barrel = cm == null ? first.GetComponentInParent<Barrel>() : null;
            }
            if (ShotsToLog > 0)
            {
                ShotsToLog--;
                Log.LogInfo("Shot check: " + (first == null ? "nothing in front of the muzzle" :
                    "first hit " + first.name + " (layer " + LayerMask.LayerToName(first.gameObject.layer) + ", " + first.GetType().Name + ") at " + dist.ToString("0.0") + " m" +
                    (cm != null ? " = monster " + cm.Def.Sprite : barrel != null ? " = barrel" : "")));
            }
            if (cm == null && barrel == null) return;
            Apply(cm, barrel, dist, type, origin + dir * dist, barrelCount >= 2);
        }

        private static readonly System.Random Rng = new System.Random();
        private static int DoomRandom() { return Rng.Next(256); }

        private static float _shellAt = -100f;
        private static bool _shellSuper;
        private static int _shellPellets = 1;

        /// <summary>Doom pellets in one shell: the shotgun's 7, or half the super shotgun's 20 (it fires two shells at
        /// once; an H3VR2 double barrel fires them one by one).</summary>
        private static int DoomPellets(bool super) { return super ? 10 : 7; }

        /// <summary>Projectiles in the shell the gun comes with.</summary>
        private static int PelletsOf(Footlong.Content.ItemDef gun)
        {
            try
            {
                var rounds = gun.GetProperty<Footlong.Content.ItemFirearmDef>().DefaultRounds;
                return Mathf.Max(1, rounds[0].GetProperty<Footlong.Content.ItemRoundDef>().NumProjectiles);
            }
            catch (Exception) { return 9; }
        }

        /// <summary>Doom damage of H3VR2 pellets that hit by themselves (the aim's center missed, or the hitscan is off):
        /// a whole shell on target does what Doom's does, whatever its number of pellets. 0 = not from a shell just fired
        /// (pellets are under 5 g; slugs and most bullets aren't).</summary>
        public static int PelletDamage(in Footlong.Ballistics.HitSummary hit)
        {
            int n = hit.Hits.Length;
            if (n < 1 || _shellPellets < 2 || Time.time - _shellAt > 1f || hit.TotalMass / n > MaxPelletMass) return 0;
            float total = 0f;
            for (int i = 0; i < n; i++) total += 5 * (DoomRandom() % 3 + 1);
            return Mathf.Max(1, Mathf.RoundToInt(total * DoomPellets(_shellSuper) / _shellPellets));
        }
        private const float MaxPelletMass = 0.005f; // kg

        /// <summary>One shell of Doom's shotguns: 7 pellets (the super shotgun 10 of its 20), each 5, 10 or 15, spread sideways like
        /// P_GunShot's (P_Random - P_Random) &lt;&lt; 18 (up to ~5.6 degrees; the super shotgun ~11 and some vertical).
        /// A pellet lands if its sideways miss at this range is inside the monster's radius, so point blank all hit.</summary>
        private static int ShotgunDamage(float radius, float height, float dist, bool super)
        {
            int pellets = DoomPellets(super), total = 0;
            radius = Mathf.Max(0.1f, radius * ClassicMonster.S);
            height = Mathf.Max(0.3f, height * ClassicMonster.S);
            const float unit = 360f / 8192f; // one step of (P_Random - P_Random) << 18 (FINEANGLES units), in degrees
            for (int i = 0; i < pellets; i++)
            {
                float yaw = (DoomRandom() - DoomRandom()) * unit * (super ? 2f : 1f);
                float off = Mathf.Abs(Mathf.Tan(yaw * Mathf.Deg2Rad) * dist);
                if (off > radius) continue;
                if (super)
                {
                    float pitch = (DoomRandom() - DoomRandom()) * unit * 0.5f; // the super shotgun also spreads vertically
                    if (Mathf.Abs(Mathf.Tan(pitch * Mathf.Deg2Rad) * dist) > height * 0.5f) continue;
                }
                total += 5 * (DoomRandom() % 3 + 1);
            }
            return total;
        }

        /// <summary>Doom's hitscan is instant, so the hit lands on the trigger pull. H3VR2's own bullet, if it also hits
        /// on its way (it reaches the target after the bullet's flight time), is ignored as the same shot.</summary>
        private void Apply(ClassicMonster cm, Barrel barrel, float dist, DoomAmmo type, Vector3 at, bool super)
        {
            float window = dist / 300f + 0.25f;
            if (cm != null)
            {
                if (cm.IsDead) return;
                int pts;
                switch (type)
                {
                    case DoomAmmo.Shells: pts = ShotgunDamage(cm.Def.Radius, cm.Def.Height, dist, super); if (pts == 0) return; break;
                    case DoomAmmo.Rockets: pts = 100; break;
                    case DoomAmmo.Cells: pts = 20; break;
                    default: pts = ClassicRules.HitDamage(500f, ClassicRules.HitKind.Bullet, ClassicMonster.Tuning); break;
                }
                cm.SuppressRealUntil = Time.time + window;
                if (ClassicMonster.HitsToLog > 0 && Log != null) { ClassicMonster.HitsToLog--; Log.LogInfo("Hitscan: " + cm.Def.Sprite + " took " + pts + " at " + dist.ToString("0.0") + " m."); }
                cm.Hurt(pts, null, at);
            }
            else if (barrel != null && !barrel.Dead)
            {
                int pts = type == DoomAmmo.Shells ? ShotgunDamage(10f, 42f, dist, super) : 10; // MT_BARREL: radius 10, height 42
                if (pts == 0) return;
                barrel.SuppressRealUntil = Time.time + window;
                barrel.Hurt(pts);
            }
        }
    }
}
