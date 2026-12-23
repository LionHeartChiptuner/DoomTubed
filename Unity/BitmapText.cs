using System;
using System.Collections.Generic;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>A bitmap font: Doom's HUD font from the WAD (<see cref="WadFont"/>). Ported from DLH3VR.</summary>
    public sealed class BitmapFontData
    {
        public struct Glyph { public int X, Y, W; public float Advance; }

        public Texture2D Atlas;
        public Material Material;
        public float Ascent, Descent, LineSpacing;
        public int Pad, CellH;
        public readonly Dictionary<char, Glyph> Glyphs = new Dictionary<char, Glyph>();

        public bool TryGet(char c, out Glyph g)
        {
            if (Glyphs.TryGetValue(c, out g)) return true;
            if (Glyphs.TryGetValue(char.ToUpperInvariant(c), out g)) return true;
            return Glyphs.TryGetValue('?', out g);
        }
    }

    /// <summary>
    /// Draws text from a <see cref="BitmapFontData"/> as a quad mesh (readable from the -Z side, like TextMesh),
    /// with an exact line height in meters. Multi-line, left-aligned lines, block centred on the transform.
    /// </summary>
    public sealed class BitmapText : MonoBehaviour
    {
        public BitmapFontData Font;
        public float LineHeight = 0.012f; // meters per line
        public float MaxWidth;            // > 0: shrink the whole block to fit this width (meters)
        public Color Color = Color.white;
        /// <summary>Shifts the whole block (meters, in the text's plane).</summary>
        public Vector2 Offset;

        private Mesh _mesh;
        private MeshRenderer _mr;
        private string _text = "";

        public void Set(string text) { _text = text ?? ""; Rebuild(); }
        public void SetColor(Color c) { if (c == Color) return; Color = c; Rebuild(); }

        private struct Piece { public char Ch; }

        private static List<Piece> Parse(string line)
        {
            var r = new List<Piece>();
            foreach (var c in line) r.Add(new Piece { Ch = c });
            return r;
        }

        private float Advance(Piece p)
        {
            BitmapFontData.Glyph g;
            return Font.TryGet(p.Ch, out g) ? g.Advance : 0f;
        }

        private void Rebuild()
        {
            if (Font == null) return;
            if (_mesh == null)
            {
                _mesh = new Mesh { name = "BitmapText" };
                var mf = gameObject.GetComponent<MeshFilter>() ?? gameObject.AddComponent<MeshFilter>();
                mf.sharedMesh = _mesh;
                _mr = gameObject.GetComponent<MeshRenderer>() ?? gameObject.AddComponent<MeshRenderer>();
                _mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                _mr.receiveShadows = false;
            }
            _mr.sharedMaterial = Font.Material;

            float k = LineHeight / Font.LineSpacing; // meters per atlas pixel
            float aw = Font.Atlas.width, ah = Font.Atlas.height;
            var rawLines = _text.Replace("\r", "").Split('\n');
            var lines = new List<List<Piece>>();
            foreach (var l in rawLines) lines.Add(Parse(l));

            // Block size, to centre it.
            float maxW = 0f;
            foreach (var line in lines)
            {
                float w = 0f;
                foreach (var p in line) w += Advance(p);
                maxW = Math.Max(maxW, w);
            }
            float lineH = LineHeight;
            if (MaxWidth > 0f && maxW * k > MaxWidth) { k = MaxWidth / maxW; lineH = k * Font.LineSpacing; }
            float left = -maxW * k / 2f + Offset.x;
            float top = lines.Count * lineH / 2f + Offset.y;

            var verts = new List<Vector3>(); var uvs = new List<Vector2>(); var cols = new List<Color>();
            var tris = new List<int>();
            for (int li = 0; li < lines.Count; li++)
            {
                float baseline = top - li * lineH - Font.Ascent * k; // y of this line's baseline
                float x = left;
                foreach (var p in lines[li])
                {
                    BitmapFontData.Glyph g;
                    if (!Font.TryGet(p.Ch, out g)) continue;
                    if (p.Ch != ' ')
                    {
                        float x0 = x - Font.Pad * k, x1 = x0 + g.W * k;
                        float y1 = baseline + (Font.Ascent + Font.Pad) * k, y0 = y1 - Font.CellH * k;
                        float u0 = g.X / aw, u1 = (g.X + g.W) / aw;
                        float v1 = 1f - g.Y / ah, v0 = 1f - (g.Y + Font.CellH) / ah;
                        int b = verts.Count;
                        verts.Add(new Vector3(x0, y0, 0)); uvs.Add(new Vector2(u0, v0));
                        verts.Add(new Vector3(x0, y1, 0)); uvs.Add(new Vector2(u0, v1));
                        verts.Add(new Vector3(x1, y1, 0)); uvs.Add(new Vector2(u1, v1));
                        verts.Add(new Vector3(x1, y0, 0)); uvs.Add(new Vector2(u1, v0));
                        for (int i = 0; i < 4; i++) cols.Add(Color);
                        tris.Add(b); tris.Add(b + 1); tris.Add(b + 2); tris.Add(b); tris.Add(b + 2); tris.Add(b + 3); // front faces -Z
                    }
                    x += g.Advance * k;
                }
            }

            _mesh.Clear();
            _mesh.SetVertices(verts);
            _mesh.SetUVs(0, uvs);
            _mesh.SetColors(cols);
            _mesh.subMeshCount = 1;
            _mesh.SetTriangles(tris, 0);
            _mesh.RecalculateBounds();
        }
    }
}

