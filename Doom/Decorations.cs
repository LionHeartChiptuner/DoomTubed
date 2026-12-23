using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>
    /// Doom's scenery things (DOOM and DOOM II): pillars, lamps, torches, trees, corpses, hanging bodies, gore.
    /// Solid ones block movement (in vanilla Doom they're infinitely tall), hanging ones sit against the ceiling.
    /// Bullets pass through them, as in Doom; monsters' fireballs don't.
    /// </summary>
    public sealed class DecorationDef
    {
        public int DoomType;
        public string Sprite;
        public FrameStep[] Frames;
        public int Radius = 16, Height = 16;
        public bool Solid, Hangs;

        public static readonly Dictionary<int, DecorationDef> ByType = new Dictionary<int, DecorationDef>();

        static DecorationDef()
        {
            // Columns, pillars, tech
            S(2028, "COLU", "A-1*");                    // floor lamp
            S(30, "COL1", "A-1"); S(31, "COL2", "A-1"); // tall / short green pillar
            S(32, "COL3", "A-1"); S(33, "COL4", "A-1"); // tall / short red pillar
            S(37, "COL6", "A-1");                       // short red pillar with skull
            S(36, "COL5", "A14,B14");                   // short green pillar with beating heart
            S(41, "CEYE", "A6*,B6*,C6*,B6*");           // evil eye
            S(42, "FSKU", "A6*,B6*,C6*");               // floating skull rock
            S(48, "ELEC", "A-1");                       // tall tech column
            S(85, "TLMP", "A4*,B4*,C4*,D4*");           // tall tech lamp (DOOM II)
            S(86, "TLP2", "A4*,B4*,C4*,D4*");           // short tech lamp (DOOM II)
            S(70, "FCAN", "A4*,B4*,C4*");               // burning barrel (DOOM II)
            // Torches and light
            S(44, "TBLU", "A4*,B4*,C4*,D4*"); S(45, "TGRN", "A4*,B4*,C4*,D4*"); S(46, "TRED", "A4*,B4*,C4*,D4*");
            S(55, "SMBT", "A4*,B4*,C4*,D4*"); S(56, "SMGT", "A4*,B4*,C4*,D4*"); S(57, "SMRT", "A4*,B4*,C4*,D4*");
            S(35, "CBRA", "A-1*");                      // candelabra
            N(34, "CAND", "A-1*");                      // candle
            // Trees and stumps
            S(43, "TRE1", "A-1");                       // burnt tree
            S(54, "TRE2", "A-1", 32);                   // large brown tree
            S(47, "SMIT", "A-1");                       // brown stump
            // Impaled / skulls
            S(25, "POL1", "A-1"); S(26, "POL6", "A6,B8"); S(27, "POL4", "A-1"); S(28, "POL2", "A-1");
            S(29, "POL3", "A6*,B6*");                   // pile of skulls and candles
            // Hanging bodies: solid (block the way) and non-blocking versions
            H(49, "GOR1", "A10,B15,C8,B6", 68, true); H(63, "GOR1", "A10,B15,C8,B6", 68, false);
            H(50, "GOR2", "A-1", 84, true); H(59, "GOR2", "A-1", 84, false);
            H(51, "GOR3", "A-1", 84, true); H(61, "GOR3", "A-1", 52, false);
            H(52, "GOR4", "A-1", 68, true); H(60, "GOR4", "A-1", 68, false);
            H(53, "GOR5", "A-1", 52, true); H(62, "GOR5", "A-1", 52, false);
            H(73, "HDB1", "A-1", 88, true); H(74, "HDB2", "A-1", 88, true);   // DOOM II guts
            H(75, "HDB3", "A-1", 64, true); H(76, "HDB4", "A-1", 64, true);
            H(77, "HDB5", "A-1", 64, true); H(78, "HDB6", "A-1", 64, true);
            // Corpses and gore on the floor (never block)
            N(10, "PLAY", "W-1"); N(12, "PLAY", "W-1"); N(15, "PLAY", "N-1");
            N(18, "POSS", "L-1"); N(19, "SPOS", "L-1"); N(20, "TROO", "M-1"); N(21, "SARG", "N-1");
            N(22, "HEAD", "L-1"); N(23, "SKUL", "K-1");
            N(24, "POL5", "A-1");                       // pool of blood and flesh
            N(79, "POB1", "A-1"); N(80, "POB2", "A-1"); N(81, "BRS1", "A-1"); // DOOM II pools, brains
        }

        private static void S(int type, string sprite, string frames, int radius = 16)
        {
            ByType[type] = new DecorationDef { DoomType = type, Sprite = sprite, Frames = FrameStep.Parse(frames), Radius = radius, Solid = true };
        }

        private static void N(int type, string sprite, string frames)
        {
            ByType[type] = new DecorationDef { DoomType = type, Sprite = sprite, Frames = FrameStep.Parse(frames) };
        }

        private static void H(int type, string sprite, string frames, int height, bool solid)
        {
            ByType[type] = new DecorationDef { DoomType = type, Sprite = sprite, Frames = FrameStep.Parse(frames), Height = height, Solid = solid, Hangs = true };
        }
    }
}
