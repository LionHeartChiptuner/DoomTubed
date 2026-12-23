using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using BepInEx;
using BepInEx.Configuration;
using DoomLoader.Doom;
using DoomLoader.Game;
using DoomLoader.Unity;
using TubeKit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace DoomLoader
{
    /// <summary>
    /// DLH3VR for H3VR2 under RETUBED, on TubeKit. Doom is a sandbox level of its own (Level.cs); Load Map also builds a map
    /// away from whatever scene is up. Weapons / ammo become H3VR2 guns and magazines, monsters are Doom-sprite monsters.
    /// Not ported: powerups, the tablet.
    /// Controls: desktop F5 load/reload the map, F6 / F7 next / previous map, F10 back to the start, F9 remove the level
    /// (all but F5 only while a map is up). In the headset, off unless set: both thumbsticks held clicked for a second = next map.
    /// </summary>
    [BepInPlugin(Guid, "DoomTubed", Version)]
    [BepInDependency(TubeKitInfo.Guid, "1.0.0")]
    public partial class Plugin : BaseUnityPlugin
    {
        public const string Guid = "lionheartchip.doomtubed";
        public const string Version = "1.0.1";

        private ConfigEntry<string> _wadPath, _pwadPath, _mapName, _soundFontPath;
        private ConfigEntry<float> _scale, _originHeight, _originSide, _musicVolume, _autoLoadDelay;
        private ConfigEntry<int> _brightness;
        private ConfigEntry<string> _maskedShader;
        private ConfigEntry<bool> _requireKeys, _musicOn, _autoLoad;

        private TubeMod _mod;
        private WadFile _wad;
        private DoomPalette _palette;
        private DoomTextures _textures;
        private GameObject _level;
        private LevelGeometry _geo;
        private MusicPlayer _music;
        private LineTriggers _lines;
        private Weapons _weapons;
        private readonly AmmoSystem _spritesKit = new AmmoSystem();
        private MonsterManager _monsters;
        private SpriteIndex _sprites;
        private DoomMap _map;
        private Dictionary<int, DoorController> _doors = new Dictionary<int, DoorController>();
        private ConfigEntry<bool> _monstersOn;
        private ConfigEntry<int> _skill;
        private ConfigEntry<float> _classicDamage, _classicCurve, _classicMelee, _weaponDropChance;
        private ConfigEntry<bool> _weaponsOn, _pistolStart, _randomGuns, _ammoBoxOn;
        private AmmoBox _box;
        private LongGunSlots _longSlots;
        private ConfigEntry<int> _longSlotCount;
        private DoomLighting _lighting;
        private string _boxWadKey;
        private ConfigEntry<bool> _lightingOn;
        private ConfigEntry<float> _itemLight;
        private string _gunSetup;
        private readonly Dictionary<int, ConfigEntry<string>> _gunIds = new Dictionary<int, ConfigEntry<string>>();
        private bool _soundFontFailed;
        private float _autoLoadAt = -1f;
        private float _bothSticksSince = -1f;
        private ConfigEntry<bool> _stickShortcut;

        public static string DataFolder { get { return Path.Combine(Paths.ConfigPath, "DoomTubed"); } }

        private void Awake()
        {
            _mod = TubeMod.Register(this, new ModOptions { FolderName = "DoomTubed" });
            Hud.Log = Logger;
            _wadPath = Config.Bind("General", "WadPath", "", "Path to your DOOM.WAD / DOOM2.WAD / Freedoom IWAD (not distributed with this mod). Empty = an IWAD in BepInEx/config/DoomTubed (DOOM2.WAD, then DOOM.WAD, then Freedoom, else the first IWAD there), else a Steam copy of Doom / DOOM II.");
            _pwadPath = Config.Bind("General", "Pwad", "", "Optional custom map WAD (PWAD) layered on top of WadPath. Empty = none.");
            _mapName = Config.Bind("General", "Map", "MAP01", "Map to load (ExMy or MAPxx).");
            _scale = Config.Bind("General", "MetersPerUnit", 1f / 28f, "World scale (meters per Doom unit). 1/28 puts Doom's eye height (41 units) at 1.46 m and the 56-unit player at 2 m; 1/32 (DLH3VR's) makes the level feel small to a standing player, 1/25 matches a 1.64 m eye.");
            _originHeight = Config.Bind("General", "OriginHeight", 500f, "Height (m) at which Load Map builds the Doom map in another scene, to keep it clear of that scene. The Doom level itself doesn't use it.");
            _originSide = Config.Bind("General", "OriginOffset", 1000f, "How far (m) east and north of another scene Load Map builds the Doom map. The Doom level itself doesn't use it.");
            if (_originSide.Value == 3000f) _originSide.Value = 1000f; // the old default
            _autoLoad = Config.Bind("General", "AutoLoad", false, "Build Map by itself once the player is in a scene (after AutoLoadDelay seconds).");
            _autoLoadDelay = Config.Bind("General", "AutoLoadDelay", 5f, "Seconds after a scene loads before AutoLoad builds the map.");
            _maskedShader = Config.Bind("Visuals", "MaskedShader", "ui", "How sprites and see-through wall textures are drawn: ui (UI/Default, alpha-clipped; default), blend (URP Unlit as a transparent surface), clip (URP Unlit alpha clip: black backgrounds in RETUBED's build). Takes effect after a restart.");
            LevelBuilder.MaskedShader = _maskedShader.Value;
            _brightness = Config.Bind("Visuals", "BrightnessBoost", 8, "Colormap steps to brighten sector lighting by (0 = Doom's far-distance darkness, 16+ = nearly fullbright).");
            _requireKeys = Config.Bind("Gameplay", "RequireKeys", true, "Colored-key doors and switches need the matching keycard or skull key, as in Doom (keys are picked up like the other items and shown on the ammo box's status bar). Off: they open for anyone.");
            _musicOn = Config.Bind("Music", "Enabled", true, "Play the map's music (MUS/MIDI from the WAD) through a SoundFont.");
            _stickShortcut = Config.Bind("General", "ThumbstickShortcut", false, "Hold both thumbsticks clicked in for a second, with a Doom map up, to go to the next map.");
            _soundFontPath = Config.Bind("Music", "SoundFont", "", "General MIDI .sf2 for the music (not distributed with this mod). Empty = the first .sf2 in BepInEx/config/DoomTubed.");
            _musicVolume = Config.Bind("Music", "Volume", 0.5f, new ConfigDescription("Music volume.", new AcceptableValueRange<float>(0f, 1f)));

            _weaponsOn = Config.Bind("Weapons", "Enabled", true, "Doom's weapon and ammo things become H3VR2 guns, magazines and rounds.");
            _pistolStart = Config.Bind("Weapons", "PistolAtStart", true, "Put a handgun (Doom's pistol) at the player start of every map.");
            _randomGuns = Config.Bind("Weapons", "Randomize", false, "On: every Doom weapon slot gets a random H3VR2 gun of its type (once per game), ignoring the guns set below. Off: the guns set below; a slot left empty (or whose gun isn't found) still gets a random one of its type.");
            var gunDefaults = new Dictionary<int, string> { { 0, "G17Gen3, Glock 17" }, { 2001, "Model37_Extended" }, { 2002, "M4A1" }, { 2004, "SCARH" }, { 82, "CoachGun12g" } };
            foreach (var kv in new[] { new KeyValuePair<int, string>(0, "Pistol"), new KeyValuePair<int, string>(2001, "Shotgun"), new KeyValuePair<int, string>(82, "SuperShotgun"),
                                       new KeyValuePair<int, string>(2002, "Chaingun"), new KeyValuePair<int, string>(2003, "RocketLauncher"), new KeyValuePair<int, string>(2004, "PlasmaRifle"),
                                       new KeyValuePair<int, string>(2006, "BFG"), new KeyValuePair<int, string>(2005, "Chainsaw") })
                _gunIds[kv.Key] = Config.Bind("Weapons", kv.Value, gunDefaults.ContainsKey(kv.Key) ? gunDefaults[kv.Key] : "", "H3VR2 item(s) for Doom's " + kv.Value + ": ItemDef names or reference ids, comma-separated, first found wins (case, spaces and punctuation don't matter). Empty = a random gun of the matching firearm type (the log lists them at the first map load). Ignored while Randomize is on.");
            _weapons = new Weapons(Logger);
            _ammoBoxOn = Config.Bind("Weapons", "AmmoBox", true, "Doom's ammo counters in a box in front of you (DLH3VR's pouch): walk over ammo, health and armor sprites to pick them up; squeeze grip with a hand in the box for a magazine for the gun in your other hand, filled from the counter; let go of a magazine in the box to put its rounds back. Off: ammo things are H3VR2 magazines on the floor.");
            _longSlotCount = Config.Bind("Weapons", "ExtraLongGunSlots", LongGunSlots.Max, new ConfigDescription("Extra places on your body for long guns while a Doom map is loaded, besides H3VR2's own behind the right shoulder: 1 left hip, 2 right hip, 3 and 4 the small of the back. An outline shows a free one when you bring a long gun near.", new AcceptableValueRange<int>(0, LongGunSlots.Max)));
            _lightingOn = Config.Bind("Visuals", "Lighting", true, "Light your hands, guns and other lit H3VR2 things by the Doom sector you stand in (a directional light and flat ambient light while a level is up; the scene's own lighting is put back after). Off: they keep the host scene's light probes, which are kilometers away (nearly black).");
            _itemLight = Config.Bind("Visuals", "ItemLight", 1f, new ConfigDescription("Strength of that light (1 = a fully lit sector lights a gun like a bright room).", new AcceptableValueRange<float>(0f, 3f)));
            var shotCheck = gameObject.AddComponent<ShotCheck>();
            shotCheck.Log = Logger;
            shotCheck.Weapons = _weapons;
            shotCheck.Enabled = Config.Bind("Monsters", "BackupHitscan", true, "Each of your shots also casts a ray from the gun's muzzle; if it meets a monster or barrel and H3VR2's own bullet didn't register a hit, the hit is applied anyway (Doom's hitscan). The first 15 shots are logged with what the ray met.").Value;
            _lighting = gameObject.AddComponent<DoomLighting>();
            _lighting.Log = Logger;
            _box = gameObject.AddComponent<AmmoBox>();
            _box.Log = Logger;
            _longSlots = gameObject.AddComponent<LongGunSlots>();
            _longSlots.Log = Logger;
            if (_mod.TryPatch("Extra long gun slots", LongGunSlots.Install).IsAvailable) _longSlots.Wanted = () => _level != null || InDoomLevel ? _longSlotCount.Value : 0;
            _box.Weapons = _weapons;
            _box.Sprites = _spritesKit;
            _weapons.GunTaken = slot => _box.GunTaken(slot);

            _monstersOn = Config.Bind("Monsters", "Enabled", true, "Doom's monsters, drawn with the WAD's own sprites and run by Doom's rules (no Sosigs in the H3VR2 port).");
            _skill = Config.Bind("Monsters", "Skill", 3, new ConfigDescription("Doom skill: 1 I'm Too Young To Die ... 5 Nightmare! Decides which monsters / items a map has, and 1 halves damage to you.", new AcceptableValueRange<int>(1, 5)));
            _classicDamage = Config.Bind("Monsters", "NineMilDamage", 10f, "Doom damage points a 9mm hit (~500 J) does to a monster; other rounds scale with their energy along Curve.");
            _classicCurve = Config.Bind("Monsters", "Curve", 0.5f, "1 = damage linear in the round's energy, 0.5 = square root (big rounds don't one-shot barons).");
            _classicMelee = Config.Bind("Monsters", "MeleeMultiplier", 1f, "Doom points per unit of H3VR2 melee hit strength (a solid swing is about 10-20).");
            _weaponDropChance = Config.Bind("Monsters", "WeaponDropChance", 0.25f, new ConfigDescription("Chance that a zombieman / shotgun guy / chaingunner also drops its gun (it always drops a magazine).", new AcceptableValueRange<float>(0f, 1f)));
            _monsters = gameObject.AddComponent<MonsterManager>();
            _monsters.Log = Logger;
            _monsters.Ammo = _spritesKit;
            _monsters.Weapons = _weapons;
            _monsters.Box = _box;
            _monsters.CeilingOf = sec => { DoorController dc; return _doors.TryGetValue(sec, out dc) && dc != null ? dc.CurrentCeiling : (_map != null ? _map.Sectors[sec].Ceiling : 0f); };
            FloorMover.Settled += _monsters.OnMoverSettled;   // lifts: the monsters' NavMesh follows them
            FloorMover.Started += _monsters.OnMoverStarted;   // ...and monsters standing on one ride it
            DoorController.Changed += _monsters.OnDoorChanged; // walled-in monsters get out once their wall opens
            _mod.TryPatch("Gunfire wakes monsters", MonsterManager.GunfirePatch.Install);
            _moveSpeed = Config.Bind("Movement", "SpeedMultiplier", 1.75f, new ConfigDescription(
                "Smooth-locomotion walk and sprint speed while a Doom level is loaded, times the game's own (3 m/s walk, 5 m/s sprint). 1 = the game's speed. Doom's own running speed would be far faster than is comfortable in VR.",
                new AcceptableValueRange<float>(0.5f, 4f)));
            _wristButtons = Config.Bind("Movement", "WristMenuButtons", true, "Doom buttons (restart map, next map, speed, exit) on the wrist menu's MODS tab.");

            try { Directory.CreateDirectory(DataFolder); } catch (Exception ex) { Logger.LogWarning("Couldn't create " + DataFolder + ": " + ex.Message); }
            _intermission = gameObject.AddComponent<IntermissionScreen>();
            _intermissionOn = Config.Bind("Gameplay", "Intermission", true, "Show Doom's end-of-level screen when you exit: the level name and FINISHED, KILLS / ITEMS / SECRET percentages and TIME against PAR counting up, then ENTERING the next level, with the intermission music. Pull a trigger to skip the count / move on. Off = straight to the next level.");
            _lines = gameObject.AddComponent<LineTriggers>();
            _lines.Log = Logger;
            _lines.OnExit = ExitLevel;
            _lines.OnTeleport = TeleportTo;
            _lines.Monsters = () => _monsters != null ? _monsters.Handles() : new List<MonsterManager.MonsterHandle>();
            SceneManager.sceneLoaded += OnSceneLoaded;
            AddSettingsPage();
            AddWristButtons();
            AddDoomLevel();
            AddFacilityOption();
#if !RELEASE
            AddSelfTests();
#endif
            Logger.LogInfo("DoomTubed " + Version + " loaded. F5 = load " + _mapName.Value + ", F6/F7 = next/previous map, F10 = back to start, F9 = remove level.");
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (mode != LoadSceneMode.Single) return;
            Rig.Forget();
            _level = null; _geo = null; _levelParent = null; // the scene switch destroyed it
            _exiting = false;
            if (_intermission != null) _intermission.Close(false);
            if (_music != null) _music.Stop();
            BulletArea.Forget();
            _lines.Clear();
            _weapons.Clear();
            _monsters.Clear();
            _spritesKit.Clear();
            _box.ClearPickups();
            _box.Show(false);
            _lighting.SceneChanged();
            if (_autoLoad.Value) _autoLoadAt = Time.realtimeSinceStartup + _autoLoadDelay.Value;
            Logger.LogInfo("Scene " + scene.name + " loaded.");
            _mod.WristMenu.Refresh();
        }

        private void Update()
        {
            if (InDoomLevel && !_doomLevel.IsBuilt) return; // half a map: nothing here applies yet
            if (_level == null && _geo != null) _geo = null; // destroyed with its scene
            UpdateSpeed();
            TrackSecrets();

            if (_autoLoadAt > 0f && Time.realtimeSinceStartup >= _autoLoadAt && Rig.Ready)
            {
                _autoLoadAt = -1f;
                if (!InDoomLevel) LoadMap(_mapName.Value);
            }

            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.f5Key.wasPressedThisFrame) LoadMap(_mapName.Value);
                if (_level != null)
                {
                    if (kb.f6Key.wasPressedThisFrame) LoadMap(StepMap(+1));
                    else if (kb.f7Key.wasPressedThisFrame) LoadMap(StepMap(-1));
                    else if (kb.f10Key.wasPressedThisFrame) TeleportToStart(); // not F8: Sprint Bob uses it
                    else if (kb.f9Key.wasPressedThisFrame) RemoveLevel();
                }
            }
            CheckStickChord();

            // Fell out of the map (a missing floor, a gap in the geometry): back to the start. Also catches the game putting
            // the player back at the base scene's own start just after the Doom level was built.
            var head = Rig.Head;
            if (_level != null && _geo != null && head != null)
            {
                float y = head.position.y - _level.transform.position.y;
                if (y < _geo.MinY - 20f) { Logger.LogInfo("Player fell out of the map; returning to start."); TeleportToStart(); }
            }
        }

        /// <summary>Both thumbsticks clicked in and held for a second: the next map. Off by default, and only while a map is up.</summary>
        private void CheckStickChord()
        {
            if (!_stickShortcut.Value || _level == null) { _bothSticksSince = -1f; return; }
            bool both = false;
            try
            {
                var input = Footlong.Singleton<Footlong.Input>.I;
                if (input != null)
                    both = input.GetButtonRaw(Footlong.Input.XRKeyCode.StickButton, Footlong.Input.XRHand.Left) &&
                           input.GetButtonRaw(Footlong.Input.XRKeyCode.StickButton, Footlong.Input.XRHand.Right);
            }
            catch (Exception) { both = false; }
            if (!both) { _bothSticksSince = -1f; return; }
            if (_bothSticksSince < 0f) { _bothSticksSince = Time.realtimeSinceStartup; return; }
            if (Time.realtimeSinceStartup - _bothSticksSince < 1f) return;
            _bothSticksSince = float.MaxValue; // once per hold
            LoadMap(StepMap(+1));
        }

        // ------------------------------------------------------------------ WADs

        private static readonly string[] IwadOrder = { "DOOM2.WAD", "DOOM.WAD", "TNT.WAD", "PLUTONIA.WAD", "freedoom2.wad", "freedoom1.wad", "DOOM1.WAD" };
        private string _foundWad;

        private string WadPath
        {
            get
            {
                var set = _wadPath.Value.Trim();
                if (set.Length > 0) return set;
                if (_foundWad == null || !File.Exists(_foundWad)) _foundWad = FindWad();
                return _foundWad ?? Path.Combine(DataFolder, "DOOM2.WAD");
            }
        }

        private string FindWad()
        {
            if (Directory.Exists(DataFolder))
            {
                foreach (var name in IwadOrder)
                {
                    var p = Path.Combine(DataFolder, name);
                    if (File.Exists(p)) return p;
                }
                foreach (var f in Directory.GetFiles(DataFolder, "*.wad"))
                    if (WadFile.Kind(f) == "IWAD") return f;
            }
            try
            {
                string how;
                var steam = SteamLocator.FindWads(out how);
                foreach (var name in IwadOrder)
                    foreach (var f in steam)
                        if (string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase) && WadFile.Kind(f) == "IWAD") return f;
            }
            catch (Exception ex) { Logger.LogWarning("Steam check failed: " + ex.Message); }
            return null;
        }

        private string WadKey() { var p = _pwadPath.Value.Trim(); return WadPath + (p.Length > 0 ? "|" + p : ""); }

        private bool EnsureWad()
        {
            if (_wad != null && _wad.Key == WadKey()) return true;
            if (!File.Exists(WadPath)) { Logger.LogError("No WAD found: put DOOM2.WAD, DOOM.WAD or a Freedoom WAD in " + DataFolder + " or set WadPath. Looked for: " + WadPath); return false; }
            try
            {
                var wad = new WadFile(WadPath);
                string pwad = _pwadPath.Value.Trim();
                if (pwad.Length > 0)
                {
                    if (File.Exists(pwad)) wad.AddPwad(pwad);
                    else Logger.LogWarning("PWAD not found, playing the base WAD alone: " + pwad);
                }
                var palette = new DoomPalette(wad);
                var textures = new DoomTextures(wad);
                var sprites = new SpriteIndex(wad);
                _wad = wad; _palette = palette; _textures = textures; _sprites = sprites; // all or nothing
                DoomSfx.Load(_wad);
            }
            catch (Exception ex) { Logger.LogError("Couldn't read " + WadKey() + ": " + ex.Message); return false; }
            Logger.LogInfo("Loaded " + string.Join(" + ", _wad.Files.ConvertAll(f => Path.GetFileName(f)).ToArray()) + ": " + _wad.Lumps.Count + " lumps, maps: " + string.Join(" ", _wad.MapNames().ToArray()));
            return true;
        }

        private string StepMap(int dir)
        {
            if (!EnsureWad()) return _mapName.Value;
            var maps = _wad.MapNames();
            if (maps.Count == 0) return _mapName.Value;
            int i = maps.IndexOf(_mapName.Value.ToUpperInvariant());
            i = ((i < 0 ? 0 : i + dir) % maps.Count + maps.Count) % maps.Count;
            return maps[i];
        }

        // ------------------------------------------------------------------ level

        /// <summary>Builds the map in the scene the player is in, at once (in the Doom level: in the old map's place).</summary>
        private void LoadMap(string mapName)
        {
            if (!Rig.Ready) { Logger.LogWarning("No player in this scene yet; can't build " + mapName + "."); return; }
            if (InDoomLevel && !_doomLevel.IsBuilt) return; // it is being built
            try
            {
                if (!EnsureWad()) return;
                var steps = BuildMap(mapName, null);
                while (steps.MoveNext()) { }
            }
            catch (Exception ex)
            {
                Logger.LogError("Failed to load " + mapName + ": " + ex);
            }
        }

        /// <summary>The map, in steps. <paramref name="setSpawn"/>: how the player is put at the start (null: moved there now).</summary>
        private IEnumerator BuildMap(string mapName, Action<Vector3, Quaternion> setSpawn)
        {
            var sw = Stopwatch.StartNew();
            ThingFlags.Skill = _skill.Value;
            var map = DoomMap.Load(_wad, mapName); // before the old map goes: a missing map leaves it standing
            _monsters.Clear();
            if (_level != null) Destroy(_level);
            _weapons.Clear(); // loose guns and magazines of the last map (held / stored ones stay)

            _map = map;
            float s = _scale.Value;
            var builder = new LevelGeometryBuilder(map, _textures, s);
            _builderRef = builder;
            if (_intermission != null) _intermission.Close(false);
            _exiting = false;
            StartLevelStats(map.Name, false);
            _geo = builder.Build();
            long tGeo = sw.ElapsedMilliseconds;
            yield return null;

            LevelBuilder.PickBlockLayer(Logger);
            var unity = new LevelBuilder(Logger, _textures, _palette, _brightness.Value);
            _level = unity.Build(_geo, map.Name, _levelParent != null ? LevelOrigin : new Vector3(_originSide.Value, _originHeight.Value, _originSide.Value), s);
            if (_levelParent != null) _level.transform.SetParent(_levelParent, true);
            yield return null;

            var doorsBySector = new Dictionary<int, DoorController>();
            foreach (var door in _geo.Doors)
            {
                var t = _level.transform.Find("Sector_" + door.Sector);
                if (t == null) continue;
                var dc = t.gameObject.AddComponent<DoorController>();
                dc.Door = door; dc.MetersPerUnit = s; dc.RequireKeys = _requireKeys.Value && _ammoBoxOn.Value; dc.Log = Logger;
                dc.Init(map, _level.transform);
                doorsBySector[door.Sector] = dc;
            }
            int doors = doorsBySector.Count;
            _doors = doorsBySector;

            // Lifts and lowering floors, driven by walk-over / switch lines; exits and teleporters.
            var floorMovers = new Dictionary<int, FloorMover>();
            foreach (var mvInfo in _geo.FloorMovers)
            {
                var t = _level.transform.Find("Floor_" + mvInfo.Sector);
                if (t == null) continue;
                var fm = t.gameObject.AddComponent<FloorMover>();
                fm.Info = mvInfo; fm.MetersPerUnit = s;
                floorMovers[mvInfo.Sector] = fm;
            }
            _lines.RequireKeys = _requireKeys.Value && _ammoBoxOn.Value; // keys are picked up by the ammo box
            _lines.MaterialFor = unity.WallMaterial;
            MonsterManager.Movers = floorMovers;
            _lines.Init(map, _geo, _level.transform, s, floorMovers, doorsBySector);
            DoomSfx.MetersPerUnit = s;

            _mapName.Value = map.Name;
            Logger.LogInfo(string.Format("Built {0} in {1} ms (geometry {2} ms): {3} sectors, {4} lines, {5} subsector polys ({6} skipped), {7} doors, {9} lifts/floors, {10} line specials, layer {8}",
                map.Name, sw.ElapsedMilliseconds, tGeo, map.Sectors.Count, map.Linedefs.Count, _geo.SubsectorPolys, _geo.SkippedSubsectors, doors, LayerMask.LayerToName(unity.Layer), floorMovers.Count, _geo.Triggers.Count));

            BulletArea.Hold(_level.transform, Logger);
            yield return null;

            EnsureAudioListener();
            PlayMapMusic(map.Name);
            TeleportToStart(setSpawn);
            yield return null;

            if (_weaponsOn.Value)
            {
                _weapons.Overrides.Clear();
                foreach (var kv in _gunIds)
                {
                    var ids = kv.Value.Value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    if (ids.Length > 0) _weapons.Overrides[kv.Key] = ids;
                }
                _weapons.Randomize = _randomGuns.Value;
                _weapons.UseAmmoBox = _ammoBoxOn.Value;
                // Changed guns or mode: pick again (otherwise each slot keeps its gun for the whole game).
                string setup = _randomGuns.Value + "|" + string.Join(";", _gunIds.Select(kv => kv.Key + "=" + kv.Value.Value).ToArray());
                if (setup != _gunSetup) { _gunSetup = setup; _weapons.NewGame(); }
                var ps = _geo.PlayerStart;
                var startWorld = _level.transform.TransformPoint(new Vector3(ps.X, ps.Y, ps.Z));
                _weapons.SpawnAll(map, builder, _level.transform, s, startWorld, _geo.PlayerStartAngleDeg, _pistolStart.Value);
            }

            yield return null;

            // Doom sprites: barrels, decorations, monsters.
            _spritesKit.Begin(map, builder, _textures, _palette, _brightness.Value, _level.transform, s, LevelBuilder.CutoutShader);
            _lighting.Strength = _itemLight.Value;
            _lighting.Boost = _brightness.Value;
            if (_lightingOn.Value) _lighting.Begin(map, builder, _level.transform, s); else _lighting.End();
            if (_boxWadKey != WadKey()) { _box.SetWad(_textures, _palette, _wad.MapNames().Any(n => n.StartsWith("MAP"))); _boxWadKey = WadKey(); }
            if (_ammoBoxOn.Value) { _box.Show(true); _box.SpawnPickups(map, builder, _level.transform, s); }
            else { _box.ClearPickups(); _box.Show(false); }
            Barrel.SpawnAll(map, builder, _spritesKit, _level.transform, s, unity.Layer, Logger);
            Decorations.SpawnAll(map, builder, _spritesKit, _sprites, _level.transform, s, unity.Layer, Logger);
            yield return null;
            if (_monstersOn.Value)
            {
                var t = ClassicMonster.Tuning;
                t.NineMil = Mathf.Max(0.1f, _classicDamage.Value);
                t.Curve = _classicCurve.Value;
                t.Melee = _classicMelee.Value;
                ClassicMonster.HitsToLog = 20;
                _monsters.Sprites = _sprites;
                _monsters.WeaponDropChance = _weaponDropChance.Value;
                _monsters.Begin(map, builder, _level.transform, s);
            }
            _mod.WristMenu.Refresh();
            _page.Refresh();
        }

        /// <summary>Doom's pistol start: counters back to 50 bullets, no armor, guns picked again, map items back.</summary>
        private void NewGame()
        {
            _box.NewGame();
            _weapons.NewGame();
            _statsMap = null; _episodeVisited.Clear();
            _monsters.ResetKills();
            Barrel.ResetMap();
            if (_lines != null) _lines.ResetUsed();
        }

        /// <summary>Takes the map away. In the Doom level you are left in the black box, with the VendO.</summary>
        private void RemoveLevel()
        {
            if (_level == null) return;
            Unload();
            if (InDoomLevel && _blackBox != null) Rig.Teleport(_blackBox.Stand, _blackBox.Facing);
        }

        private void Unload()
        {
            BulletArea.Release();
            if (_intermission != null) _intermission.Close(false);
            _exiting = false;
            _lighting.End();
            _box.ClearPickups();
            _box.Show(false);
            _monsters.Clear();
            if (_level != null) Destroy(_level);
            _level = null; _geo = null;
            _lines.Clear();
            _weapons.Clear();
            if (_music != null) _music.Stop();
            Logger.LogInfo("Level removed.");
            _mod.WristMenu.Refresh();
            _page.Refresh();
        }

        private void TeleportToStart() { TeleportToStart(null); }

        private void TeleportToStart(Action<Vector3, Quaternion> setSpawn)
        {
            if (_level == null || _geo == null) return;
            var p = _geo.PlayerStart;
            var world = _level.transform.TransformPoint(new Vector3(p.X, p.Y + 0.05f, p.Z));
            float a = _geo.PlayerStartAngleDeg * Mathf.Deg2Rad;
            var forward = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)); // Doom angle -> Unity XZ
            // TubeKit looks for the ground from 3 m above the point down: from just above the floor, or it finds the ceiling.
            if (setSpawn != null) setSpawn(world - Vector3.up * 2.9f, Quaternion.LookRotation(forward));
            else Rig.Teleport(world, forward);
            Rig.HealFull();
            _lines.ResetPath();
        }

        private void TeleportTo(LineTrigger t)
        {
            if (_level == null || _geo == null) return;
            float s = _geo.MetersPerUnit;
            var world = _level.transform.TransformPoint(new Vector3(t.DestX * s, t.DestFloor * s + 0.05f, t.DestY * s));
            float a = t.DestAngle * Mathf.Deg2Rad;
            var from = Rig.Head != null ? Rig.Head.position - Vector3.up * 1.6f : world;
            Rig.Teleport(world, new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)));
            _lines.ResetPath();
            DoomSfx.Play("DSTELEPT", from);
            DoomSfx.Play("DSTELEPT", world);
        }

        /// <summary>An exit line / switch: Doom's intermission (stats, then "entering" the next level), then the next map.</summary>
        private void ExitLevel(bool secret)
        {
            if (_wad == null || _exiting) return;
            string from = _mapName.Value;
            string next = Specials.NextMap(from, secret, _wad.MapNames());
            Logger.LogInfo((secret ? "Secret exit" : "Exit") + " from " + from + " -> " + (next ?? "end of the game"));
            var stats = CurrentStats(next, secret);
            Logger.LogInfo(string.Format("Level stats: kills {0}/{1} ({2}%), items {3}/{4} ({5}%), secrets {6}/{7} ({8}%), time {9}, par {10}.",
                stats.Kills, stats.TotalKills, stats.KillPct, stats.Items, stats.TotalItems, stats.ItemPct, stats.Secrets, stats.TotalSecrets, stats.SecretPct,
                Intermission.TimeText(stats.Seconds), stats.ParSeconds >= 0 ? Intermission.TimeText(stats.ParSeconds) : "none"));

            Action go = () =>
            {
                _exiting = false;
                if (next != null) LoadMap(next);
                else
                {
                    Hud.Message("You've finished the game.");
                    if (_level != null) { _box.Show(_ammoBoxOn.Value); PlayMapMusic(from); }
                }
            };
            if (!_intermissionOn.Value || _level == null) { go(); return; }

            // The level is over: no monsters, the box away, the intermission's own music.
            _exiting = true;
            _monsters.Clear();
            _box.Show(false);
            int n;
            PlayLump(Intermission.ParseMapNumber(from, out n) || _wad.Find("D_INTER") == null ? "D_DM2INT" : "D_INTER");
            try { _intermission.Show(new IntermissionView(_textures, _palette, stats), _level.transform, go); }
            catch (Exception ex) { Logger.LogWarning("Intermission screen failed: " + ex.Message); _intermission.Close(false); go(); }
        }

        // ------------------------------------------------------------------ level stats (for the intermission)

        private bool _exiting;
        private string _statsMap;
        private float _levelStart;
        private LevelGeometryBuilder _builderRef;
        private readonly HashSet<int> _secretsFound = new HashSet<int>();
        private readonly List<string> _episodeVisited = new List<string>();
        private IntermissionScreen _intermission;
        private ConfigEntry<bool> _intermissionOn;

        /// <summary>A new level (not a rebuild of the same one) starts its clock and secret count afresh.</summary>
        private void StartLevelStats(string map, bool force)
        {
            if (!force && _statsMap == map) return;
            _statsMap = map;
            _levelStart = Time.time;
            _secretsFound.Clear();
        }

        /// <summary>Doom's secrets: standing in a sector with special 9 counts it, once.</summary>
        private void TrackSecrets()
        {
            if (_level == null || _map == null || _builderRef == null || _exiting || Time.frameCount % 5 != 0) return;
            var head = Rig.Head;
            if (head == null) return;
            var local = _level.transform.InverseTransformPoint(head.position) / _geo.MetersPerUnit;
            int sec = _builderRef.SectorAt(local.x, local.z);
            if (sec >= 0 && _map.Sectors[sec].Special == Intermission.SecretSpecial && _secretsFound.Add(sec))
            {
                Hud.Message("A secret is revealed!");
                Logger.LogInfo("Secret found (sector " + sec + "): " + _secretsFound.Count + " on " + _map.Name + ".");
            }
        }

        private LevelStats CurrentStats(string next, bool secret)
        {
            var s = new LevelStats { Map = _mapName.Value.ToUpperInvariant(), NextMap = next, Secret = secret, Seconds = Mathf.Max(0, (int)(Time.time - _levelStart)) };
            s.ParSeconds = _wad.PwadMaps.Contains(s.Map) ? -1 : Intermission.Par(s.Map); // Doom shows par for its own levels only
            if (_map != null)
            {
                for (int ti = 0; ti < _map.Things.Count; ti++)
                {
                    var t = _map.Things[ti];
                    if (!ThingFlags.Present(t.Flags)) continue;
                    if (Intermission.CountKill(t.Type)) s.TotalKills++;
                    // Items that count and can be picked up here (the powerups aren't ported, so they aren't counted).
                    if (Intermission.CountItems.Contains(t.Type) && ItemPickupDef.ByType.ContainsKey(t.Type) && _ammoBoxOn.Value) { s.TotalItems++; if (_box.IsTaken(ti)) s.Items++; }
                }
                foreach (var sec in _map.Sectors) if (sec.Special == Intermission.SecretSpecial) s.TotalSecrets++;
            }
            s.Kills = Mathf.Min(_monsters.KilledCount, s.TotalKills);
            s.Secrets = _secretsFound.Count;
            int e, m, pe, pm;
            if (Intermission.ParseEpisode(s.Map, out e, out m))
            {
                if (_episodeVisited.Count > 0 && Intermission.ParseEpisode(_episodeVisited[0], out pe, out pm) && pe != e) _episodeVisited.Clear();
                if (!_episodeVisited.Contains(s.Map)) _episodeVisited.Add(s.Map);
                s.Visited.AddRange(_episodeVisited);
            }
            return s;
        }

        // ------------------------------------------------------------------ back to the Hub

        /// <summary>Removes the level and goes back to H3VR2's Hub (the lobby).</summary>
        private void ExitToHub()
        {
            Logger.LogInfo("Exit to the Hub.");
            if (_intermission != null) _intermission.Close(false);
            _exiting = false;
            if (!InDoomLevel) Unload(); // the Doom level takes itself down once the view is black
            try { var a = Footlong.FLSceneManager.SceneTransitionAsync(Footlong.Content.CommonSceneDefs.Hub, false, false); }
            catch (Exception ex) { Logger.LogWarning("Couldn't go to the Hub: " + ex.Message); }
        }

        // ------------------------------------------------------------------ music

        private string SoundFontPath
        {
            get
            {
                var set = _soundFontPath.Value.Trim();
                if (set.Length > 0) return set;
                // The data folder, then next to the WAD (a source port's folder: UZDoom / GZDoom keep theirs in soundfonts\).
                var dirs = new List<string> { DataFolder, Path.Combine(DataFolder, "soundfonts") };
                try { var wd = Path.GetDirectoryName(WadPath); if (!string.IsNullOrEmpty(wd)) { dirs.Add(wd); dirs.Add(Path.Combine(wd, "soundfonts")); } } catch (Exception) { }
                foreach (var d in dirs)
                {
                    try { if (!Directory.Exists(d)) continue; var sf = Directory.GetFiles(d, "*.sf2"); if (sf.Length > 0) return sf[0]; } catch (Exception) { }
                }
                return Path.Combine(DataFolder, "(no .sf2 here)");
            }
        }

        /// <summary>H3VR2 plays its sound through FMOD and may have no Unity AudioListener; Doom's music and sounds are
        /// Unity AudioSources, so give the player's head one if the scene has none.</summary>
        private void EnsureAudioListener()
        {
            try
            {
                if (UnityEngine.Object.FindFirstObjectByType<AudioListener>() != null || Rig.Head == null) return;
                Rig.Head.gameObject.AddComponent<AudioListener>();
                Logger.LogInfo("No Unity AudioListener in this scene (H3VR2 uses FMOD); added one to the player's head for Doom's sound.");
            }
            catch (Exception ex) { Logger.LogWarning("AudioListener: " + ex.Message); }
        }

        private void PlayMapMusic(string mapName)
        {
            if (!_musicOn.Value || _wad == null) return;
            string lump = Song.LumpForMap(_wad, mapName);
            if (lump == null || _wad.Find(lump) == null) { Logger.LogInfo("No music lump for " + mapName); if (_music != null) _music.Stop(); return; }
            PlayLump(lump);
        }

        private void PlayLump(string lump)
        {
            if (!_musicOn.Value || _wad == null || lump == null || _wad.Find(lump) == null) return;
            try
            {
                if (_music != null && _music.Playing == lump) return;
                if (_music == null)
                {
                    if (_soundFontFailed) return;
                    if (!File.Exists(SoundFontPath)) { _soundFontFailed = true; Logger.LogWarning("SoundFont not found, music disabled: " + SoundFontPath); return; }
                    var sf = new SoundFont(SoundFontPath);
                    _music = MusicPlayer.Create(sf);
                    _music.Volume = _musicVolume.Value;
                    Logger.LogInfo("SoundFont " + Path.GetFileName(SoundFontPath) + " loaded (" + sf.Presets.Count + " presets), output " + AudioSettings.outputSampleRate + " Hz");
                }
                var song = Song.Load(_wad.Read(lump), lump);
                if (song == null) { Logger.LogWarning(lump + " is not MUS or MIDI; skipping music."); return; }
                _music.Play(song);
                Logger.LogInfo("Music: " + lump);
            }
            catch (Exception ex)
            {
                _soundFontFailed = _music == null;
                Logger.LogError("Music failed: " + ex);
            }
        }
    }
}
