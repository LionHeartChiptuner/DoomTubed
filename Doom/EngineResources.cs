using System;
using System.Collections.Generic;
using System.IO;

namespace DoomLoader.Doom
{
    /// <summary>
    /// The GZDoom-family engine's own resource files from the player's install (uzdoom.pk3 / gzdoom.pk3 /
    /// lzdoom.pk3, then lights.pk3 and brightmaps.pk3), which GZDoom loads under every game: its base decal
    /// pictures and DECALDEF, the standard Doom dynamic lights and brightmaps. Mods like Brutal Doom lean on them.
    /// They rank below the IWAD, PWADs and the mod (only used where those have nothing). Nothing is shipped.
    /// "filter/doom..." folders count for Doom games, as in GZDoom.
    /// </summary>
    public sealed class EngineResources
    {
        private readonly List<Pk3> _paks = new List<Pk3>();
        private readonly Dictionary<string, KeyValuePair<Pk3, Pk3.Entry>> _paths = new Dictionary<string, KeyValuePair<Pk3, Pk3.Entry>>();
        private readonly Dictionary<string, string> _byName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _order = new List<string>(); // paths in load order (pak by pak)

        public IList<Pk3> Paks { get { return _paks; } }
        public int Count { get { return _paths.Count; } }

        public static readonly string[] EngineNames = { "uzdoom.pk3", "gzdoom.pk3", "lzdoom.pk3", "vkdoom.pk3" };
        public static readonly string[] ExtraNames = { "lights.pk3", "brightmaps.pk3" };

        /// <summary>The engine pk3s in the first of <paramref name="folders"/> that has one (null if none).
        /// <paramref name="freedoom"/> picks Freedoom's filter folders instead of id's.</summary>
        public static EngineResources Find(IEnumerable<string> folders, bool freedoom)
        {
            foreach (var f in folders)
            {
                if (string.IsNullOrEmpty(f) || !Directory.Exists(f)) continue;
                string engine = null;
                foreach (var n in EngineNames) { var p = Path.Combine(f, n); if (File.Exists(p)) { engine = p; break; } }
                if (engine == null) continue;
                var r = new EngineResources();
                r.Add(engine, freedoom);
                foreach (var n in ExtraNames) { var p = Path.Combine(f, n); if (File.Exists(p)) r.Add(p, freedoom); }
                return r;
            }
            return null;
        }

        public void Add(string path, bool freedoom)
        {
            Pk3 pak;
            try { pak = new Pk3(path); } catch (Exception) { return; }
            _paks.Add(pak);
            foreach (var e in pak.Entries)
            {
                if (e.Size <= 0 || e.Path.EndsWith("/")) continue;
                string p = e.Path.Replace('\\', '/').ToLowerInvariant();
                if (p.StartsWith("filter/"))
                {
                    int slash = p.IndexOf('/', 7);
                    if (slash < 0) continue;
                    string filter = p.Substring(7, slash - 7);
                    if (!FilterApplies(filter, freedoom)) continue;
                    p = p.Substring(slash + 1);
                }
                _paths[p] = new KeyValuePair<Pk3, Pk3.Entry>(pak, e);
                _order.Add(p);
                string file = p.Substring(p.LastIndexOf('/') + 1);
                int dot = file.LastIndexOf('.');
                if (dot > 0) file = file.Substring(0, dot);
                if (file.Length > 0) _byName[file] = p;
            }
        }

        /// <summary>GZDoom's game filters for Doom: "doom", "doom.id..." (or "doom.freedoom..." for Freedoom).</summary>
        private static bool FilterApplies(string filter, bool freedoom)
        {
            if (filter == "doom" || filter == "game-doom" || filter == "game-doomchex") return true;
            return freedoom ? filter.StartsWith("doom.freedoom") : filter.StartsWith("doom.id");
        }

        public byte[] ReadPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            KeyValuePair<Pk3, Pk3.Entry> e;
            return _paths.TryGetValue(path.Replace('\\', '/').TrimStart('/').ToLowerInvariant(), out e) ? Safe(e) : null;
        }

        /// <summary>A file by its name without extension, anywhere (the latest pak wins).</summary>
        public byte[] ReadByName(string name)
        {
            string p;
            return !string.IsNullOrEmpty(name) && _byName.TryGetValue(name, out p) ? ReadPath(p) : null;
        }

        /// <summary>Every top-level text lump called <paramref name="lump"/> (e.g. "decaldef", "gldefs"), in load
        /// order, with its path.</summary>
        public List<KeyValuePair<string, byte[]>> ReadAll(string lump)
        {
            var r = new List<KeyValuePair<string, byte[]>>();
            foreach (var p in _order)
            {
                if (p.IndexOf('/') >= 0) continue;
                int dot = p.IndexOf('.');
                string n = dot > 0 ? p.Substring(0, dot) : p;
                if (!string.Equals(n, lump, StringComparison.OrdinalIgnoreCase)) continue;
                var d = ReadPath(p);
                if (d != null) r.Add(new KeyValuePair<string, byte[]>(p, d));
            }
            return r;
        }

        private static byte[] Safe(KeyValuePair<Pk3, Pk3.Entry> e)
        {
            try { return e.Key.Read(e.Value); } catch (Exception) { return null; }
        }
    }
}
