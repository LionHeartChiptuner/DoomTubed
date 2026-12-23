using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>What Doom's status bar shows for one frame (st_stuff.c's widgets, single player).</summary>
    public sealed class StatusBarState
    {
        public int Health = 100, Armor;
        public int ReadyAmmo = -1;                     // the current weapon's ammo; -1 = none (fist, chainsaw)
        public readonly int[] Ammo = new int[4];       // in DoomAmmo order: bullets, shells, rockets, cells
        public readonly int[] MaxAmmo = new int[4];
        public readonly bool[] Arms = new bool[6];     // weapon slots 2..7 owned (pistol, shotgun, chaingun, rocket, plasma, BFG)
        public readonly bool[] Cards = new bool[3];    // blue, yellow, red
        public readonly bool[] Skulls = new bool[3];
        public string Face = "STFST00";

        public string Key()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(Health).Append(',').Append(Armor).Append(',').Append(ReadyAmmo).Append(',').Append(Face);
            for (int i = 0; i < 4; i++) sb.Append(',').Append(Ammo[i]).Append('/').Append(MaxAmmo[i]);
            for (int i = 0; i < 6; i++) sb.Append(Arms[i] ? '1' : '0');
            for (int i = 0; i < 3; i++) sb.Append(Cards[i] ? '1' : '0').Append(Skulls[i] ? '1' : '0');
            return sb.ToString();
        }
    }

    /// <summary>
    /// Doom's status bar (st_stuff.c / st_lib.c), drawn from the WAD's own graphics into a 320x32 frame: STBAR with
    /// the ready ammo, health and armor in the big digits, the ARMS panel, Doomguy's face, the keys and the four ammo
    /// counts with their maximums. Same positions as Doom (the bar sits at y = 168 on Doom's 320x200 screen).
    /// </summary>
    public sealed class StatusBar
    {
        public const int W = 320, H = 32;
        private const int Top = 168; // Doom's ST_Y: widget coordinates below are screen y minus this

        private readonly DoomTextures _tex;
        private readonly DoomPalette _pal;
        private readonly byte[] _rgba = new byte[W * H * 4]; // top-down rows
        private readonly Dictionary<string, Pic> _pics = new Dictionary<string, Pic>();
        private sealed class Pic { public int W, H, Left, Top; public byte[] Rgba; }

        public StatusBar(DoomTextures tex, DoomPalette pal) { _tex = tex; _pal = pal; }

        /// <summary>The WAD has what a bar needs (the background, the big digits and a face).</summary>
        public bool Usable { get { return Get("STBAR") != null && Get("STTNUM0") != null && Get("STFST00") != null; } }

        /// <summary>Draws the bar; returns RGBA rows top-down.</summary>
        public byte[] Render(StatusBarState s)
        {
            Array.Clear(_rgba, 0, _rgba.Length);
            Draw("STBAR", 0, Top);
            Draw("STARMS", 104, Top);                                     // single player: ARMS over the frags box

            if (s.ReadyAmmo >= 0) Num(44, 171, s.ReadyAmmo, 3, "STTNUM");   // ST_AMMOX, ST_AMMOY
            Percent(90, 171, s.Health);                                   // ST_HEALTHX
            for (int i = 0; i < 6; i++)                                   // ST_ARMSX/Y, 12 across, 10 down
                Draw((s.Arms[i] ? "STYSNUM" : "STGNUM") + (i + 2), 111 + (i % 3) * 12, 172 + (i / 3) * 10);
            Draw(s.Face, 143, Top);                                       // ST_FACESX/Y (the patch offsets place it)
            Percent(221, 171, s.Armor);                                   // ST_ARMORX

            int[] keyY = { 171, 181, 191 };                               // ST_KEY0..2Y: blue, yellow, red
            for (int i = 0; i < 3; i++)
                if (s.Skulls[i]) Draw("STKEYS" + (i + 3), 239, keyY[i]);
                else if (s.Cards[i]) Draw("STKEYS" + i, 239, keyY[i]);

            // ST_AMMO0..3: clip 173, shell 179, cell 191, missile 185 (Doom's am_ order is clip, shell, cell, misl).
            int[] ammoY = { 173, 179, 185, 191 };                         // bullets, shells, rockets, cells
            for (int i = 0; i < 4; i++)
            {
                Num(288, ammoY[i], s.Ammo[i], 3, "STYSNUM");
                Num(314, ammoY[i], s.MaxAmmo[i], 3, "STYSNUM");
            }
            return _rgba;
        }

        /// <summary>The last rendered frame with rows bottom-first, for Unity textures.</summary>
        public byte[] BottomUp(byte[] into)
        {
            int row = W * 4;
            for (int y = 0; y < H; y++) Buffer.BlockCopy(_rgba, y * row, into, (H - 1 - y) * row, row);
            return into;
        }

        // STlib_drawPercent: the % sign at x, the number right-aligned against it.
        private void Percent(int x, int y, int n) { Draw("STTPRCNT", x, y); Num(x, y, n, 3, "STTNUM"); }

        // STlib_drawNum: right-aligned ending at x, at most `digits` digits, "0" for zero, a minus sign before negatives.
        private void Num(int x, int y, int n, int digits, string font)
        {
            var zero = Get(font + "0");
            if (zero == null) return;
            int w = zero.W;
            bool neg = n < 0;
            if (neg) n = digits == 2 && n < -9 ? 9 : digits == 3 && n < -99 ? 99 : -n;
            if (n == 0) { Draw(font + "0", x - w, y); return; }
            while (n != 0 && digits-- > 0) { x -= w; Draw(font + (n % 10), x, y); n /= 10; }
            if (neg) Draw("STTMINUS", x - 8, y);
        }

        private Pic Get(string name)
        {
            Pic p;
            if (_pics.TryGetValue(name, out p)) return p;
            var img = _tex.GetPatch(name);
            if (img != null)
            {
                var bottomUp = img.ToRgbaBottomUp(_pal, 0);
                var top = new byte[bottomUp.Length];
                int row = img.Width * 4;
                for (int y = 0; y < img.Height; y++) Buffer.BlockCopy(bottomUp, (img.Height - 1 - y) * row, top, y * row, row);
                p = new Pic { W = img.Width, H = img.Height, Left = img.LeftOffset, Top = img.TopOffset, Rgba = top };
            }
            _pics[name] = p;
            return p;
        }

        // V_DrawPatch at screen (x, y): minus the patch's offsets, then into the bar (y - 168).
        private void Draw(string name, int x, int y)
        {
            var p = Get(name);
            if (p == null) return;
            x -= p.Left; y -= p.Top + Top;
            for (int py = 0; py < p.H; py++)
            {
                int dy = y + py;
                if (dy < 0 || dy >= H) continue;
                for (int px = 0; px < p.W; px++)
                {
                    int dx = x + px;
                    if (dx < 0 || dx >= W) continue;
                    int s = (py * p.W + px) * 4;
                    if (p.Rgba[s + 3] == 0) continue;
                    int d = (dy * W + dx) * 4;
                    _rgba[d] = p.Rgba[s]; _rgba[d + 1] = p.Rgba[s + 1]; _rgba[d + 2] = p.Rgba[s + 2]; _rgba[d + 3] = 255;
                }
            }
        }
    }
}
