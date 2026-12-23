using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DoomLoader.Doom
{
    /// <summary>
    /// GZDoom's MODELDEF: actors drawn as 3D models (MD3 / MD2) instead of sprites for some of their frames. Brutal Doom
    /// uses it for blood pools and footprints, bullet holes and craters, guts, tracers, splash ripples and props.
    /// Each "FrameIndex SPRT F model frame" line ties one sprite frame of a class to a model frame, with the settings
    /// the block has so far (as GZDoom reads it).
    /// </summary>
    public sealed class ModelDefs
    {
        public sealed class Frame
        {
            public string Class, Sprite;
            public char SpriteFrame;
            public string[] Files = new string[4];   // pk3 paths per model index
            public string[] Skins = new string[4];
            public int[] Frames = { -1, -1, -1, -1 }; // model frame per index (-1: that model isn't drawn)
            public float XScale = 1, YScale = 1, ZScale = 1;
            public float XOffset, YOffset, ZOffset;
            public float AngleOffset, PitchOffset, RollOffset;
            public bool PitchFromMomentum, UseActorPitch, UseActorRoll, Rotating, IgnoreTranslation;
            public float RotationSpeed;

            public Frame Clone()
            {
                var f = (Frame)MemberwiseClone();
                f.Files = (string[])Files.Clone(); f.Skins = (string[])Skins.Clone(); f.Frames = (int[])Frames.Clone();
                return f;
            }
        }

        private readonly Dictionary<string, Frame> _frames = new Dictionary<string, Frame>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _classes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int Count { get { return _frames.Count; } }
        public IEnumerable<Frame> All { get { return _frames.Values; } }

        private static string Key(string cls, string sprite, char frame) { return cls + "|" + sprite + "|" + char.ToUpperInvariant(frame); }

        /// <summary>The model for this actor class at this sprite frame, or null (draw the sprite).</summary>
        public Frame Find(string cls, string sprite, char frame)
        {
            if (cls == null || !_classes.Contains(cls)) return null;
            Frame f;
            return _frames.TryGetValue(Key(cls, sprite, frame), out f) ? f : null;
        }

        public bool HasClass(string cls) { return cls != null && _classes.Contains(cls); }

        /// <summary>Every MODELDEF lump (pk3 files named modeldef.*), in load order.</summary>
        public static ModelDefs Load(WadFile wad, Action<string> warn)
        {
            var defs = new ModelDefs();
            foreach (var l in wad.Lumps)
                if (string.Equals(l.Name, "MODELDEF", StringComparison.OrdinalIgnoreCase))
                {
                    try { defs.Parse(Encoding.GetEncoding(28591).GetString(wad.Read(l))); }
                    catch (Exception ex) { if (warn != null) warn("MODELDEF: " + ex.Message); }
                }
            return defs;
        }

        public void Parse(string text)
        {
            var t = Tokens(text);
            int i = 0;
            while (i < t.Count)
            {
                if (!Is(t[i], "model") || i + 2 >= t.Count) { i++; continue; }
                string cls = t[i + 1];
                i += 2;
                if (t[i] != "{") continue;
                i++;
                var cur = new Frame { Class = cls };
                string path = "";
                var seen = new Dictionary<string, Frame>(StringComparer.OrdinalIgnoreCase); // this block's frames
                while (i < t.Count && t[i] != "}")
                {
                    string k = t[i].ToLowerInvariant();
                    i++;
                    switch (k)
                    {
                        case "path": path = Arg(t, ref i); break;
                        case "model": { int n = Int(Arg(t, ref i)); string f = Arg(t, ref i); if (n >= 0 && n < 4) cur.Files[n] = Join(path, f); break; }
                        case "skin": { int n = Int(Arg(t, ref i)); string f = Arg(t, ref i); if (n >= 0 && n < 4) cur.Skins[n] = Join(path, f); break; }
                        case "scale": cur.XScale = Flt(Arg(t, ref i)); cur.YScale = Flt(Arg(t, ref i)); cur.ZScale = Flt(Arg(t, ref i)); break;
                        case "offset": cur.XOffset = Flt(Arg(t, ref i)); cur.YOffset = Flt(Arg(t, ref i)); cur.ZOffset = Flt(Arg(t, ref i)); break;
                        case "zoffset": cur.ZOffset = Flt(Arg(t, ref i)); break;
                        case "angleoffset": cur.AngleOffset = Flt(Arg(t, ref i)); break;
                        case "pitchoffset": cur.PitchOffset = Flt(Arg(t, ref i)); break;
                        case "rolloffset": cur.RollOffset = Flt(Arg(t, ref i)); break;
                        case "rotation-speed": cur.RotationSpeed = Flt(Arg(t, ref i)); break;
                        case "rotation-vector": case "rotation-center": Arg(t, ref i); Arg(t, ref i); Arg(t, ref i); break;
                        case "pitchfrommomentum": cur.PitchFromMomentum = true; break;
                        case "useactorpitch": case "inheritactorpitch": cur.UseActorPitch = true; break;
                        case "useactorroll": case "inheritactorroll": cur.UseActorRoll = true; break;
                        case "rotating": cur.Rotating = true; break;
                        case "ignoretranslation": cur.IgnoreTranslation = true; break;
                        case "frameindex":
                        {
                            string spr = Arg(t, ref i), frames = Arg(t, ref i);
                            int n = Int(Arg(t, ref i)), mf = Int(Arg(t, ref i));
                            if (n < 0 || n >= 4 || spr.Length == 0) break;
                            foreach (char c in frames)
                            {
                                string key = Key(cls, spr.ToUpperInvariant(), c);
                                Frame f;
                                if (!seen.TryGetValue(key, out f))
                                {
                                    // A new sprite frame: the block's settings so far, drawing only this model index.
                                    f = cur.Clone();
                                    f.Sprite = spr.ToUpperInvariant(); f.SpriteFrame = char.ToUpperInvariant(c);
                                    for (int m = 0; m < 4; m++) f.Frames[m] = -1;
                                    seen[key] = f;
                                    _frames[key] = f; // a later definition replaces an earlier one
                                }
                                f.Frames[n] = mf;
                                f.Files[n] = cur.Files[n]; f.Skins[n] = cur.Skins[n];
                            }
                            _classes.Add(cls);
                            break;
                        }
                        case "frame": Arg(t, ref i); Arg(t, ref i); Arg(t, ref i); Arg(t, ref i); break; // by frame name: unused by the mods we play
                        case "surfaceskin": Arg(t, ref i); Arg(t, ref i); Arg(t, ref i); break;
                        default: break; // other flags
                    }
                }
                i++;
            }
        }

        private static string Join(string path, string file)
        {
            if (string.IsNullOrEmpty(file)) return null;
            if (string.IsNullOrEmpty(path)) return file;
            return path.TrimEnd('/', '\\') + "/" + file;
        }

        private static bool Is(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        private static string Arg(List<string> t, ref int i) { return i < t.Count && t[i] != "}" ? t[i++] : ""; }
        private static int Int(string s) { int v; return int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : -1; }
        private static float Flt(string s) { float v; return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0f; }

        /// <summary>Words, numbers, quoted strings and braces; // and /* */ comments skipped.</summary>
        private static List<string> Tokens(string s)
        {
            var t = new List<string>();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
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
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}' && s[i] != '"' && s[i] != ',') i++;
                t.Add(s.Substring(st, i - st));
            }
            return t;
        }
    }

    /// <summary>A loaded MD3 or MD2 model: its surfaces, with vertex positions per animation frame in model units
    /// (Quake axes: x forward, y left, z up; MD3's 1/64 scale already applied).</summary>
    public sealed class ModelMesh
    {
        public sealed class Surface
        {
            public string Name;
            public float[] Uv;          // 2 per vertex (s, t; t = 0 at the top of the skin)
            public int[] Tris;          // 3 per triangle
            public float[][] Positions; // per frame: 3 per vertex
        }

        public int NumFrames;
        public readonly List<Surface> Surfaces = new List<Surface>();

        public static ModelMesh Load(byte[] d)
        {
            if (d == null || d.Length < 16) return null;
            try
            {
                if (d[0] == 'I' && d[1] == 'D' && d[2] == 'P' && d[3] == '3') return Md3(d);
                if (d[0] == 'I' && d[1] == 'D' && d[2] == 'P' && d[3] == '2') return Md2(d);
            }
            catch (Exception) { } // truncated or corrupt: the sprite is drawn instead
            return null;
        }

        private static int I32(byte[] d, int o) { return BitConverter.ToInt32(d, o); }

        private static ModelMesh Md3(byte[] d)
        {
            var m = new ModelMesh();
            m.NumFrames = I32(d, 76);
            int numSurf = I32(d, 84), ofsSurf = I32(d, 100);
            int o = ofsSurf;
            for (int s = 0; s < numSurf && o + 108 <= d.Length; s++)
            {
                // Surface header: ident, name[64], flags, frames, shaders, verts, triangles, then the offsets.
                int nFrames = I32(d, o + 72), nVerts = I32(d, o + 80), nTris = I32(d, o + 84);
                int ofsTris = I32(d, o + 88), ofsSt = I32(d, o + 96), ofsXyz = I32(d, o + 100), ofsEnd = I32(d, o + 104);
                if (nFrames < 0 || nVerts < 0 || nTris < 0 || nVerts > 100000 || nTris > 200000 || nFrames > 10000) return null;
                var surf = new Surface { Name = Encoding.ASCII.GetString(d, o + 4, 64).TrimEnd('\0'), Uv = new float[nVerts * 2], Tris = new int[nTris * 3], Positions = new float[nFrames][] };
                for (int i = 0; i < nTris * 3; i++) surf.Tris[i] = I32(d, o + ofsTris + i * 4);
                for (int i = 0; i < nVerts * 2; i++) surf.Uv[i] = BitConverter.ToSingle(d, o + ofsSt + i * 4);
                for (int f = 0; f < nFrames; f++)
                {
                    var p = new float[nVerts * 3];
                    int b = o + ofsXyz + f * nVerts * 8;
                    for (int v = 0; v < nVerts; v++)
                    {
                        p[v * 3] = BitConverter.ToInt16(d, b + v * 8) / 64f;
                        p[v * 3 + 1] = BitConverter.ToInt16(d, b + v * 8 + 2) / 64f;
                        p[v * 3 + 2] = BitConverter.ToInt16(d, b + v * 8 + 4) / 64f;
                    }
                    surf.Positions[f] = p;
                }
                m.Surfaces.Add(surf);
                if (ofsEnd <= 0) break;
                o += ofsEnd;
            }
            if (m.NumFrames <= 0 && m.Surfaces.Count > 0) m.NumFrames = m.Surfaces[0].Positions.Length;
            return m;
        }

        private static ModelMesh Md2(byte[] d)
        {
            int skinW = I32(d, 8), skinH = I32(d, 12), frameSize = I32(d, 16);
            int nXyz = I32(d, 24), nSt = I32(d, 28), nTris = I32(d, 32), nFrames = I32(d, 40);
            int ofsSt = I32(d, 48), ofsTris = I32(d, 52), ofsFrames = I32(d, 56);
            if (skinW <= 0) skinW = 1; if (skinH <= 0) skinH = 1;
            // MD2 triangles index positions and texture coordinates separately: one vertex per (position, uv) pair.
            var map = new Dictionary<long, int>();
            var verts = new List<int>(); var uvs = new List<float>();
            var tris = new int[nTris * 3];
            for (int t = 0; t < nTris; t++)
            {
                int b = ofsTris + t * 12;
                for (int k = 0; k < 3; k++)
                {
                    int xi = BitConverter.ToUInt16(d, b + k * 2), si = BitConverter.ToUInt16(d, b + 6 + k * 2);
                    long key = ((long)xi << 32) | (uint)si;
                    int idx;
                    if (!map.TryGetValue(key, out idx))
                    {
                        idx = verts.Count; map[key] = idx; verts.Add(xi);
                        int sb = ofsSt + si * 4;
                        uvs.Add(BitConverter.ToInt16(d, sb) / (float)skinW);
                        uvs.Add(BitConverter.ToInt16(d, sb + 2) / (float)skinH);
                    }
                    tris[t * 3 + k] = idx;
                }
            }
            var surf = new Surface { Name = "md2", Uv = uvs.ToArray(), Tris = tris, Positions = new float[nFrames][] };
            for (int f = 0; f < nFrames; f++)
            {
                int b = ofsFrames + f * frameSize;
                float sx = BitConverter.ToSingle(d, b), sy = BitConverter.ToSingle(d, b + 4), sz = BitConverter.ToSingle(d, b + 8);
                float tx = BitConverter.ToSingle(d, b + 12), ty = BitConverter.ToSingle(d, b + 16), tz = BitConverter.ToSingle(d, b + 20);
                var p = new float[verts.Count * 3];
                for (int v = 0; v < verts.Count; v++)
                {
                    int vb = b + 40 + verts[v] * 4;
                    if (vb + 3 > d.Length) break;
                    p[v * 3] = d[vb] * sx + tx; p[v * 3 + 1] = d[vb + 1] * sy + ty; p[v * 3 + 2] = d[vb + 2] * sz + tz;
                }
                surf.Positions[f] = p;
            }
            var m = new ModelMesh { NumFrames = nFrames };
            m.Surfaces.Add(surf);
            return m;
        }
    }

    /// <summary>Truevision TGA (uncompressed or RLE; 24/32-bit colour or 8-bit grey) as RGBA, top row first.</summary>
    public static class Tga
    {
        public static byte[] Decode(byte[] d, out int w, out int h)
        {
            w = h = 0;
            if (d == null || d.Length < 18) return null;
            int idLen = d[0], cmType = d[1], type = d[2];
            int cmLen = BitConverter.ToUInt16(d, 5), cmBits = d[7];
            w = BitConverter.ToUInt16(d, 12); h = BitConverter.ToUInt16(d, 14);
            int bpp = d[16], desc = d[17];
            bool rle = type >= 9;
            int baseType = rle ? type - 8 : type;
            if (w <= 0 || h <= 0 || (baseType != 2 && baseType != 3) || cmType != 0) return null;
            int bytes = bpp / 8;
            if (bytes < 1 || bytes > 4) return null;
            int o = 18 + idLen + cmLen * ((cmBits + 7) / 8);
            var px = new byte[w * h * 4];
            int n = 0, total = w * h;
            while (n < total && o < d.Length)
            {
                int count = 1; bool packet = false;
                if (rle) { int hdr = d[o++]; count = (hdr & 0x7F) + 1; packet = (hdr & 0x80) != 0; }
                for (int k = 0; k < count && n < total; k++)
                {
                    if (!packet || k == 0)
                    {
                        if (o + bytes > d.Length) { o = d.Length; break; }
                    }
                    int src = o;
                    byte b, g, r, a;
                    if (bytes == 1) { b = g = r = d[src]; a = 255; }
                    else { b = d[src]; g = d[src + 1]; r = d[src + 2]; a = bytes == 4 ? d[src + 3] : (byte)255; }
                    if (!packet || k == count - 1) o += bytes;
                    if (!rle) { } // one pixel per iteration
                    int x = n % w, y = n / w;
                    int row = (desc & 0x20) != 0 ? y : h - 1 - y; // bottom-up unless the origin is top-left
                    int dst = (row * w + x) * 4;
                    px[dst] = r; px[dst + 1] = g; px[dst + 2] = b; px[dst + 3] = a;
                    n++;
                }
            }
            return px;
        }
    }
}
