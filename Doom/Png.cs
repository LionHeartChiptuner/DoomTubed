using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace DoomLoader.Doom
{
    /// <summary>
    /// PNG pictures, as ZDoom mods use them for sprites, textures and graphics. They're matched to the Doom palette
    /// (the level renderer lights everything through COLORMAP, so every picture is paletted), mostly transparent
    /// pixels become holes, and a grAb chunk gives the sprite offsets.
    /// </summary>
    public static class Png
    {
        public static bool IsPng(byte[] d)
        {
            return d != null && d.Length >= 8 && d[0] == 0x89 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G';
        }

        /// <summary>Decodes to RGBA (top row first). Null if it isn't a PNG this decoder handles.</summary>
        public static byte[] DecodeRgba(byte[] d, out int width, out int height, out int left, out int top, out bool hasOffsets)
        {
            width = height = left = top = 0; hasOffsets = false;
            if (!IsPng(d)) return null;
            int p = 8, depth = 0, color = 0, interlace = 0;
            byte[] plte = null, trns = null;
            var idat = new MemoryStream();
            while (p + 8 <= d.Length)
            {
                int len = BE(d, p);
                string type = System.Text.Encoding.ASCII.GetString(d, p + 4, 4);
                int c = p + 8;
                if (len < 0 || c + len > d.Length) break;
                switch (type)
                {
                    case "IHDR":
                        if (len < 13) return null;
                        width = BE(d, c); height = BE(d, c + 4); depth = d[c + 8]; color = d[c + 9]; interlace = d[c + 12];
                        break;
                    case "PLTE": plte = Slice(d, c, len); break;
                    case "tRNS": trns = Slice(d, c, len); break;
                    case "grAb": if (len >= 8) { left = BE(d, c); top = BE(d, c + 4); hasOffsets = true; } break;
                    case "IDAT": idat.Write(d, c, len); break;
                }
                if (type == "IEND") break;
                p = c + len + 4;
            }
            if (width <= 0 || height <= 0 || width > 8192 || height > 8192 || (long)width * height > Limits.ImagePixels) return null;
            int channels;
            switch (color) { case 0: channels = 1; break; case 2: channels = 3; break; case 3: channels = 1; break; case 4: channels = 2; break; case 6: channels = 4; break; default: return null; }
            if (color == 3 && plte == null) return null;
            if (depth != 8 && (depth != 16 || color == 3) && !((depth == 1 || depth == 2 || depth == 4) && (color == 0 || color == 3))) return null;

            // What the picture needs, a filter byte for each row: no more than that is unpacked.
            long need = 0;
            for (int pass = 0; pass < (interlace == 0 ? 1 : 7); pass++)
            {
                int pw = interlace == 0 ? width : (width - PassX[pass] + StepX[pass] - 1) / StepX[pass], ph = interlace == 0 ? height : (height - PassY[pass] + StepY[pass] - 1) / StepY[pass];
                if (pw > 0 && ph > 0) need += ph * (1 + ((long)pw * channels * depth + 7) / 8);
            }
            if (need > int.MaxValue / 2) return null;

            byte[] raw;
            var z = idat.ToArray();
            if (z.Length < 2) return null;
            using (var ds = new DeflateStream(new MemoryStream(z, 2, z.Length - 2), CompressionMode.Decompress)) // skip the zlib header
            using (var ms = new MemoryStream())
            {
                var buf = new byte[65536];
                int n;
                while (ms.Length < need && (n = ds.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                raw = ms.ToArray();
            }
            if (raw.Length < need) return null;

            int bitsPerPixel = channels * depth;
            int bpp = Math.Max(1, bitsPerPixel / 8); // filter step in bytes
            var rgba = new byte[width * height * 4];
            int w = width;
            if (interlace == 0)
            {
                if (!Unfilter(raw, 0, width, height, bitsPerPixel, bpp, (x, y, row, rp) => Put(rgba, w, x, y, row, rp, color, depth, plte, trns))) return null;
            }
            else
            {
                // Adam7: seven passes over a sparse grid.
                int[] sx = PassX, sy = PassY, dx = StepX, dy = StepY;
                int pos = 0;
                for (int pass = 0; pass < 7; pass++)
                {
                    int pw = (width - sx[pass] + dx[pass] - 1) / dx[pass], ph = (height - sy[pass] + dy[pass] - 1) / dy[pass];
                    if (pw <= 0 || ph <= 0) continue;
                    int a = pass;
                    if (!Unfilter(raw, pos, pw, ph, bitsPerPixel, bpp, (x, y, row, rp) => Put(rgba, w, sx[a] + x * dx[a], sy[a] + y * dy[a], row, rp, color, depth, plte, trns))) return null;
                    pos += ph * (1 + (pw * bitsPerPixel + 7) / 8);
                }
            }
            return rgba;
        }

        private static readonly int[] PassX = { 0, 4, 0, 2, 0, 1, 0 }, PassY = { 0, 0, 4, 0, 2, 0, 1 }, StepX = { 8, 8, 4, 4, 2, 2, 1 }, StepY = { 8, 8, 8, 4, 4, 2, 2 };

        private delegate void Pixel(int x, int y, byte[] row, int bitPos);

        private static bool Unfilter(byte[] raw, int pos, int w, int h, int bitsPerPixel, int bpp, Pixel put)
        {
            int stride = (w * bitsPerPixel + 7) / 8;
            var prev = new byte[stride];
            var cur = new byte[stride];
            for (int y = 0; y < h; y++)
            {
                if (pos + 1 + stride > raw.Length) return false;
                int f = raw[pos++];
                for (int i = 0; i < stride; i++)
                {
                    int x = raw[pos + i];
                    int a = i >= bpp ? cur[i - bpp] : 0, b = prev[i], c = i >= bpp ? prev[i - bpp] : 0;
                    switch (f)
                    {
                        case 1: x += a; break;
                        case 2: x += b; break;
                        case 3: x += (a + b) >> 1; break;
                        case 4:
                            int pp = a + b - c, pa = Math.Abs(pp - a), pb = Math.Abs(pp - b), pc = Math.Abs(pp - c);
                            x += pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
                            break;
                    }
                    cur[i] = (byte)x;
                }
                pos += stride;
                for (int x = 0; x < w; x++) put(x, y, cur, x * bitsPerPixel);
                var t = prev; prev = cur; cur = t;
            }
            return true;
        }

        private static void Put(byte[] rgba, int width, int x, int y, byte[] row, int bit, int color, int depth, byte[] plte, byte[] trns)
        {
            int o = (y * width + x) * 4;
            int i = bit >> 3;
            byte r, g, b, a = 255;
            if (depth < 8)
            {
                int v = (row[i] >> (8 - depth - (bit & 7))) & ((1 << depth) - 1);
                if (color == 3) { Pal(plte, trns, v, out r, out g, out b, out a); }
                else
                {
                    r = g = b = (byte)(v * 255 / ((1 << depth) - 1));
                    if (trns != null && trns.Length >= 2 && ((trns[0] << 8) | trns[1]) == v) a = 0;
                }
            }
            else
            {
                int s = depth / 8; // bytes per sample; 16-bit samples use their high byte
                switch (color)
                {
                    case 0:
                        r = g = b = row[i];
                        if (trns != null && trns.Length >= 2 && ((trns[0] << 8) | trns[1]) == (s == 2 ? (row[i] << 8) | row[i + 1] : row[i])) a = 0;
                        break;
                    case 2:
                        r = row[i]; g = row[i + s]; b = row[i + 2 * s];
                        if (trns != null && trns.Length >= 6 && trns[1] == r && trns[3] == g && trns[5] == b && s == 1) a = 0;
                        break;
                    case 3: Pal(plte, trns, row[i], out r, out g, out b, out a); break;
                    case 4: r = g = b = row[i]; a = row[i + s]; break;
                    default: r = row[i]; g = row[i + s]; b = row[i + 2 * s]; a = row[i + 3 * s]; break;
                }
            }
            rgba[o] = r; rgba[o + 1] = g; rgba[o + 2] = b; rgba[o + 3] = a;
        }

        private static void Pal(byte[] plte, byte[] trns, int v, out byte r, out byte g, out byte b, out byte a)
        {
            if (v * 3 + 2 >= plte.Length) { r = g = b = 0; a = 0; return; }
            r = plte[v * 3]; g = plte[v * 3 + 1]; b = plte[v * 3 + 2];
            a = trns != null && v < trns.Length ? trns[v] : (byte)255;
        }

        /// <summary>A PNG as a Doom picture: matched to the palette, alpha under 50% transparent.</summary>
        public static IndexedImage ToIndexed(byte[] d, DoomPalette pal)
        {
            int w, h, left, top; bool offs;
            byte[] rgba;
            try { rgba = DecodeRgba(d, out w, out h, out left, out top, out offs); }
            catch (Exception) { return null; }
            if (rgba == null || pal == null) return null;
            var img = new IndexedImage(w, h) { LeftOffset = left, TopOffset = top, Rgba = rgba };
            var cache = Cache(pal);
            int soft = 0, solid = 0;
            for (int i = 0, o = 0; i < img.Pixels.Length; i++, o += 4)
            {
                byte a = rgba[o + 3];
                if (a >= 8 && a <= 247) soft++;
                if (a < 128) { img.HasTransparency = true; continue; }
                solid++;
                img.Pixels[i] = Nearest(pal, cache, rgba[o], rgba[o + 1], rgba[o + 2]);
            }
            // Soft if a good share of the picture is partly see-through (not just anti-aliased edges on a solid sprite).
            img.SoftAlpha = soft > 0 && soft * 4 > solid;
            return img;
        }

        private static DoomPalette _cachePal;
        private static Dictionary<int, short> _cache;

        private static Dictionary<int, short> Cache(DoomPalette pal)
        {
            if (_cachePal != pal) { _cachePal = pal; _cache = new Dictionary<int, short>(); }
            return _cache;
        }

        private static short Nearest(DoomPalette pal, Dictionary<int, short> cache, int r, int g, int b)
        {
            int key = (r << 16) | (g << 8) | b;
            short best;
            if (cache.TryGetValue(key, out best)) return best;
            int bestD = int.MaxValue;
            var p = pal.Rgb;
            for (int i = 0; i < 256; i++)
            {
                int dr = p[i * 3] - r, dg = p[i * 3 + 1] - g, db = p[i * 3 + 2] - b;
                // Weighted towards green, as the eye is.
                int dist = dr * dr * 3 + dg * dg * 4 + db * db * 2;
                if (dist < bestD) { bestD = dist; best = (short)i; if (dist == 0) break; }
            }
            cache[key] = best;
            return best;
        }

        private static int BE(byte[] d, int o) { return (d[o] << 24) | (d[o + 1] << 16) | (d[o + 2] << 8) | d[o + 3]; }
        private static byte[] Slice(byte[] d, int o, int n) { var b = new byte[n]; Buffer.BlockCopy(d, o, b, 0, n); return b; }
    }
}
