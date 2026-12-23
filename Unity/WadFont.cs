using System.Collections.Generic;
using DoomLoader.Doom;
using UnityEngine;

namespace DoomLoader.Unity
{
    /// <summary>
    /// Doom's own HUD font, read from the WAD: STCFN033..STCFN095 (ASCII '!' to '_', upper case only; lower case is drawn
    /// as upper case, as in Doom). Packed into an atlas for <see cref="BitmapText"/>. Ported from DLH3VR. Glyphs keep the WAD's colours (the material multiplies by the text colour, white = as is).
    /// </summary>
    public static class WadFont
    {
        public static BitmapFontData Build(DoomTextures tex, DoomPalette pal)
        {
            var glyphs = new Dictionary<char, IndexedImage>();
            int maxW = 0, maxH = 0;
            for (int c = 33; c <= 95; c++)
            {
                var img = tex.GetPatch("STCFN" + c.ToString("000"));
                if (img == null) continue;
                glyphs[(char)c] = img;
                maxW = Mathf.Max(maxW, img.Width);
                maxH = Mathf.Max(maxH, img.Height);
            }
            if (glyphs.Count < 40) return null; // not a Doom-style WAD (or the font is missing)

            // A grid of cells with a 1-pixel gap; each glyph sits at the top-left of its cell.
            int cellW = maxW + 2, cellH = maxH + 1, cols = 16, rows = (glyphs.Count + cols - 1) / cols;
            int aw = NextPow2(cols * cellW), ah = NextPow2(rows * cellH);
            var px = new Color32[aw * ah]; // row 0 = bottom (Unity's order)
            var font = new BitmapFontData { Pad = 0, CellH = maxH, Ascent = maxH, Descent = 0, LineSpacing = maxH + 1 };
            int i = 0;
            foreach (var kv in glyphs)
            {
                var img = kv.Value;
                int cx = (i % cols) * cellW, cy = (i / cols) * cellH; // from the top
                i++;
                var rgba = img.ToRgbaBottomUp(pal, 0); // full brightness, transparent where the patch has no pixels
                for (int y = 0; y < img.Height; y++)
                    for (int x = 0; x < img.Width; x++)
                    {
                        int src = ((img.Height - 1 - y) * img.Width + x) * 4;
                        if (rgba[src + 3] == 0) continue;
                        int row = ah - 1 - (cy + y);
                        px[row * aw + cx + x] = new Color32(rgba[src], rgba[src + 1], rgba[src + 2], 255);
                    }
                font.Glyphs[kv.Key] = new BitmapFontData.Glyph { X = cx, Y = cy, W = img.Width, Advance = img.Width };
            }
            font.Glyphs[' '] = new BitmapFontData.Glyph { X = 0, Y = 0, W = 0, Advance = 4 }; // Doom's HU space

            var atlas = new Texture2D(aw, ah, TextureFormat.RGBA32, false) { name = "DoomHudFont", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
            atlas.SetPixels32(px);
            atlas.Apply(false, true);
            font.Atlas = atlas;
            // RETUBED's player strips URP Unlit's alpha-test variant; the cutout path the sprites use works (UI/Default
            // with alpha clip, depth-tested), and it multiplies by the vertex colour, which is the text colour.
            var sh = Shader.Find("UI/Default") ?? LevelBuilder.CutoutShader;
            if (sh == null) return null;
            var m = new Material(sh) { name = "DoomHudFont", mainTexture = atlas };
            if (sh.name == "UI/Default")
            {
                m.EnableKeyword("UNITY_UI_ALPHACLIP");
                m.SetFloat("unity_GUIZTestMode", 4f);
                m.renderQueue = 3000;
            }
            else LevelBuilder.SetupMaterial(m, true);
            LevelBuilder.SetTex(m, atlas);
            font.Material = m;
            return font;
        }

        private static int NextPow2(int v) { int p = 1; while (p < v) p <<= 1; return p; }
    }
}
