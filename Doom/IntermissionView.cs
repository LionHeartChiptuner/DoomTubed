using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>
    /// Doom's intermission screen (wi_stuff.c, single player), drawn from the WAD's own graphics into a 320x200 frame:
    /// level name + "FINISHED", KILLS / ITEMS / SECRET percentages and TIME / PAR counting up, then "ENTERING" the next
    /// level (on DOOM 1's episode maps with splats on finished levels and a blinking "you are here").
    /// Tick() advances it at Doom's 35 Hz and reports the sounds to play.
    /// </summary>
    public sealed class IntermissionView
    {
        public const int W = 320, H = 200;
        private const int TicRate = 35;
        private const int StatsX = 50, StatsY = 50, TimeX = 16, TimeY = 168, TitleY = 2;

        private readonly DoomTextures _tex;
        private readonly DoomPalette _pal;
        private readonly LevelStats _s;
        private readonly bool _commercial; // DOOM II-style (MAPxx): INTERPIC, no episode map
        private readonly byte[] _rgba = new byte[W * H * 4]; // top-down rows
        private readonly Dictionary<string, Pic> _pics = new Dictionary<string, Pic>();

        private sealed class Pic { public int W, H, Left, Top; public byte[] Rgba; } // rows top-down

        // State (wi_stuff.c): stage 0 = stats, 1 = show next location, 2 = done.
        public int Stage { get; private set; }
        private int _sp = 1, _pause = TicRate, _bcnt;
        private int _cntKills = -1, _cntItems = -1, _cntSecret = -1, _cntTime = -1, _cntPar = -1;
        private int _nextCnt;
        private bool _pointerOn = true;
        public bool Done { get { return Stage == 2; } }

        public IntermissionView(DoomTextures tex, DoomPalette pal, LevelStats stats)
        {
            _tex = tex; _pal = pal; _s = stats;
            int n;
            _commercial = Intermission.ParseMapNumber(stats.Map, out n) || !Intermission.ParseEpisode(stats.Map, out n, out n);
        }

        // ---------------------------------------------------------------- input / timing

        /// <summary>The player pressed fire / use (Doom's acceleratestage). Returns sounds to play.</summary>
        public List<string> Accelerate()
        {
            var snd = new List<string>();
            if (Stage == 0)
            {
                if (_sp != 10)
                {
                    _cntKills = _s.KillPct; _cntItems = _s.ItemPct; _cntSecret = _s.SecretPct;
                    _cntTime = _s.Seconds; _cntPar = _s.ParSeconds;
                    snd.Add("DSBAREXP");
                    _sp = 10;
                }
                else
                {
                    snd.Add("DSSGCOCK");
                    StartNextLoc();
                }
            }
            else if (Stage == 1) Stage = 2;
            return snd;
        }

        private void StartNextLoc()
        {
            if (_s.NextMap == null) { Stage = 2; return; }
            Stage = 1;
            // DOOM 1 shows its episode map for 4 s; DOOM II only flashes "ENTERING" (10 tics) - held a bit longer here.
            _nextCnt = _commercial ? TicRate * 3 / 2 : 4 * TicRate;
        }

        /// <summary>One Doom tic (1/35 s). Returns sounds to play this tic.</summary>
        public List<string> Tick()
        {
            var snd = new List<string>();
            _bcnt++;
            if (Stage == 0) UpdateStats(snd);
            else if (Stage == 1)
            {
                if (--_nextCnt <= 0) Stage = 2;
                else _pointerOn = (_nextCnt & 31) < 20;
            }
            return snd;
        }

        private void UpdateStats(List<string> snd)
        {
            bool tick = (_bcnt & (Intermission.PistolEveryTics - 1)) == 0;
            switch (_sp)
            {
                case 2:
                    _cntKills += Intermission.CountPerTic; if (tick) snd.Add("DSPISTOL");
                    if (_cntKills >= _s.KillPct) { _cntKills = _s.KillPct; snd.Add("DSBAREXP"); _sp++; }
                    return;
                case 4:
                    _cntItems += Intermission.CountPerTic; if (tick) snd.Add("DSPISTOL");
                    if (_cntItems >= _s.ItemPct) { _cntItems = _s.ItemPct; snd.Add("DSBAREXP"); _sp++; }
                    return;
                case 6:
                    _cntSecret += Intermission.CountPerTic; if (tick) snd.Add("DSPISTOL");
                    if (_cntSecret >= _s.SecretPct) { _cntSecret = _s.SecretPct; snd.Add("DSBAREXP"); _sp++; }
                    return;
                case 8:
                    if (tick) snd.Add("DSPISTOL");
                    _cntTime += Intermission.TimePerTic;
                    if (_cntTime >= _s.Seconds) _cntTime = _s.Seconds;
                    if (_s.ParSeconds >= 0)
                    {
                        _cntPar += Intermission.TimePerTic;
                        if (_cntPar >= _s.ParSeconds)
                        {
                            _cntPar = _s.ParSeconds;
                            if (_cntTime >= _s.Seconds) { snd.Add("DSBAREXP"); _sp++; }
                        }
                    }
                    else if (_cntTime >= _s.Seconds) { snd.Add("DSBAREXP"); _sp++; }
                    return;
                case 10:
                    return; // wait for fire
                default:
                    if ((_sp & 1) == 1 && --_pause <= 0) { _sp++; _pause = TicRate; }
                    return;
            }
        }

        // ---------------------------------------------------------------- drawing

        /// <summary>The current frame, 320x200 RGBA, rows from the top.</summary>
        public byte[] Render()
        {
            Array.Clear(_rgba, 0, _rgba.Length);
            DrawBackground();
            if (Stage == 0) DrawStats();
            else DrawNextLoc();
            return _rgba;
        }

        private void DrawBackground()
        {
            if (!Draw(Intermission.Background(_s.Map), 0, 0, false)) Draw("INTERPIC", 0, 0, false);
        }

        private void DrawStats()
        {
            DrawLevelFinished();
            var num0 = Get("WINUM0");
            int lh = num0 != null ? 3 * num0.H / 2 : 18;
            Draw("WIOSTK", StatsX, StatsY); DrawPercent(W - StatsX, StatsY, _cntKills);
            Draw("WIOSTI", StatsX, StatsY + lh); DrawPercent(W - StatsX, StatsY + lh, _cntItems);
            Draw("WISCRT2", StatsX, StatsY + 2 * lh); DrawPercent(W - StatsX, StatsY + 2 * lh, _cntSecret);
            Draw("WITIME", TimeX, TimeY); DrawTime(W / 2 - TimeX, TimeY, _cntTime);
            if (_s.ParSeconds >= 0) { Draw("WIPAR", W / 2 + TimeX, TimeY); DrawTime(W - TimeX, TimeY, _cntPar); }
        }

        private void DrawLevelFinished()
        {
            int y = TitleY;
            var name = Get(Intermission.NamePatch(_s.Map));
            if (name != null) { Draw(Intermission.NamePatch(_s.Map), (W - name.W) / 2, y); y += 5 * name.H / 4; }
            else { DrawText(_s.Map, y); y += 12; }
            var fin = Get("WIF");
            if (fin != null) Draw("WIF", (W - fin.W) / 2, y);
        }

        private void DrawNextLoc()
        {
            int e, m;
            if (!_commercial && Intermission.ParseEpisode(_s.Map, out e, out m) && e <= 3)
            {
                // Splats on the levels done this episode, then the blinking "you are here" on the next one.
                foreach (var v in _s.Visited) DrawOnNode(v, "WISPLAT");
                if (_pointerOn && _s.NextMap != null) DrawYouAreHere(_s.NextMap);
            }
            if (_s.NextMap == null) return;
            int y = TitleY;
            var ent = Get("WIENTER");
            if (ent != null) { Draw("WIENTER", (W - ent.W) / 2, y); }
            var name = Get(Intermission.NamePatch(_s.NextMap));
            if (name != null) { y += 5 * name.H / 4; Draw(Intermission.NamePatch(_s.NextMap), (W - name.W) / 2, y); }
            else DrawText(_s.NextMap, y + 16);
        }

        private void DrawOnNode(string map, string pic)
        {
            int x, y;
            if (Intermission.MapSpot(map, out x, out y)) Draw(pic, x, y);
        }

        /// <summary>WI_drawOnLnode: the arrow pointing left or right, whichever fits on screen.</summary>
        private void DrawYouAreHere(string map)
        {
            int x, y;
            if (!Intermission.MapSpot(map, out x, out y)) return;
            foreach (var name in new[] { "WIURH0", "WIURH1" })
            {
                var p = Get(name);
                if (p == null) continue;
                int left = x - p.Left, top = y - p.Top;
                if (left >= 0 && left + p.W < W && top >= 0 && top + p.H < H) { Draw(name, x, y); return; }
            }
        }

        /// <summary>WI_drawNum: digits drawn right to left ending at x; returns the new left edge.</summary>
        private int DrawNum(int x, int y, int n, int digits)
        {
            var num0 = Get("WINUM0");
            int fw = num0 != null ? num0.W : 11;
            if (digits < 0) { digits = 0; int t = n; do { digits++; t /= 10; } while (t > 0); }
            bool neg = n < 0;
            if (neg) n = -n;
            while (digits-- > 0) { x -= fw; Draw("WINUM" + (n % 10), x, y); n /= 10; }
            if (neg) { var minus = Get("WIMINUS"); x -= minus != null ? minus.W : 8; Draw("WIMINUS", x, y); }
            return x;
        }

        private void DrawPercent(int x, int y, int p)
        {
            if (p < 0) return;
            Draw("WIPCNT", x, y);
            DrawNum(x, y, p, -1);
        }

        private void DrawTime(int x, int y, int t)
        {
            if (t < 0) return;
            if (t <= 61 * 59)
            {
                var colon = Get("WICOLON");
                int cw = colon != null ? colon.W : 6;
                int div = 1;
                do
                {
                    int n = (t / div) % 60;
                    x = DrawNum(x, y, n, 2) - cw;
                    div *= 60;
                    if (div == 60 || t / div > 0) Draw("WICOLON", x, y);
                } while (t / div > 0);
            }
            else
            {
                var sucks = Get("WISUCKS");
                if (sucks != null) Draw("WISUCKS", x - sucks.W, y);
            }
        }

        /// <summary>A level name with Doom's HUD font, for maps without a name graphic (PWAD maps).</summary>
        private void DrawText(string text, int y)
        {
            int width = 0;
            foreach (var c in text) { var g = Get(Glyph(c)); width += g != null ? g.W : 4; }
            int x = (W - width) / 2;
            foreach (var c in text) { var g = Get(Glyph(c)); if (g != null) { Draw(Glyph(c), x, y); x += g.W; } else x += 4; }
        }

        private static string Glyph(char c) { c = char.ToUpperInvariant(c); return c >= 33 && c <= 95 ? "STCFN" + ((int)c).ToString("000") : ""; }

        // ---------------------------------------------------------------- pictures

        private Pic Get(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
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

        /// <summary>V_DrawPatch: draws at (x, y) minus the patch's own offsets (or exactly at x, y for backgrounds).</summary>
        private bool Draw(string name, int x, int y, bool useOffsets = true)
        {
            var p = Get(name);
            if (p == null) return false;
            if (useOffsets) { x -= p.Left; y -= p.Top; }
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
            return true;
        }
    }
}
