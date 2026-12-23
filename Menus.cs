using DoomLoader.Unity;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using DoomLoader.Doom;
using TubeKit;
using UnityEngine;

namespace DoomLoader
{
    /// <summary>
    /// The Doom settings page (TubeKit): in the VendO's settings app and on the wrist menu's MODS tab.
    /// Rows write the BepInEx config. Where a setting isn't stored the way a row counts (a file path, a map name), the
    /// row works on a mirror: an entry of a throwaway config file, kept in step with the real setting.
    /// </summary>
    public partial class Plugin
    {
        /// <summary>World scale choices, as meters per Doom unit = 1/n (bigger n: smaller level).</summary>
        private static readonly int[] ScaleSteps = { 32, 30, 28, 26, 25, 24 };
        private static readonly string[] SkillLabels = { "Too Young", "Not Rough", "Hurt Me", "Ultra-Violence", "Nightmare" };

        private SettingsPage _page;
        private List<string> _wads, _pwads;
        private ConfigFile _mirrorFile;
        private bool _mirroring;
        private readonly List<Action> _mirrors = new List<Action>();

        private void AddSettingsPage()
        {
            _wads = WadFiles();
            _pwads = PwadFiles();
            _mirrorFile = new ConfigFile(Path.Combine(_mod.Paths.EnsureCacheFolder(), "menu.cfg"), false) { SaveOnConfigSet = false };

            var p = _page = _mod.Settings.AddPage("Doom", new SettingsPageOptions { Key = "dlh3vr2.doom" });
            p.Button("Load Map", () => LoadMap(_mapName.Value));
            p.Button("New Game (Pistol Start)", () => { NewGame(); LoadMap(_mapName.Value); });

            var wad = Mirror("Wad", () => _wads.FindIndex(w => SamePath(w, WadPath)), i =>
            {
                if (i >= _wads.Count) return;
                _wadPath.Value = _wads[i];
                KeepMapInWad();
            });
            p.Choice(wad, _wads.Select(w => Path.GetFileName(w)).DefaultIfEmpty("No WAD").ToArray(), "WAD", ChoiceStyle.Steps);

            var pack = Mirror("MapPack", () => _pwads.FindIndex(w => SamePath(w, _pwadPath.Value.Trim())), i =>
            {
                if (i >= _pwads.Count) return;
                _pwadPath.Value = _pwads[i];
                KeepMapInWad();
            });
            p.Choice(pack, _pwads.Select(w => w.Length == 0 ? "None" : Path.GetFileName(w)).ToArray(), "Map Pack", ChoiceStyle.Steps);

            // The maps change with the WAD, and a row's options don't: a slider over the longest list, naming the map.
            var map = Mirror("Map", () => MapList().IndexOf(_mapName.Value.ToUpperInvariant()), i =>
            {
                var maps = MapList();
                if (maps.Count > 0) _mapName.Value = maps[Mathf.Clamp(i, 0, maps.Count - 1)];
            });
            p.Slider(map, "Map", new SliderOptions { Min = 0, Max = Mathf.Max(1, MostMaps() - 1), Step = 1, Format = v => MapAt(Mathf.RoundToInt(v)) });

            var scale = Mirror("Scale", () => Nearest(ScaleSteps.Select(n => 1f / n).ToArray(), _scale.Value), i => _scale.Value = 1f / ScaleSteps[i]);
            p.Choice(scale, ScaleSteps.Select(n => "1/" + n).ToArray(), "World Scale", ChoiceStyle.Steps);
            var skill = Mirror("Skill", () => _skill.Value - 1, i => _skill.Value = i + 1);
            p.Choice(skill, SkillLabels, "Skill", ChoiceStyle.Steps);

            p.Toggle(_monstersOn, "Monsters");
            p.Toggle(_weaponsOn, "Weapons");
            p.Toggle(_randomGuns, "Random Guns").EnabledWhen = () => _weaponsOn.Value;
            p.Toggle(_pistolStart, "Pistol at Start").EnabledWhen = () => _weaponsOn.Value;
            p.Toggle(_ammoBoxOn, "Ammo Box");
            p.Slider(_longSlotCount, "Extra Long Gun Slots", new SliderOptions { Min = 0, Max = LongGunSlots.Max, Step = 1 });
            p.Toggle(_requireKeys, "Keys Needed").EnabledWhen = () => _ammoBoxOn.Value; // the box picks the keys up
            p.Slider(_moveSpeed, "Move Speed", new SliderOptions { Min = 0.5f, Max = 4f, Step = 0.05f, Format = v => v.ToString("0.00") + "x" });
            p.Toggle(_intermissionOn, "End of Level Screen");
            p.Toggle(_lightingOn, "Hand / Gun Lighting");
            p.Slider(_itemLight, "Hand / Gun Light", new SliderOptions { Min = 0f, Max = 3f, Step = 0.05f, Format = Percent }).EnabledWhen = () => _lightingOn.Value;
            p.Slider(_brightness, "Brightness", new SliderOptions { Min = 0, Max = 31, Step = 1 });
            p.Toggle(_musicOn, "Music");
            p.Slider(_musicVolume, "Music Volume", new SliderOptions { Min = 0f, Max = 1f, Step = 0.05f, Format = Percent }).EnabledWhen = () => _musicOn.Value;
            p.Button("Restart Map", TeleportToStart).EnabledWhen = () => _level != null;
            p.Button("Remove Level", RemoveLevel).EnabledWhen = () => _level != null;
            p.Button("Exit to Hub", ExitToHub);
            p.Label("Most changes apply at the next Load Map.");

            foreach (var e in new ConfigEntryBase[] { _wadPath, _pwadPath, _mapName, _scale, _skill }) OnChanged(e, SyncMirrors);
            foreach (var e in new ConfigEntryBase[] { _wadPath, _pwadPath, _mapName }) OnChanged(e, DescribeLevel);
            _itemLight.SettingChanged += (s, a) => _lighting.Strength = _itemLight.Value;
            _musicVolume.SettingChanged += (s, a) => { if (_music != null) _music.Volume = _musicVolume.Value; };
            _musicOn.SettingChanged += (s, a) =>
            {
                if (!_musicOn.Value) { if (_music != null) _music.Stop(); }
                else if (_level != null && !_exiting && _map != null) PlayMapMusic(_map.Name);
            };
        }

