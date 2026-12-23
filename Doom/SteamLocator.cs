using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

#pragma warning disable CA1416 // the registry is Windows-only; so is H3VR

namespace DoomLoader.Doom
{
    /// <summary>
    /// Finds Doom's WADs in Steam installs: Steam's folder from the registry (or its default places), every library in
    /// steamapps\libraryfolders.vdf, and in each the apps' install folders (from their appmanifest_N.acf):
    /// The Ultimate Doom (2280: base\, and the 2024 DOOM + DOOM II re-release's rerelease\), DOOM II (2300: base\,
    /// masterbase\, rerelease\), Final Doom (2290: base\) and DOOM 3 BFG Edition (208200: base\wads\).
    /// </summary>
    public static class SteamLocator
    {
        private static readonly string[][] Apps =
        {
            // app id, default install folder, then the subfolders holding WADs
            new[] { "2280", "Ultimate Doom", "rerelease", "base", "" },
            new[] { "2300", "Doom 2", "rerelease", "base", "masterbase", "" },
            new[] { "2290", "Final Doom", "base", "" },
            new[] { "208200", "DOOM 3 BFG Edition", @"base\wads" },
        };

        /// <summary>The re-release's add-on content built for its own engine (id24): skipped, it won't play here.</summary>
        private static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "id1.wad", "id24res.wad", "extras.wad" };

        /// <summary>Every .wad in Steam's Doom installs (IWADs and map packs), or none. <paramref name="how"/> says where.</summary>
        public static List<string> FindWads(out string how)
        {
            var wads = new List<string>();
            var found = new List<string>();
            foreach (var steam in SteamRoots())
                foreach (var lib in Libraries(steam))
                    foreach (var app in Apps)
                    {
                        string install = InstallDir(lib, app[0], app[1]);
                        if (install == null) continue;
                        int before = wads.Count;
                        for (int i = 2; i < app.Length; i++)
                        {
                            string dir = app[i].Length > 0 ? Path.Combine(install, app[i]) : install;
                            if (!Directory.Exists(dir)) continue;
                            string[] files;
                            try { files = Directory.GetFiles(dir, "*.wad"); } catch (Exception) { continue; }
                            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                            foreach (var f in files)
                            {
                                if (Skip.Contains(Path.GetFileName(f))) continue;
                                bool dup = false;
                                foreach (var w in wads) if (string.Equals(Path.GetFileName(w), Path.GetFileName(f), StringComparison.OrdinalIgnoreCase)) dup = true;
                                if (!dup) wads.Add(f); // the first folder listed wins (the re-release's before the originals)
                            }
                        }
                        if (wads.Count > before) found.Add(install);
                    }
            how = found.Count > 0 ? "Steam: " + string.Join(", ", found.ToArray()) : "no Doom game found in Steam's libraries";
            return wads;
        }

        /// <summary>Steam's own folder(s): the registry first, then where Steam installs by default.</summary>
        public static List<string> SteamRoots()
        {
            var list = new List<string>();
            Add(list, Reg(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath"));
            Add(list, Reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"));
            Add(list, Reg(@"HKEY_LOCAL_MACHINE\SOFTWARE\Valve\Steam", "InstallPath"));
            foreach (var env in new[] { "ProgramFiles(x86)", "ProgramFiles" })
            {
                var pf = Environment.GetEnvironmentVariable(env);
                if (!string.IsNullOrEmpty(pf)) Add(list, Path.Combine(pf, "Steam"));
            }
            return list;
        }

        /// <summary>The Steam folder itself and every library in its libraryfolders.vdf.</summary>
        public static List<string> Libraries(string steamRoot)
        {
            var list = new List<string>();
            Add(list, steamRoot);
            foreach (var vdf in new[] { Path.Combine(Path.Combine(steamRoot, "steamapps"), "libraryfolders.vdf"), Path.Combine(Path.Combine(steamRoot, "config"), "libraryfolders.vdf") })
            {
                string text;
                try { if (!File.Exists(vdf)) continue; text = File.ReadAllText(vdf); }
                catch (Exception) { continue; }
                foreach (var p in ParseLibraryFolders(text)) Add(list, p);
            }
            return list;
        }

        /// <summary>The library paths in a libraryfolders.vdf: the new layout ("path" "D:\\SteamLibrary") or the old
        /// one ("1" "D:\\SteamLibrary").</summary>
        public static List<string> ParseLibraryFolders(string vdf)
        {
            var list = new List<string>();
            foreach (Match m in Regex.Matches(vdf ?? "", "\"(?:path|\\d+)\"\\s+\"((?:[^\"\\\\]|\\\\.)+)\""))
            {
                var p = m.Groups[1].Value.Replace("\\\\", "\\");
                if (p.IndexOf(':') > 0 || p.StartsWith("/") || p.StartsWith("\\")) list.Add(p);
            }
            return list;
        }

        /// <summary>An app's folder in this library (its appmanifest's installdir, else the default name), or null.</summary>
        public static string InstallDir(string library, string appId, string defaultName)
        {
            string apps = Path.Combine(library, "steamapps");
            string name = defaultName;
            try
            {
                string acf = Path.Combine(apps, "appmanifest_" + appId + ".acf");
                if (File.Exists(acf))
                {
                    var m = Regex.Match(File.ReadAllText(acf), "\"installdir\"\\s+\"([^\"]+)\"");
                    if (m.Success) name = m.Groups[1].Value;
                }
                else return null; // not installed in this library
            }
            catch (Exception) { }
            string dir = Path.Combine(Path.Combine(apps, "common"), name);
            return Directory.Exists(dir) ? dir : null;
        }

        private static string Reg(string key, string value)
        {
            try { return Microsoft.Win32.Registry.GetValue(key, value, null) as string; }
            catch (Exception) { return null; }
        }

        private static void Add(List<string> list, string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            dir = dir.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
            if (!Directory.Exists(dir)) return;
            foreach (var d in list) if (string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)) return;
            list.Add(dir);
        }
    }
}
