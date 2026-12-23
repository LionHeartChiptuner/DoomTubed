using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using DoomLoader.Doom;
using Footlong.Content;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// Doom weapon and ammo pickups as real H3VR2 items (DLH3VR's AmmoSystem + WeaponCatalog, cut down).
    /// H3VR2 has no IM.OD / ObjectIDs: every item is an <see cref="ItemDef"/> asset in the content system, listed by
    /// <see cref="ContentLoadManager.GetAssetsOfType{T}"/>. Guns carry an <see cref="ItemFirearmDef"/> property (type tags,
    /// compatible magazine types, default rounds); magazines / clips / speedloaders an <see cref="ItemRoundContainerDef"/>.
    /// Items are spawned with <see cref="Footlong.Items.SpawnItemAsync(ItemDef, Vector3, Quaternion)"/>.
    /// Unlike DLH3VR there's no Doom ammo counter: a gun is a gun, ammo things drop magazines / rounds next to where they lie.
    /// </summary>
    public sealed class Weapons
    {
        private readonly ManualLogSource _log;
        private readonly System.Random _rng = new System.Random();
        private List<ItemDef> _guns, _containers;
        /// <summary>The gun each Doom slot got this game (so ammo pickups know what to drop).</summary>
        private readonly Dictionary<int, ItemDef> _slotGun = new Dictionary<int, ItemDef>();
        private readonly List<GameObject> _spawned = new List<GameObject>();
        /// <summary>Items this mod spawned -> their ItemDef (the ammo box asks which gun is in a hand).</summary>
        public static readonly Dictionary<GameObject, ItemDef> Defs = new Dictionary<GameObject, ItemDef>();

        /// <summary>Doom weapon slot (thing type; 0 = pistol) -> configured item ids (ItemDef name or reference id), first found wins.</summary>
        public readonly Dictionary<int, string[]> Overrides = new Dictionary<int, string[]>();
        public int MagazinesPerGun = 2;
        /// <summary>The ammo box is on: ammo things are pickup sprites for its counters (see <see cref="AmmoBox"/>), not
        /// magazines on the floor, and guns come without spare magazines.</summary>
        public bool UseAmmoBox;
        /// <summary>A Doom weapon picked up the first time (its slot), for the ammo it gives.</summary>
        public Action<int> GunTaken;
        public float HoverHeight = 0.9f;

        public Weapons(ManualLogSource log) { _log = log; }

        private static readonly Dictionary<int, TagFirearmType[]> SlotTypes = new Dictionary<int, TagFirearmType[]>
        {
            { 0,    new[] { TagFirearmType.Pistol, TagFirearmType.Handgun } },
            { 2001, new[] { TagFirearmType.PumpActionShotgun, TagFirearmType.Shotgun } },
            { 82,   new[] { TagFirearmType.DoubleBarrelShotgun, TagFirearmType.SideBySideShotgun, TagFirearmType.OverUnderShotgun, TagFirearmType.BreakActionShotgun, TagFirearmType.Shotgun } },
            { 2002, new[] { TagFirearmType.MachineGun, TagFirearmType.LightMachineGun, TagFirearmType.SubmachineGun, TagFirearmType.AssaultRifle } },
            { 2003, new[] { TagFirearmType.RocketLauncher, TagFirearmType.GrenadeLauncher, TagFirearmType.RecoillessRifle } },
            { 2004, new[] { TagFirearmType.EnergyWeapon, TagFirearmType.AssaultRifle, TagFirearmType.BattleRifle } },
            { 2006, new[] { TagFirearmType.EnergyWeapon, TagFirearmType.Ordnance, TagFirearmType.AntiMateriel, TagFirearmType.HeavyMachineGun, TagFirearmType.RocketLauncher } },
            { 2005, new[] { TagFirearmType.MachinePistol, TagFirearmType.SubmachineGun } }, // chainsaw: no melee mapping yet
        };

        private static readonly Dictionary<DoomAmmo, int[]> AmmoSlots = new Dictionary<DoomAmmo, int[]>
        {
            { DoomAmmo.Bullets, new[] { 2002, 0 } },
            { DoomAmmo.Shells,  new[] { 2001, 82 } },
            { DoomAmmo.Rockets, new[] { 2003 } },
            { DoomAmmo.Cells,   new[] { 2004, 2006 } },
        };

        private bool EnsureCatalog()
        {
            if (_guns != null && _guns.Count > 0) return true;
            try
            {
                var all = ContentLoadManager.GetAssetsOfType<ItemDef>().Where(i => i != null).ToList();
                _guns = all.Where(i => i.HasProperty<ItemFirearmDef>()).ToList();
                _containers = all.Where(i => i.HasProperty<ItemRoundContainerDef>()).ToList();
                _log.LogInfo("H3VR2 content: " + all.Count + " items, " + _guns.Count + " firearms, " + _containers.Count + " magazines/clips/loaders.");
                foreach (var kv in SlotTypes)
                    _log.LogInfo("  slot " + kv.Key + ": " + string.Join(", ", Candidates(kv.Key).Select(g => g.name).Take(12).ToArray()));
            }
            catch (Exception ex) { _log.LogError("Couldn't list H3VR2 items (content not loaded yet?): " + ex.Message); _guns = null; return false; }
            return _guns.Count > 0;
        }

        private List<ItemDef> Candidates(int slot)
        {
            TagFirearmType[] want;
            if (!SlotTypes.TryGetValue(slot, out want)) return new List<ItemDef>();
            foreach (var tag in want) // the most specific tag that any gun has wins
            {
                var c = _guns.Where(g => { var f = g.GetProperty<ItemFirearmDef>(); return f.Type != null && f.Type.Contains(tag); }).ToList();
                if (c.Count > 0) return c;
            }
            return new List<ItemDef>();
        }

        /// <summary>A gun by ItemDef name or reference id: exact first, then ignoring case, spaces and punctuation
        /// ("M1911 Modern" style names vs the asset's "Modern1911"), then the reference id's last part.</summary>
        private ItemDef Find(string id)
        {
            id = id.Trim();
            if (id.Length == 0) return null;
            var g = _guns.FirstOrDefault(x => string.Equals(x.name, id, StringComparison.OrdinalIgnoreCase) || string.Equals(x.RefId.RefId, id, StringComparison.OrdinalIgnoreCase));
            if (g != null) return g;
            string n = Norm(id);
            return _guns.FirstOrDefault(x => Norm(x.name) == n || Norm(Tail(x.RefId.RefId)) == n);
        }

        private static string Norm(string s)
        {
            if (s == null) return "";
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        private static string Tail(string refId)
        {
            if (string.IsNullOrEmpty(refId)) return "";
            int i = Math.Max(refId.LastIndexOf('/'), Math.Max(refId.LastIndexOf(':'), refId.LastIndexOf('.')));
            return i >= 0 ? refId.Substring(i + 1) : refId;
        }

        /// <summary>Random mode: every slot gets a random gun of its firearm type, ignoring <see cref="Overrides"/>.
        /// Off: a slot's configured gun when it's found, random only for slots with none (or none found).</summary>
        public bool Randomize;

        private ItemDef GunFor(int slot)
        {
            ItemDef g;
            if (_slotGun.TryGetValue(slot, out g) && g != null) return g;
            string[] ids;
            if (!Randomize && Overrides.TryGetValue(slot, out ids))
            {
                foreach (var id in ids) { g = Find(id); if (g != null) break; }
                if (g == null) _log.LogWarning("Doom slot " + slot + ": none of " + string.Join(", ", ids) + " is an H3VR2 gun here; using a random one of its type (the log's slot list names them).");
                else _log.LogInfo("Doom slot " + slot + ": " + g.name + " (configured).");
            }
            if (g == null)
            {
                var c = Candidates(slot);
                // Not another slot's gun if there's a choice: one gun can only draw from one ammo counter.
                var taken = new HashSet<ItemDef>(_slotGun.Where(kv => kv.Key != slot).Select(kv => kv.Value));
                if (!Randomize) foreach (var kv in Overrides) if (kv.Key != slot) taken.Add(kv.Value.Select(Find).FirstOrDefault(x => x != null));
                var free = c.Where(x => !taken.Contains(x)).ToList();
                if (free.Count > 0) c = free;
                if (c.Count > 0) g = c[_rng.Next(c.Count)];
            }
            if (g != null) _slotGun[slot] = g;
            return g;
        }

        /// <summary>Magazines / clips that fit <paramref name="gun"/>, else its loose rounds.</summary>
        private ItemDef AmmoFor(ItemDef gun)
        {
            var f = gun.GetProperty<ItemFirearmDef>();
            var types = f.CompatibleContainers ?? new RoundContainerTypeDef[0];
            var fits = _containers.Where(c => { var d = c.GetProperty<ItemRoundContainerDef>(); return d.Type != null && types.Contains(d.Type); }).ToList();
            if (fits.Count > 0) return fits[_rng.Next(fits.Count)];
            var rounds = f.DefaultRounds;
            return rounds != null && rounds.Length > 0 ? rounds[0] : null;
        }

        public void NewGame() { _slotGun.Clear(); }

        /// <summary>The magazine / clip / loader (else loose round) the ammo box hands out for <paramref name="gun"/>.</summary>
        public ItemDef MagazineFor(ItemDef gun) { return EnsureCatalog() ? AmmoFor(gun) : null; }

        /// <summary>The round to load into <paramref name="container"/> for <paramref name="gun"/>.</summary>
        public ItemDef RoundFor(ItemDef gun, ItemDef container)
        {
            if (container != null && container.HasProperty<ItemRoundDef>()) return container;
            var f = gun != null ? gun.GetProperty<ItemFirearmDef>() : null;
            if (f != null && f.DefaultRounds != null && f.DefaultRounds.Length > 0 && f.DefaultRounds[0] != null) return f.DefaultRounds[0];
            var c = container != null ? container.GetProperty<ItemRoundContainerDef>() : null;
            return c != null ? c.DefaultRound : null;
        }

        /// <summary>Which Doom counter a gun draws from: the slot it's the gun of this game, else its firearm type
        /// (rocket / grenade launchers: rockets; energy weapons: cells; shotguns: shells; everything else: bullets).</summary>
        public DoomAmmo AmmoTypeOf(ItemDef gun)
        {
            foreach (var kv in AmmoSlots)
                foreach (var slot in kv.Value)
                {
                    ItemDef g;
                    if (_slotGun.TryGetValue(slot, out g) && g == gun) return kv.Key;
                }
            var f = gun != null ? gun.GetProperty<ItemFirearmDef>() : null;
            var types = f != null && f.Type != null ? f.Type : new TagFirearmType[0];
            if (types.Contains(TagFirearmType.RocketLauncher) || types.Contains(TagFirearmType.GrenadeLauncher) || types.Contains(TagFirearmType.RecoillessRifle)) return DoomAmmo.Rockets;
            if (types.Contains(TagFirearmType.EnergyWeapon)) return DoomAmmo.Cells;
            if (types.Any(t => t.ToString().Contains("Shotgun"))) return DoomAmmo.Shells;
            return DoomAmmo.Bullets;
        }

        public void Clear()
        {
            foreach (var go in _spawned)
            {
                if (go == null) continue;
                if (!IsCarried(go)) UnityEngine.Object.Destroy(go);
            }
            _spawned.Clear();
        }

        /// <summary>In a hand, a pocket, a backpack or on the body. A gun with a magazine in it (or anything snapped on) is
        /// joined with it under a new root, and it is that root the game holds and stores, not the gun; what is stored is
        /// switched off, so inactive parts count too.</summary>
        private static bool IsCarried(GameObject go)
        {
            try
            {
                foreach (var it in go.GetComponentsInChildren<Footlong.Interactable>(true))
                {
                    var root = it.Root;
                    if (it.IsBeingHeld || it.IsBeingHeldCompound || (root != null && root.IsBeingHeld)) return true;
                    if (root != null && IsStored(root.GetComponent<Footlong.Storable>())) return true;
                }
                foreach (var st in go.GetComponentsInChildren<Footlong.Storable>(true)) if (IsStored(st)) return true;
                foreach (var st in go.GetComponentsInParent<Footlong.Storable>(true)) if (IsStored(st)) return true;
                return false;
            }
            catch (Exception) { return true; } // can't tell: better a gun left lying than one taken away
        }

        private static bool IsStored(Footlong.Storable st) { return st != null && (st.IsInStorage || st.IsHarnessed); }

        /// <summary>Spawns the map's weapon and ammo things (skill: Hurt Me Plenty). The starting pistol lies at the player start.</summary>
        public void SpawnAll(DoomMap map, LevelGeometryBuilder builder, Transform root, float s, Vector3 startWorld, float startAngleDeg, bool pistolStart)
        {
            Clear();
            if (!EnsureCatalog()) return;
            int guns = 0, ammo = 0;
            if (pistolStart)
            {
                var a = startAngleDeg * Mathf.Deg2Rad;
                var p = GunFor(0);
                if (p != null) { SpawnGun(p, startWorld + new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 0.7f, (int)startAngleDeg); guns++; }
            }
            foreach (var t in map.Things)
            {
                if (!ThingFlags.Present(t.Flags)) continue;
                bool isGun = SlotTypes.ContainsKey(t.Type) && t.Type != 0;
                AmmoPickupDef ad;
                bool isAmmo = AmmoPickupDef.ByType.TryGetValue(t.Type, out ad) && !ad.IsBackpack;
                if (isAmmo && UseAmmoBox) isAmmo = false;
                if (!isGun && !isAmmo) continue;
                int sec = builder.SectorAt(t.X, t.Y);
                if (sec < 0) continue;
                var floor = root.TransformPoint(new Vector3(t.X * s, map.Sectors[sec].Floor * s, t.Y * s));
                if (isGun)
                {
                    var g = GunFor(t.Type);
                    if (g == null) { _log.LogWarning("No H3VR2 gun for Doom weapon " + t.Type + "."); continue; }
                    SpawnGun(g, floor, t.Angle, t.Type); guns++;
                }
                else
                {
                    ItemDef gun = null;
                    foreach (var slot in AmmoSlots[ad.Ammo]) if (_slotGun.TryGetValue(slot, out gun) && gun != null) break;
                    if (gun == null) gun = GunFor(AmmoSlots[ad.Ammo][0]);
                    var am = gun != null ? AmmoFor(gun) : null;
                    if (am == null) continue;
                    int n = ad.Amount >= 20 || ad.DoomType == 2046 ? 2 : 1; // boxes give two
                    for (int i = 0; i < n; i++) Spawn(am, floor + Vector3.up * (0.3f + 0.12f * i), Quaternion.Euler(0f, _rng.Next(360), 0f));
                    ammo++;
                }
            }
            _log.LogInfo("Weapons: " + guns + " guns, " + ammo + " ammo pickups (" + string.Join(", ", _slotGun.Select(kv => kv.Key + "=" + kv.Value.name).ToArray()) + ").");
        }

        /// <summary>A monster's ammo drop (zombieman's clip...): a magazine / rounds for that Doom slot's gun.</summary>
        public void DropAmmo(int slot, Vector3 floor)
        {
            if (!EnsureCatalog()) return;
            var gun = GunFor(slot);
            var am = gun != null ? AmmoFor(gun) : null;
            if (am != null) Spawn(am, floor + Vector3.up * 0.3f, Quaternion.Euler(0f, _rng.Next(360), 0f));
        }

        /// <summary>A monster's gun drop: that Doom slot's gun, lying on the floor (no hover, no extra magazines).</summary>
        public void DropGun(int slot, Vector3 floor)
        {
            if (!EnsureCatalog()) return;
            var gun = GunFor(slot);
            if (gun != null) Spawn(gun, floor + Vector3.up * 0.4f, Quaternion.Euler(0f, _rng.Next(360), 90f));
        }

        private void SpawnGun(ItemDef gun, Vector3 floor, int angle, int slot = 0)
        {
            var rot = Quaternion.LookRotation(new Vector3(Mathf.Cos(angle * Mathf.Deg2Rad), 0f, Mathf.Sin(angle * Mathf.Deg2Rad)));
            Spawn(gun, floor + Vector3.up * HoverHeight, rot, true, slot);
            var am = UseAmmoBox ? null : AmmoFor(gun);
            if (am != null)
                for (int i = 0; i < MagazinesPerGun; i++)
                    Spawn(am, floor + Vector3.up * 0.3f + rot * new Vector3(0.25f * (i + 1), 0f, 0f), rot);
        }

        /// <summary>Spawns an item; a gun hangs in the air (kinematic) until picked up, as DLH3VR's guns do.</summary>
        private int _fillWarned;

        private async void Spawn(ItemDef item, Vector3 pos, Quaternion rot, bool hover = false, int slot = -1)
        {
            try
            {
                var go = await Footlong.Items.SpawnItemAsync(item, pos, rot);
                if (go == null) { _log.LogWarning("Spawning " + item.name + " gave nothing."); return; }
                _spawned.Add(go);
                // H3VR2 spawns magazines and guns empty; load them with their default round, as the game's own spawners do.
                // A gun's own magazine (a shotgun's tube) sits on a child, which that helper doesn't look at.
                Defs[go] = item;
                if (item.HasProperty<ItemRoundContainerDef>() || item.HasProperty<ItemFirearmDef>())
                {
                    try
                    {
                        bool ok = Footlong.RoundContainerUtil.TryLoadRoundContainerWithDefaultRound(go, item);
                        if (item.HasProperty<ItemFirearmDef>())
                            foreach (var m in go.GetComponentsInChildren<Footlong.Magazine>(true))
                                if (m.IsInternal || m.IsInserted) ok |= m.LoadWithDefaultRound(item);
                        if (!ok && item.HasProperty<ItemRoundContainerDef>() && _fillWarned++ < 5) _log.LogInfo("Couldn't fill " + item.name + " with its default round.");
                    }
                    catch (Exception ex) { if (_fillWarned++ < 5) _log.LogWarning("Filling " + item.name + " failed: " + ex.Message); }
                }
                // H3VR2's room-based occlusion (PROcclusion) files spawned items under the room they're in; a Doom level is
                // in none of the scene's rooms, so let the item render on its own instead of being culled with no room.
                var occ = go.GetComponent<Footlong.PROcclusion.PROccludable>();
                if (occ != null) UnityEngine.Object.Destroy(occ);
                if (hover)
                {
                    var rb = go.GetComponent<Rigidbody>();
                    if (rb != null)
                    {
                        rb.isKinematic = true;
                        var h = go.AddComponent<HoverUntilHeld>();
                        h.Body = rb;
                        var cb = GunTaken;
                        if (slot >= 0 && cb != null) h.Taken = () => cb(slot);
                    }
                }
            }
            catch (Exception ex) { _log.LogError("Couldn't spawn " + item.name + ": " + ex.Message); }
        }
    }

    /// <summary>Keeps a pickup gun floating (kinematic) until a hand takes it.</summary>
    public sealed class HoverUntilHeld : MonoBehaviour
    {
        public Rigidbody Body;
        public Action Taken;
        private Footlong.Interactable _it;

        private void Start() { _it = GetComponentInChildren<Footlong.Interactable>(); }

        private void Update()
        {
            if (Body == null) { Destroy(this); return; }
            transform.Rotate(0f, 45f * Time.deltaTime, 0f, Space.World);
            if (_it != null && _it.IsBeingHeld)
            {
                Body.isKinematic = false;
                try { if (Taken != null) Taken(); } catch (Exception) { }
                Destroy(this);
            }
        }
    }
}
