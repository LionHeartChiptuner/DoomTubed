using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>
    /// A paletted image. Pixels are palette indices, row-major starting at the TOP row
    /// (Doom convention); -1 means transparent.
    /// </summary>
    public sealed class IndexedImage
    {
        public readonly int Width, Height;
        public int LeftOffset, TopOffset;
        public readonly short[] Pixels;
        public bool HasTransparency;
        /// <summary>True-colour source (RGBA, top row first) for PNG pictures. GZDoom draws these in full colour, so
        /// they're expanded from here; <see cref="Pixels"/> (palette-matched) is only used for translations.</summary>
        public byte[] Rgba;
        /// <summary>The PNG has real partial transparency (soft edges, smoke, glows): draw it blended, not cut out.</summary>
        public bool SoftAlpha;

        public IndexedImage(int w, int h)
        {
            Width = w; Height = h;
            Pixels = new short[w * h];
            for (int i = 0; i < Pixels.Length; i++) Pixels[i] = -1;
        }

        /// <summary>Expand to RGBA32 using the palette and a colormap (0 = full bright ... 31 = darkest).
        /// Output rows are BOTTOM-first, ready for Unity's Texture2D.SetPixels32.</summary>
        public byte[] ToRgbaBottomUp(DoomPalette pal, int colormap)
        {
            if (Rgba != null && Rgba.Length >= Width * Height * 4) return TrueColorBottomUp(pal, colormap);
            var rgba = new byte[Width * Height * 4];
            byte[] cm = pal.Colormap(colormap);
            for (int y = 0; y < Height; y++)
            {
                int src = y * Width;
                int dst = (Height - 1 - y) * Width * 4;
                for (int x = 0; x < Width; x++, dst += 4)
                {
                    int p = Pixels[src + x];
                    if (p < 0) continue; // alpha stays 0
                    int c = cm[p] * 3;
                    rgba[dst] = pal.Rgb[c];
                    rgba[dst + 1] = pal.Rgb[c + 1];
                    rgba[dst + 2] = pal.Rgb[c + 2];
                    rgba[dst + 3] = 255;
                }
            }
            return rgba;
        }

        /// <summary>The true-colour picture under a colormap: Doom's light level as a brightness factor (how GZDoom
        /// lights true-colour textures); the invulnerability map (32) as inverted greyscale.</summary>
        private byte[] TrueColorBottomUp(DoomPalette pal, int colormap)
        {
            var o = new byte[Width * Height * 4];
            float f = pal.LightFactor(colormap);
            bool invert = colormap >= 32;
            for (int y = 0; y < Height; y++)
            {
                int src = y * Width * 4;
                int dst = (Height - 1 - y) * Width * 4;
                for (int x = 0; x < Width; x++, src += 4, dst += 4)
                {
                    byte a = Rgba[src + 3];
                    if (a == 0) continue;
                    int r = Rgba[src], g = Rgba[src + 1], b = Rgba[src + 2];
                    if (invert)
                    {
                        int l = 255 - (r * 30 + g * 59 + b * 11) / 100;
                        r = g = b = l;
                    }
                    else if (f < 0.999f) { r = (int)(r * f); g = (int)(g * f); b = (int)(b * f); }
                    o[dst] = (byte)r; o[dst + 1] = (byte)g; o[dst + 2] = (byte)b; o[dst + 3] = a;
                }
            }
            return o;
        }
    }

    public sealed class DoomPalette
    {
        public readonly byte[] Rgb = new byte[768];
        private readonly byte[] _colormaps; // 34 maps * 256

        /// <summary>The palette last loaded; PNG pictures are matched to it.</summary>
        public static DoomPalette Current;

        public DoomPalette(WadFile wad)
        {
            Current = this;
            var pal = wad.Read("PLAYPAL");
            if (pal == null || pal.Length < 768) throw new InvalidOperationException("PLAYPAL missing");
            Buffer.BlockCopy(pal, 0, Rgb, 0, 768);
            _colormaps = wad.Read("COLORMAP");
            if (_colormaps == null || _colormaps.Length < 256 * 32)
            {
                // Fallback: identity maps.
                _colormaps = new byte[256 * 34];
                for (int m = 0; m < 34; m++) for (int i = 0; i < 256; i++) _colormaps[m * 256 + i] = (byte)i;
            }
        }

        private float[] _lightFactors;

        /// <summary>How much colormap <paramref name="index"/> darkens, as a single factor (0..1): the brightness of
        /// the mapped palette over the original, so true-colour pictures dim like paletted ones.</summary>
        public float LightFactor(int index)
        {
            if (_lightFactors == null)
            {
                int maps = Math.Min(32, _colormaps.Length / 256);
                _lightFactors = new float[32];
                for (int m = 0; m < 32; m++)
                {
                    if (m >= maps) { _lightFactors[m] = 1f - m / 32f; continue; }
                    double orig = 0, mapped = 0;
                    for (int i = 0; i < 256; i++)
                    {
                        int c = _colormaps[m * 256 + i];
                        orig += Rgb[i * 3] + Rgb[i * 3 + 1] + Rgb[i * 3 + 2];
                        mapped += Rgb[c * 3] + Rgb[c * 3 + 1] + Rgb[c * 3 + 2];
                    }
                    _lightFactors[m] = orig > 0 ? (float)Math.Min(1.0, mapped / orig) : 1f;
                }
            }
            if (index < 0) index = 0;
            return index >= 32 ? 1f : _lightFactors[index];
        }

        public byte[] Colormap(int index)
        {
            if (index < 0) index = 0;
            int max = _colormaps.Length / 256 - 1;
            if (index > max) index = max;
            var map = new byte[256];
            Buffer.BlockCopy(_colormaps, index * 256, map, 0, 256);
            return map;
        }

        /// <summary>
        /// Map a sector light level (0..255) to a colormap index, approximating what Doom shows at a
        /// moderate viewing distance (Doom also darkens with distance; we bake a single value).
        /// </summary>
        public static int LightToColormap(int light, int brightnessBoost)
        {
            int lightnum = Math.Max(0, Math.Min(15, light >> 4));
            int startmap = (15 - lightnum) * 4; // Doom's startmap for that light level
            int cm = startmap - brightnessBoost;
            return Math.Max(0, Math.Min(31, cm));
        }
    }

    /// <summary>Loads and caches wall textures (TEXTURE1/2 + PNAMES patches) and flats.</summary>
    public sealed class DoomTextures
    {
        private readonly WadFile _wad;
        private readonly Dictionary<string, IndexedImage> _walls = new Dictionary<string, IndexedImage>();
        private readonly Dictionary<string, IndexedImage> _flats = new Dictionary<string, IndexedImage>();
        private readonly Dictionary<string, byte[]> _wallDefs = new Dictionary<string, byte[]>(); // raw maptexture_t records
        private readonly Dictionary<string, Lump> _flatLumps = new Dictionary<string, Lump>();
        private readonly List<string> _pnames = new List<string>();
        private readonly Dictionary<string, IndexedImage> _patchCache = new Dictionary<string, IndexedImage>();
        private readonly Dictionary<string, Lump> _patchLumps = new Dictionary<string, Lump>();
        private readonly Dictionary<string, Lump> _txLumps = new Dictionary<string, Lump>();  // pk3 textures/ (and TX_START)
        private readonly Dictionary<string, int> _wallDefFrom = new Dictionary<string, int>(); // lump index of the TEXTUREx that defined it
        private readonly List<string> _wallOrder = new List<string>();   // texture numbers, as Doom counts them
        private readonly List<string> _flatOrder = new List<string>();   // flat numbers (lump order between F_START/F_END)
        private TextureAnimations _anims;

        public DoomTextures(WadFile wad)
        {
            _wad = wad;

            var pn = wad.Read("PNAMES");
            if (pn != null && pn.Length >= 4)
            {
                int n = Math.Min(BitConverter.ToInt32(pn, 0), (pn.Length - 4) / 8);
                for (int i = 0; i < n; i++) _pnames.Add(WadFile.ReadName(pn, 4 + i * 8));
            }

            // Patches may live anywhere; prefer ones between P_START/P_END, else any lump by name.
            foreach (var l in wad.Between("P_START", "P_END")) _patchLumps[l.Name] = l;

            foreach (var texLump in new[] { "TEXTURE1", "TEXTURE2" })
            {
                var tl = wad.Find(texLump);
                var t = tl == null ? null : wad.Read(tl);
                if (t == null || t.Length < 4) continue;
                int count = Math.Min(BitConverter.ToInt32(t, 0), (t.Length - 4) / 4);
                for (int i = 0; i < count; i++)
                {
                    int off = BitConverter.ToInt32(t, 4 + i * 4);
                    if (off < 0 || off + 22L > t.Length) continue;
                    int patchCount = Math.Max(0, Math.Min(BitConverter.ToInt16(t, off + 20), (t.Length - off - 22) / 10));
                    int len = 22 + patchCount * 10;
                    var rec = new byte[len];
                    Buffer.BlockCopy(t, off, rec, 0, Math.Min(len, t.Length - off));
                    string name = WadFile.ReadName(rec, 0);
                    if (!_wallDefs.ContainsKey(name)) { _wallDefs[name] = rec; _wallOrder.Add(name); _wallDefFrom[name] = tl.Index; } // first definition wins (TEXTURE1 before TEXTURE2)
                }
            }

            foreach (var l in wad.Between("F_START", "F_END")) { _flatLumps[l.Name] = l; _flatOrder.Add(l.Name); }
            // ZDoom's standalone textures: usable as walls or flats, and they replace a TEXTUREx / flat of the same
            // name from an earlier file.
            foreach (var l in wad.Between("TX_START", "TX_END")) _txLumps[l.Name] = l;
        }

        /// <summary>The newer standalone texture for <paramref name="name"/>, if it outranks a definition at lump
        /// <paramref name="from"/> (-1: there's none).</summary>
        private Lump Standalone(string name, int from)
        {
            Lump l;
            return _txLumps.TryGetValue(name, out l) && l.Index > from ? l : null;
        }

        /// <summary>A Doom picture or PNG.</summary>
        private IndexedImage DecodeLump(Lump l)
        {
            var d = _wad.Read(l);
            return DecodePicture(d);
        }

        /// <summary>Wall textures in texture-number order (TEXTURE1 then TEXTURE2).</summary>
        public IList<string> WallOrder { get { return _wallOrder; } }
        /// <summary>Flats in lump order; a name can repeat when a PWAD replaces it (Doom uses the last one).</summary>
        public IList<string> FlatOrder { get { return _flatOrder; } }

        /// <summary>Animated wall textures and flats (ANIMATED lump, else Doom's built-in list).</summary>
        public TextureAnimations Animations { get { return _anims ?? (_anims = new TextureAnimations(_wad, this)); } }

        public IEnumerable<string> WallTextureNames { get { return _wallDefs.Keys; } }

        public static bool IsNone(string name) { return string.IsNullOrEmpty(name) || name == "-"; }

        public IndexedImage GetWall(string name)
        {
            if (IsNone(name)) return null;
            IndexedImage img;
            if (_walls.TryGetValue(name, out img)) return img;
            byte[] rec;
            int from;
            var tx = Standalone(name, _wallDefFrom.TryGetValue(name, out from) ? from : -1);
            if (tx != null) img = DecodeLump(tx);
            if (img == null && _wallDefs.TryGetValue(name, out rec)) img = Compose(rec);
            _walls[name] = img; // caches null for missing
            return img;
        }

        public IndexedImage GetFlat(string name)
        {
            if (IsNone(name)) return null;
            IndexedImage img;
            if (_flats.TryGetValue(name, out img)) return img;
            Lump l;
            bool have = _flatLumps.TryGetValue(name, out l);
            var tx = Standalone(name, have ? l.Index : -1);
            if (tx != null) img = DecodeLump(tx);
            if (img == null && have)
            {
                var d = _wad.Read(l);
                if (Png.IsPng(d)) img = Png.ToIndexed(d, DoomPalette.Current);
                else if (d.Length >= 4096)
                {
                    img = new IndexedImage(64, 64);
                    for (int i = 0; i < 4096; i++) img.Pixels[i] = d[i];
                }
            }
            _flats[name] = img;
            return img;
        }

        private IndexedImage Compose(byte[] rec)
        {
            int width = BitConverter.ToInt16(rec, 12);
            int height = BitConverter.ToInt16(rec, 14);
            int patchCount = Math.Min(BitConverter.ToInt16(rec, 20), (rec.Length - 22) / 10);
            if (width <= 0 || height <= 0 || (long)width * height > Limits.ImagePixels) return null;
            long budget = 64L * width * height + (1 << 20); // pixels drawn: patches cover a texture a few times at most
            var img = new IndexedImage(width, height);
            for (int p = 0; p < patchCount; p++)
            {
                int o = 22 + p * 10;
                int ox = BitConverter.ToInt16(rec, o);
                int oy = BitConverter.ToInt16(rec, o + 2);
                int pi = BitConverter.ToInt16(rec, o + 4);
                if (pi < 0 || pi >= _pnames.Count) continue;
                var patch = GetPatch(_pnames[pi]);
                if (patch == null) continue;
                long area = Math.Max(0L, Math.Min(width, (long)ox + patch.Width) - Math.Max(0, ox)) * Math.Max(0L, Math.Min(height, (long)oy + patch.Height) - Math.Max(0, oy));
                if (area == 0) continue;
                if ((budget -= area) < 0) break;
                Blit(patch, img, ox, oy);
            }
            for (int i = 0; i < img.Pixels.Length; i++)
                if (img.Pixels[i] < 0) { img.HasTransparency = true; break; }
            return img;
        }

        private static void Blit(IndexedImage src, IndexedImage dst, int ox, int oy)
        {
            int x0 = Math.Max(0, -ox), x1 = Math.Min(src.Width, dst.Width - ox), y1 = Math.Min(src.Height, dst.Height - oy);
            for (int y = Math.Max(0, -oy); y < y1; y++)
            {
                int dy = oy + y;
                for (int x = x0; x < x1; x++)
                {
                    int dx = ox + x;
                    short p = src.Pixels[y * src.Width + x];
                    if (p >= 0) dst.Pixels[dy * dst.Width + dx] = p;
                }
            }
        }

        public IndexedImage GetPatch(string name)
        {
            IndexedImage img;
            if (_patchCache.TryGetValue(name, out img)) return img;
            Lump l;
            if (!_patchLumps.TryGetValue(name, out l)) l = _wad.Find(name);
            img = l == null ? null : DecodePicture(_wad.Read(l));
            _patchCache[name] = img;
            return img;
        }

        /// <summary>Decode a Doom "picture" (column/post format) used for patches and sprites.</summary>
        public static IndexedImage DecodePicture(byte[] d)
        {
            if (d == null || d.Length < 8) return null;
            if (Png.IsPng(d)) return Png.ToIndexed(d, DoomPalette.Current);
            int w = BitConverter.ToInt16(d, 0), h = BitConverter.ToInt16(d, 2);
            if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || d.Length < 8 + w * 4) return null;
            var img = new IndexedImage(w, h)
            {
                LeftOffset = BitConverter.ToInt16(d, 4),
                TopOffset = BitConverter.ToInt16(d, 6)
            };
            long budget = 16L * w * h + (1 << 20); // pixels and posts read: columns may share data, but not without end
            for (int x = 0; x < w; x++)
            {
                int p = BitConverter.ToInt32(d, 8 + x * 4);
                int top = -1;
                while (p >= 0 && p + 1 < d.Length && d[p] != 0xFF)
                {
                    if ((budget -= d[p + 1] + 1) < 0) break;
                    int delta = d[p];
                    // DeePsea tall-patch extension: a delta <= previous top is relative.
                    top = delta <= top ? top + delta : delta;
                    int len = d[p + 1];
                    int src = p + 3;
                    for (int i = 0; i < len && src + i < d.Length; i++)
                    {
                        int y = top + i;
                        if (y >= 0 && y < h) img.Pixels[y * w + x] = d[src + i];
                    }
                    p += len + 4;
                }
            }
            for (int i = 0; i < img.Pixels.Length; i++)
                if (img.Pixels[i] < 0) { img.HasTransparency = true; break; }
            return img;
        }
    }
}
