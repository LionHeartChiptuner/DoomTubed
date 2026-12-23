using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace DoomLoader.Doom
{
    /// <summary>A lump directory entry inside a WAD file.</summary>
    public sealed class Lump
    {
        public string Name;
        public int Offset;
        public int Size;
        public int Index;
        internal byte[] Source; // the file this lump lives in (an IWAD and the PWADs layered on it)
        internal Pk3 Zip; internal Pk3.Entry Entry; // or a pk3 entry, read on demand
        /// <summary>Where the lump came from: "" for WAD lumps, else its pk3 path (e.g. sprites/Monsters/TROOA1.png).</summary>
        public string FullPath = "";
    }

    /// <summary>
    /// Minimal IWAD/PWAD reader. Loads whole files into memory (DOOM.WAD is ~11 MB). PWADs can be layered on top with
    /// <see cref="AddPwad"/>: their lumps come later in the directory, so they win every by-name lookup — Doom's own
    /// rule (maps, textures, flats, sprites, sounds and music all get replaced that way).
    /// </summary>
    public sealed class WadFile
    {
        public readonly string Path;
        public readonly bool IsIwad;
        public readonly List<Lump> Lumps = new List<Lump>();
        /// <summary>Every file in load order: the base WAD, then PWADs.</summary>
        public readonly List<string> Files = new List<string>();
        /// <summary>Maps the PWADs bring (in their own order); empty with no PWAD.</summary>
        public readonly List<string> PwadMaps = new List<string>();

        public WadFile(string path)
        {
            Path = path;
            IsIwad = Append(path, true) == "IWAD";
        }

        /// <summary>Identifies this exact combination of files.</summary>
        public string Key { get { return string.Join("|", Files.ToArray()); } }

        /// <summary>Layers a PWAD (custom maps / textures / sprites) over what's loaded.</summary>
        public void AddPwad(string path) { AddPwad(path, true); }

        /// <summary>Layers a PWAD or pk3. With <paramref name="maps"/> false only its resources are used (a gameplay mod
        /// like Brutal Doom laid over another map set): a pk3's embedded map WADs are skipped and nothing joins PwadMaps.</summary>
        public void AddPwad(string path, bool maps)
        {
            int first = Lumps.Count;
            Append(path, maps);
            if (!maps) return;
            for (int i = first; i + 1 < Lumps.Count; i++)
                if (Lumps[i + 1].Name == "THINGS" && !PwadMaps.Contains(Lumps[i].Name)) PwadMaps.Add(Lumps[i].Name);
        }

        /// <summary>The maps in a WAD file, reading only its directory (cheap, for menus).</summary>
        public static List<string> ListMaps(string path)
        {
            var maps = new List<string>();
            try
            {
                if (Pk3.IsZip(path))
                {
                    var w = new WadFile();
                    w.AppendPk3(path, true, false);
                    return w.MapNames();
                }
                using (var f = File.OpenRead(path))
                using (var r = new BinaryReader(f))
                {
                    if (f.Length < 12) return maps;
                    r.ReadBytes(4);
                    int count = r.ReadInt32(), dir = r.ReadInt32();
                    if (count <= 0 || dir < 0 || dir + (long)count * 16 > f.Length) return maps;
                    f.Position = dir;
                    var d = r.ReadBytes(count * 16);
                    string prev = null;
                    for (int i = 0; i < count; i++)
                    {
                        string name = ReadName(d, i * 16 + 8);
                        if (name == "THINGS" && prev != null && !maps.Contains(prev)) maps.Add(prev);
                        prev = name;
                    }
                }
            }
            catch (Exception) { }
            return maps;
        }

        private WadFile() { }

        /// <summary>"IWAD" or "PWAD" from a file's header, "PK3" for a zip archive, or null if it's neither.</summary>
        public static string Kind(string path)
        {
            try
            {
                using (var f = File.OpenRead(path))
                {
                    var b = new byte[4];
                    if (f.Read(b, 0, 4) < 4) return null;
                    string id = Encoding.ASCII.GetString(b);
                    if (id == "PK\x03\x04") return "PK3";
                    return id == "IWAD" || id == "PWAD" ? id : null;
                }
            }
            catch (Exception) { return null; }
        }

        private string Append(string path, bool maps)
        {
            if (Pk3.IsZip(path)) { AppendPk3(path, maps, true); Files.Add(path); return "PK3"; }
            if (new FileInfo(path).Length > Limits.File) throw new InvalidOperationException("File is too large (over " + (Limits.File >> 20) + " MB): " + path);
            var data = File.ReadAllBytes(path);
            string id = AppendWad(data, null, path);
            Files.Add(path);
            return id;
        }

        /// <summary>Adds a WAD image's lumps. <paramref name="mapName"/> renames its first map (a pk3's maps/NAME.wad).</summary>
        private string AppendWad(byte[] data, string mapName, string path)
        {
            if (data.Length < 12) throw new InvalidOperationException("File too small to be a WAD: " + path);
            string id = Encoding.ASCII.GetString(data, 0, 4);
            if (id != "IWAD" && id != "PWAD") throw new InvalidOperationException("Not a WAD (header '" + id + "'): " + path);
            int firstLump = Lumps.Count;

            int count = BitConverter.ToInt32(data, 4);
            int dirOffset = BitConverter.ToInt32(data, 8);
            if (count < 0 || count > Limits.Lumps || dirOffset < 0 || dirOffset + (long)count * 16 > data.Length) throw new InvalidOperationException("Damaged WAD directory: " + path);
            for (int i = 0; i < count; i++)
            {
                int o = dirOffset + i * 16;
                Lumps.Add(new Lump
                {
                    Offset = BitConverter.ToInt32(data, o),
                    Size = BitConverter.ToInt32(data, o + 4),
                    Name = ReadName(data, o + 8),
                    Index = Lumps.Count,
                    Source = data
                });
            }
            if (mapName != null)
                for (int i = firstLump; i + 1 < Lumps.Count; i++)
                    if (Lumps[i + 1].Name == "THINGS") { Lumps[i].Name = mapName; break; }
            return id;
        }

        // pk3 folders that are lump namespaces, and the WAD markers they become (so Between() sees them as usual).
        private static readonly Dictionary<string, string> Namespaces = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "sprites", "S" }, { "flats", "F" }, { "patches", "P" }, { "textures", "TX" },
            { "graphics", "" }, { "sounds", "" }, { "music", "" },
        };
        private static readonly string[] SkipImageExt = { ".jpg", ".jpeg", ".tga", ".bmp", ".dds", ".pcx", ".gif" };

        /// <summary>
        /// Adds a pk3's contents the way ZDoom does: sprites/, flats/, patches/ and textures/ become namespaced lumps,
        /// graphics/, sounds/, music/ and root files become global lumps (named by their file name up to the first dot),
        /// and maps/NAME.wad plus WADs in the root are embedded WADs. Other folders (actors, acs, models...) are ignored.
        /// Sounds (other than DMX, WAV and Ogg) and music (other than MUS and MIDI) this mod can't play are left out, so they don't
        /// silence the base WAD's own ones; so are images that aren't PNG or Doom pictures.
        /// </summary>
        internal void AppendPk3(string path, bool maps, bool resources)
        {
            var zip = new Pk3(path);
            if (resources) foreach (var e in zip.Entries) _paths[e.Path.ToLowerInvariant()] = new KeyValuePair<Pk3, Pk3.Entry>(zip, e);
            var groups = new Dictionary<string, List<Lump>>();
            var order = new List<string>();
            long embeddedLeft = Limits.File;
            foreach (var e in zip.Entries)
            {
                string full = e.Path;
                int slash = full.IndexOf('/');
                string dir = slash < 0 ? "" : full.Substring(0, slash);
                string file = full.Substring(full.LastIndexOf('/') + 1);
                if (file.Length == 0) continue;
                string ext = file.LastIndexOf('.') > 0 ? file.Substring(file.LastIndexOf('.')).ToLowerInvariant() : "";

                bool embedded = ext == ".wad" && (slash < 0 || (dir.Equals("maps", StringComparison.OrdinalIgnoreCase) && full.IndexOf('/', slash + 1) < 0));
                if (embedded)
                {
                    if (!maps || (embeddedLeft -= e.Size) < 0) continue;
                    try
                    {
                        var data = zip.Read(e);
                        string mapName = slash < 0 ? null : LumpName(file);
                        if (!resources)
                        {
                            // Listing only: the directory is enough.
                            var tmp = new WadFile();
                            tmp.AppendWad(data, mapName, full);
                            foreach (var m in tmp.MapNames()) { Lumps.Add(new Lump { Name = m, Index = Lumps.Count }); Lumps.Add(new Lump { Name = "THINGS", Index = Lumps.Count }); }
                        }
                        else AppendWad(data, mapName, path + ":" + full);
                    }
                    catch (Exception) { }
                    continue;
                }
                if (!resources) continue;

                string ns;
                if (slash < 0) ns = "";
                else if (!Namespaces.TryGetValue(dir, out ns)) continue;
                if (ns.Length > 0 && Array.IndexOf(SkipImageExt, ext) >= 0) continue;
                if (dir.Equals("sounds", StringComparison.OrdinalIgnoreCase) && !Playable(zip, e, true)) continue;
                if (dir.Equals("music", StringComparison.OrdinalIgnoreCase) && !Playable(zip, e, false)) continue;

                string name = LumpName(file);
                if (name.Length == 0) continue;
                var lump = new Lump { Name = name, Size = e.Size, Zip = zip, Entry = e, FullPath = full };
                List<Lump> g;
                if (!groups.TryGetValue(ns, out g)) { groups[ns] = g = new List<Lump>(); order.Add(ns); }
                g.Add(lump);
            }
            foreach (var ns in order)
            {
                if (ns.Length > 0) Lumps.Add(new Lump { Name = ns + "_START", Index = Lumps.Count });
                foreach (var l in groups[ns]) { l.Index = Lumps.Count; Lumps.Add(l); }
                if (ns.Length > 0) Lumps.Add(new Lump { Name = ns + "_END", Index = Lumps.Count });
            }
        }

        private readonly Dictionary<string, KeyValuePair<Pk3, Pk3.Entry>> _paths = new Dictionary<string, KeyValuePair<Pk3, Pk3.Entry>>();

        /// <summary>A file inside a loaded pk3 by its path (DECORATE's #include), or null. The latest pk3 wins.</summary>
        public byte[] ReadPath(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string p = path.Replace("\\", "/").TrimStart('/').ToLowerInvariant();
            if (p.StartsWith("./")) p = p.Substring(2);
            KeyValuePair<Pk3, Pk3.Entry> e;
            if (_paths.TryGetValue(p, out e)) return e.Key.Read(e.Value);
            var l = p.IndexOf('/') < 0 && p.Length <= 8 ? Find(p) : null; // a WAD lump by name
            return l != null ? Read(l) : null;
        }

        private Dictionary<string, string> _noExt;

        /// <summary>A pk3 file by path ignoring its extension (MODELDEF skins name "spark1.tga" where the pk3 holds
        /// SPARK1.png, which GZDoom still finds), or null.</summary>
        public byte[] ReadPathAnyExtension(string path)
        {
            var d = ReadPath(path);
            if (d != null || string.IsNullOrEmpty(path)) return d;
            if (_noExt == null)
            {
                _noExt = new Dictionary<string, string>();
                foreach (var k in _paths.Keys) { string n = StripExt(k); if (!_noExt.ContainsKey(n)) _noExt[n] = k; }
            }
            string full;
            return _noExt.TryGetValue(StripExt(path.Replace("\\", "/").TrimStart('/').ToLowerInvariant()), out full) ? ReadPath(full) : null;
        }

        private Dictionary<string, string> _byFileName;

        /// <summary>The player's GZDoom-family engine pk3s, the last place names are looked up (null: none).</summary>
        public EngineResources Engine;

        /// <summary>A pk3 file by its file name without extension, at any length (GZDoom's long texture names, e.g.
        /// graphics/BLOODECAL/BSPLGBIG1.png for "BSPLGBIG1"); else a WAD lump by name. Null if neither.</summary>
        public byte[] ReadByName(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (_byFileName == null)
            {
                _byFileName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var k in _paths.Keys)
                {
                    string f = StripExt(k.Substring(k.LastIndexOf('/') + 1));
                    if (f.Length > 0) _byFileName[f] = k; // the latest pk3 wins
                }
            }
            string full;
            if (_byFileName.TryGetValue(name, out full)) return ReadPath(full);
            var l = name.Length <= 8 ? Find(name.ToUpperInvariant()) : null;
            if (l != null) return Read(l);
            return Engine != null ? Engine.ReadByName(name) : null;
        }

        private static string StripExt(string p)
        {
            int slash = p.LastIndexOf('/'), dot = p.LastIndexOf('.');
            return dot > slash ? p.Substring(0, dot) : p;
        }

        /// <summary>A pk3 file's lump name: the file name up to its first dot, at most 8 characters, upper case
        /// ('^' stands for '\', which file names can't hold).</summary>
        private static string LumpName(string file)
        {
            int dot = file.IndexOf('.');
            string n = dot > 0 ? file.Substring(0, dot) : file;
            if (n.Length > 8) n = n.Substring(0, 8);
            return n.Replace('^', '\\').ToUpperInvariant();
        }

        /// <summary>Doom DMX, WAV or Ogg Vorbis sounds (Ogg is decoded by the game); MUS or MIDI music.</summary>
        private static bool Playable(Pk3 zip, Pk3.Entry e, bool sound)
        {
            if (e.Size < 4) return false;
            byte[] h;
            try { h = zip.Peek(e, 4); } catch (Exception) { return false; }
            if (sound) return (h[0] == 3 && h[1] == 0) || (h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F') || (h[0] == 'O' && h[1] == 'g' && h[2] == 'g' && h[3] == 'S');
            return (h[0] == 'M' && h[1] == 'U' && h[2] == 'S' && h[3] == 0x1A) || (h[0] == 'M' && h[1] == 'T' && h[2] == 'h' && h[3] == 'd');
        }

        public static string ReadName(byte[] data, int offset)
        {
            int len = 0;
            while (len < 8 && data[offset + len] != 0) len++;
            return Encoding.ASCII.GetString(data, offset, len).ToUpperInvariant();
        }

        /// <summary>Last lump with the given name (later lumps override earlier ones, like Doom's W_GetNumForName).</summary>
        public Lump Find(string name)
        {
            name = name.ToUpperInvariant();
            for (int i = Lumps.Count - 1; i >= 0; i--)
                if (Lumps[i].Name == name) return Lumps[i];
            return null;
        }

        public byte[] Read(Lump lump)
        {
            if (lump.Size > Limits.Lump) return new byte[0];
            if (lump.Zip != null) return lump.Zip.Read(lump.Entry);
            if (lump.Source == null || lump.Size <= 0 || lump.Offset < 0 || lump.Offset + (long)lump.Size > lump.Source.Length) return new byte[0];
            var b = new byte[lump.Size];
            Buffer.BlockCopy(lump.Source, lump.Offset, b, 0, lump.Size);
            return b;
        }

        /// <summary>The first bytes of a lump (a format check without reading all of a big one).</summary>
        public byte[] Peek(Lump lump, int n)
        {
            if (lump.Zip != null) return lump.Zip.Peek(lump.Entry, n);
            if (lump.Source == null) return new byte[0];
            if (lump.Offset < 0 || lump.Size <= 0 || lump.Offset + (long)lump.Size > lump.Source.Length) return new byte[0];
            n = Math.Min(n, lump.Size);
            var b = new byte[n];
            Buffer.BlockCopy(lump.Source, lump.Offset, b, 0, n);
            return b;
        }

        public byte[] Read(string name)
        {
            var l = Find(name);
            return l == null ? null : Read(l);
        }

        /// <summary>All lumps strictly between marker lumps (e.g. F_START/F_END, also accepting FF_START etc.).</summary>
        public List<Lump> Between(string startSuffix, string endSuffix)
        {
            var result = new List<Lump>();
            bool inside = false;
            foreach (var l in Lumps)
            {
                if (l.Name == startSuffix || l.Name == startSuffix.Substring(0, 1) + startSuffix) { inside = true; continue; }
                if (l.Name == endSuffix || l.Name == endSuffix.Substring(0, 1) + endSuffix) { inside = false; continue; }
                // Nested sub-markers (F1_START, P2_END, ...) carry no data.
                if (l.Size == 0) continue;
                if (inside) result.Add(l);
            }
            return result;
        }

        /// <summary>Map marker names present in these WADs (ExMy / MAPxx) in directory order; a PWAD's replacements keep the
        /// base WAD's order and its new maps follow.</summary>
        public List<string> MapNames()
        {
            var maps = new List<string>();
            for (int i = 0; i + 1 < Lumps.Count; i++)
            {
                if (Lumps[i + 1].Name == "THINGS" && !maps.Contains(Lumps[i].Name))
                    maps.Add(Lumps[i].Name);
            }
            return maps;
        }
    }
}