        private static string Percent(float v) { return Mathf.RoundToInt(v * 100f) + " %"; }

        private void OnChanged(ConfigEntryBase entry, Action act)
        {
            Config.SettingChanged += (s, a) => { if (a.ChangedSetting == entry) act(); };
        }

        // ------------------------------------------------------------------ mirrors

        private ConfigEntry<int> Mirror(string key, Func<int> get, Action<int> set)
        {
            var e = _mirrorFile.Bind("Menu", key, 0, "");
            Action sync = () => e.Value = Mathf.Max(0, get());
            sync();
            _mirrors.Add(sync);
            e.SettingChanged += (s, a) => { if (!_mirroring) { set(e.Value); SyncMirrors(); } };
            return e;
        }

        private void SyncMirrors()
        {
            if (_mirroring) return;
            _mirroring = true;
            try { foreach (var m in _mirrors) m(); }
            finally { _mirroring = false; }
            if (_page != null) _page.Refresh();
        }

        // ------------------------------------------------------------------ lists for the page (read once, at start)

        private List<string> WadFiles()
        {
            var r = DataFiles().Where(f => IsWad(f) && WadFile.Kind(f) == "IWAD").ToList();
            var cur = WadPath;
            if (File.Exists(cur) && !r.Any(f => SamePath(f, cur))) r.Insert(0, cur);
            return r;
        }

        /// <summary>"" (none), then every map pack (.wad / .pk3) in the data folder.</summary>
        private List<string> PwadFiles()
        {
            var r = new List<string> { "" };
            r.AddRange(DataFiles().Where(f => f.EndsWith(".pk3", StringComparison.OrdinalIgnoreCase) || (IsWad(f) && WadFile.Kind(f) == "PWAD")));
            var cur = _pwadPath.Value.Trim();
            if (!r.Any(f => SamePath(f, cur))) r.Add(cur);
            return r;
        }

        private IEnumerable<string> DataFiles()
        {
            try { return Directory.Exists(DataFolder) ? Directory.GetFiles(DataFolder).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray() : new string[0]; }
            catch (Exception) { return new string[0]; }
        }

        private static bool IsWad(string f) { return f.EndsWith(".wad", StringComparison.OrdinalIgnoreCase); }
        private static bool SamePath(string a, string b) { return string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase); }

        private static int Nearest(float[] steps, float v)
        {
            int best = 0;
            for (int i = 1; i < steps.Length; i++) if (Mathf.Abs(steps[i] - v) < Mathf.Abs(steps[best] - v)) best = i;
            return best;
        }

        private List<string> MapList()
        {
            try { return EnsureWad() ? _wad.MapNames() : new List<string>(); }
            catch (Exception) { return new List<string>(); }
        }

        private string MapAt(int i)
        {
            var maps = MapList();
            return maps.Count == 0 ? "-" : maps[Mathf.Clamp(i, 0, maps.Count - 1)];
        }

        /// <summary>A new WAD without the chosen map: its first map.</summary>
        private void KeepMapInWad()
        {
            var maps = MapList();
            if (maps.Count > 0 && !maps.Contains(_mapName.Value.ToUpperInvariant())) _mapName.Value = maps[0];
        }

        /// <summary>The longest map list any WAD and map pack here make together.</summary>
        private int MostMaps()
        {
            int most = MapList().Count;
            foreach (var w in _wads)
                foreach (var p in _pwads)
                    try
                    {
                        var wad = new WadFile(w);
                        if (p.Length > 0) wad.AddPwad(p);
                        most = Mathf.Max(most, wad.MapNames().Count);
                    }
                    catch (Exception ex) { _mod.Log.Debug("Counting maps of " + w + " + " + p + ": " + ex.Message); }
            return most;
        }
    }
}
