using System;
using System.Collections.Generic;
using System.Globalization;

namespace DoomLoader.Doom.Decorate
{
    /// <summary>
    /// ZDoom palette translations ("Translation" on an actor): palette index ranges remapped to other index ranges
    /// ("168:191=192:207"), to colour gradients ("16:47=[255,0,0]:[64,0,0]"), desaturated gradients ("%[..]:[..]"),
    /// colourised ("#[r,g,b]") or tinted ("@amount[r,g,b]"). Brutal Doom recolours its red gore green and blue this way.
    /// </summary>
    public static class Translation
    {
        /// <summary>A 256-entry index remap, or null if the specs change nothing (or can't be read).</summary>
        public static byte[] Build(IEnumerable<string> specs, DoomPalette pal)
        {
            if (pal == null) return null;
            var map = new byte[256];
            for (int i = 0; i < 256; i++) map[i] = (byte)i;
            bool any = false;
            var cache = new Dictionary<int, byte>();
            foreach (var raw in specs)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                foreach (var part in SplitTop(raw))
                {
                    try { if (Apply(part.Trim(), map, pal, cache)) any = true; }
                    catch (Exception) { }
                }
            }
            return any ? map : null;
        }

        /// <summary>Splits "a, b" on commas that aren't inside [ ] (one string may hold several ranges).</summary>
        private static IEnumerable<string> SplitTop(string s)
        {
            int depth = 0, start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '[') depth++;
                else if (s[i] == ']') depth--;
                else if (s[i] == ',' && depth == 0) { yield return s.Substring(start, i - start); start = i + 1; }
            }
            yield return s.Substring(start);
        }

        private static bool Apply(string spec, byte[] map, DoomPalette pal, Dictionary<int, byte> cache)
        {
            int eq = spec.IndexOf('=');
            if (eq < 0) return false;
            int a, b;
            if (!Range(spec.Substring(0, eq), out a, out b)) return false;
            if (a > b) { int t = a; a = b; b = t; }
            a = Clamp(a); b = Clamp(b);
            string rhs = spec.Substring(eq + 1).Trim();
            if (rhs.Length == 0) return false;
            var src = (byte[])map.Clone(); // ranges read the palette as it was before this one

            if (rhs[0] == '[' || rhs[0] == '%')
            {
                bool desat = rhs[0] == '%';
                if (desat) rhs = rhs.Substring(1);
                int colon = rhs.IndexOf(']');
                if (colon < 0) return false;
                var c1 = Rgb(rhs.Substring(0, colon + 1));
                var rest = rhs.Substring(colon + 1).TrimStart(':', ' ');
                var c2 = Rgb(rest);
                if (c1 == null || c2 == null) return false;
                for (int i = a; i <= b; i++)
                {
                    double t;
                    if (desat)
                    {
                        int p = src[i] * 3;
                        t = Math.Min(1, (pal.Rgb[p] * 0.299 + pal.Rgb[p + 1] * 0.587 + pal.Rgb[p + 2] * 0.114) / 255.0);
                        // GZDoom's desaturated ranges run from the first colour (dark) to the second (bright).
                    }
                    else t = b == a ? 0 : (i - a) / (double)(b - a);
                    map[i] = Nearest(pal, cache, c1[0] + (c2[0] - c1[0]) * t, c1[1] + (c2[1] - c1[1]) * t, c1[2] + (c2[2] - c1[2]) * t);
                }
                return true;
            }
            if (rhs[0] == '#')
            {
                var c = Rgb(rhs.Substring(1));
                if (c == null) return false;
                for (int i = a; i <= b; i++)
                {
                    int p = src[i] * 3;
                    double l = (pal.Rgb[p] * 0.299 + pal.Rgb[p + 1] * 0.587 + pal.Rgb[p + 2] * 0.114) / 255.0;
                    map[i] = Nearest(pal, cache, c[0] * l, c[1] * l, c[2] * l);
                }
                return true;
            }
            if (rhs[0] == '@')
            {
                int br = rhs.IndexOf('[');
                if (br < 0) return false;
                double amount;
                if (!double.TryParse(rhs.Substring(1, br - 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out amount)) return false;
                amount = Math.Max(0, Math.Min(1, amount / 100.0));
                var c = Rgb(rhs.Substring(br));
                if (c == null) return false;
                for (int i = a; i <= b; i++)
                {
                    int p = src[i] * 3;
                    map[i] = Nearest(pal, cache, pal.Rgb[p] + (c[0] - pal.Rgb[p]) * amount, pal.Rgb[p + 1] + (c[1] - pal.Rgb[p + 1]) * amount, pal.Rgb[p + 2] + (c[2] - pal.Rgb[p + 2]) * amount);
                }
                return true;
            }
            int c0, c3;
            if (!Range(rhs, out c0, out c3)) return false;
            c0 = Clamp(c0); c3 = Clamp(c3);
            for (int i = a; i <= b; i++)
            {
                double t = b == a ? 0 : (i - a) / (double)(b - a);
                map[i] = (byte)Clamp((int)Math.Round(c0 + (c3 - c0) * t));
            }
            return true;
        }

        private static int Clamp(int v) { return Math.Max(0, Math.Min(255, v)); }

        private static bool Range(string s, out int a, out int b)
        {
            a = b = 0;
            var p = s.Split(':');
            if (p.Length != 2) return false;
            return int.TryParse(p[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out a)
                && int.TryParse(p[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out b);
        }

        private static double[] Rgb(string s)
        {
            s = s.Trim();
            int o = s.IndexOf('['), c = s.IndexOf(']');
            if (o < 0 || c < o) return null;
            var p = s.Substring(o + 1, c - o - 1).Split(',');
            if (p.Length != 3) return null;
            var r = new double[3];
            for (int i = 0; i < 3; i++)
                if (!double.TryParse(p[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out r[i])) return null;
            return r;
        }

        private static byte Nearest(DoomPalette pal, Dictionary<int, byte> cache, double r, double g, double b)
        {
            int ri = Clamp((int)Math.Round(r)), gi = Clamp((int)Math.Round(g)), bi = Clamp((int)Math.Round(b));
            int key = (ri << 16) | (gi << 8) | bi;
            byte best;
            if (cache.TryGetValue(key, out best)) return best;
            long bestD = long.MaxValue;
            for (int i = 0; i < 256; i++)
            {
                int dr = pal.Rgb[i * 3] - ri, dg = pal.Rgb[i * 3 + 1] - gi, db = pal.Rgb[i * 3 + 2] - bi;
                long d = 3L * dr * dr + 4L * dg * dg + 2L * db * db;
                if (d < bestD) { bestD = d; best = (byte)i; }
            }
            cache[key] = best;
            return best;
        }

        /// <summary>A StencilColor value: "Black", "#rrggbb", or "rr gg bb" in hex. Null if unreadable.</summary>
        public static byte[] StencilColor(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim().Trim('"');
            switch (s.ToLowerInvariant())
            {
                case "black": return new byte[] { 0, 0, 0 };
                case "white": return new byte[] { 255, 255, 255 };
                case "red": return new byte[] { 255, 0, 0 };
                case "green": return new byte[] { 0, 255, 0 };
                case "blue": return new byte[] { 0, 0, 255 };
                case "gray": case "grey": return new byte[] { 128, 128, 128 };
            }
            if (s.StartsWith("#")) s = s.Substring(1);
            var parts = s.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1 && parts[0].Length == 6) parts = new[] { parts[0].Substring(0, 2), parts[0].Substring(2, 2), parts[0].Substring(4, 2) };
            if (parts.Length != 3) return null;
            var c = new byte[3];
            for (int i = 0; i < 3; i++)
            {
                int v;
                if (!int.TryParse(parts[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v)) return null;
                c[i] = (byte)Clamp(v);
            }
            return c;
        }
    }
}
