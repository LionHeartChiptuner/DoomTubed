using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DoomLoader.Doom
{
    /// <summary>
    /// GZDoom's DECALDEF: pictures stuck on walls where blood, bullets and explosions hit. Decals (picture, size,
    /// tint, flips, translucency), weighted decal groups, a decal's "lower decal" (Brutal Doom's dripping smear
    /// under a splat), and the stretcher and fader animators. Generators tie actor classes to decals.
    /// </summary>
    public sealed class DecalDefs
    {
        public sealed class Decal
        {
            public string Name, Pic;
            public float XScale = 1, YScale = 1;
            public byte[] Shade;              // a single colour with the picture as its alpha mask (null: the picture's colours)
            public float Alpha = 1;
            public bool Additive, FullBright, FlipX, FlipY;
            public string Lower;              // another decal placed with it, behind
            public Animator Anim;
            public bool FromEngine;           // defined by the engine's DECALDEF (shared by all its games)
        }

        public sealed class Animator
        {
            public string Name, Kind;         // stretcher, fader (others are ignored)
            public float GoalX = -1, GoalY = -1, Start, Time;  // seconds (DECALDEF times are seconds)
        }

        private readonly Dictionary<string, Decal> _decals = new Dictionary<string, Decal>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<KeyValuePair<string, int>>> _groups = new Dictionary<string, List<KeyValuePair<string, int>>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Animator> _anims = new Dictionary<string, Animator>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _generators = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _parsingEngine;
        private readonly List<KeyValuePair<Decal, string>> _pendingAnims = new List<KeyValuePair<Decal, string>>();

        public int Count { get { return _decals.Count; } }
        public int GroupCount { get { return _groups.Count; } }
        public IEnumerable<Decal> All { get { return _decals.Values; } }

        public static DecalDefs Load(WadFile wad, Action<string> warn)
        {
            var d = new DecalDefs();
            // The engine's own DECALDEF first (its BloodSplat, Scorch, ... that mods name), then the mod's on top.
            if (wad.Engine != null)
                foreach (var e in wad.Engine.ReadAll("decaldef"))
                {
                    d._parsingEngine = true;
                    try { d.Parse(Encoding.GetEncoding(28591).GetString(e.Value)); }
                    catch (Exception ex) { if (warn != null) warn("Engine DECALDEF: " + ex.Message); }
                    d._parsingEngine = false;
                }
            foreach (var l in wad.Lumps)
                if (string.Equals(l.Name, "DECALDEF", StringComparison.OrdinalIgnoreCase))
                {
                    try { d.Parse(Encoding.GetEncoding(28591).GetString(wad.Read(l))); }
                    catch (Exception ex) { if (warn != null) warn("DECALDEF: " + ex.Message); }
                }
            d.Link();
            return d;
        }

        /// <summary>The decal an actor's Decal property (or a generator) names, a group picked by weight.</summary>
        public Decal Pick(string name, Random rng)
        {
            for (int depth = 0; depth < 8 && name != null; depth++)
            {
                Decal d;
                if (_decals.TryGetValue(name, out d)) return d;
                List<KeyValuePair<string, int>> g;
                if (_groups.TryGetValue(name, out g) && g.Count > 0)
                {
                    int total = 0;
                    foreach (var e in g) total += Math.Max(1, e.Value);
                    int r = rng.Next(total);
                    string pick = g[g.Count - 1].Key;
                    foreach (var e in g) { r -= Math.Max(1, e.Value); if (r < 0) { pick = e.Key; break; } }
                    name = pick;
                    continue;
                }
                string gen;
                if (_generators.TryGetValue(name, out gen)) { name = gen; continue; }
                return null;
            }
            return null;
        }

        /// <summary>A class's generator decal (DECALDEF "generator Class Decal"), or null.</summary>
        public string GeneratorFor(string cls)
        {
            string g;
            return cls != null && _generators.TryGetValue(cls, out g) ? g : null;
        }

        private void Link()
        {
            foreach (var p in _pendingAnims)
            {
                Animator a;
                if (_anims.TryGetValue(p.Value, out a)) p.Key.Anim = a;
            }
            _pendingAnims.Clear();
        }

        public void Parse(string text)
        {
            var t = Tokens(text);
            int i = 0;
            while (i < t.Count)
            {
                string k = t[i].ToLowerInvariant();
                i++;
                switch (k)
                {
                    case "decal":
                    {
                        string name = Next(t, ref i);
                        if (i < t.Count && t[i] != "{") Next(t, ref i); // optional decal number
                        if (!Open(t, ref i)) break;
                        var d = new Decal { Name = name, FromEngine = _parsingEngine };
                        while (i < t.Count && t[i] != "}")
                        {
                            string p = t[i++].ToLowerInvariant();
                            switch (p)
                            {
                                case "pic": d.Pic = Next(t, ref i); break;
                                case "x-scale": d.XScale = Flt(Next(t, ref i)); break;
                                case "y-scale": d.YScale = Flt(Next(t, ref i)); break;
                                case "shade": d.Shade = Rgb(Next(t, ref i)); break;
                                case "translucent": d.Alpha = Flt(Next(t, ref i)); break;
                                case "add": d.Alpha = Flt(Next(t, ref i)); d.Additive = true; break;
                                case "fullbright": d.FullBright = true; break;
                                case "randomflipx": d.FlipX = true; break;
                                case "randomflipy": d.FlipY = true; break;
                                case "lowerdecal": d.Lower = Next(t, ref i); break;
                                case "animator": _pendingAnims.Add(new KeyValuePair<Decal, string>(d, Next(t, ref i))); break;
                                case "solid": case "colors": Next(t, ref i); if (p == "colors") Next(t, ref i); break;
                                default: break; // flipx / flipy / opaqueblood...
                            }
                        }
                        i++;
                        _decals[name] = d;
                        break;
                    }
                    case "decalgroup":
                    {
                        string name = Next(t, ref i);
                        if (!Open(t, ref i)) break;
                        var g = new List<KeyValuePair<string, int>>();
                        while (i < t.Count && t[i] != "}")
                        {
                            string member = t[i++];
                            int w = 1;
                            if (i < t.Count && t[i] != "}") int.TryParse(t[i++], NumberStyles.Integer, CultureInfo.InvariantCulture, out w);
                            g.Add(new KeyValuePair<string, int>(member, w));
                        }
                        i++;
                        _groups[name] = g;
                        break;
                    }
                    case "stretcher": case "fader": case "slider": case "colorchanger": case "combiner":
                    {
                        string name = Next(t, ref i);
                        if (!Open(t, ref i)) break;
                        var a = new Animator { Name = name, Kind = k };
                        while (i < t.Count && t[i] != "}")
                        {
                            string p = t[i++].ToLowerInvariant();
                            if (k == "combiner") continue;
                            switch (p)
                            {
                                case "goalx": a.GoalX = Flt(Next(t, ref i)); break;
                                case "goaly": a.GoalY = Flt(Next(t, ref i)); break;
                                case "stretchstart": case "fadestart": case "slidestart": case "fadestart ": a.Start = Flt(Next(t, ref i)); break;
                                case "stretchtime": case "fadetime": case "slidetime": a.Time = Flt(Next(t, ref i)); break;
                                case "distx": case "disty": case "color": Next(t, ref i); break;
                                default: break;
                            }
                        }
                        i++;
                        _anims[name] = a;
                        break;
                    }
                    case "generator":
                    {
                        string cls = Next(t, ref i), decal = Next(t, ref i);
                        if (cls.Length > 0 && decal.Length > 0) _generators[cls] = decal;
                        break;
                    }
                    default: break;
                }
            }
        }

        private static bool Open(List<string> t, ref int i)
        {
            if (i < t.Count && t[i] == "{") { i++; return true; }
            return false;
        }

        private static string Next(List<string> t, ref int i) { return i < t.Count && t[i] != "}" && t[i] != "{" ? t[i++] : ""; }

        private static float Flt(string s) { float v; return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0f; }

        /// <summary>"rr gg bb" in hex.</summary>
        private static byte[] Rgb(string s)
        {
            var p = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length < 3) return null;
            var c = new byte[3];
            for (int k = 0; k < 3; k++)
            {
                int v;
                if (!int.TryParse(p[k], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return null;
                c[k] = (byte)Math.Max(0, Math.Min(255, v));
            }
            return c;
        }

        private static List<string> Tokens(string s)
        {
            var t = new List<string>();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == ',' || c == ';') { i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; continue; }
                if (c == '{' || c == '}') { t.Add(c.ToString()); i++; continue; }
                if (c == '"')
                {
                    int e = s.IndexOf('"', i + 1);
                    if (e < 0) e = s.Length;
                    t.Add(s.Substring(i + 1, e - i - 1));
                    i = e + 1;
                    continue;
                }
                int st = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}' && s[i] != '"' && s[i] != ',' && s[i] != ';') i++;
                t.Add(s.Substring(st, i - st));
            }
            return t;
        }
    }
}
