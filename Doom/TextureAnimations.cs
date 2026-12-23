using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>
    /// Doom's animated wall textures and flats (p_spec.c P_InitPicAnims). A sequence is every texture (or flat) from
    /// its first to its last name, in texture-number / lump order; each step lasts <see cref="Anim.Tics"/> of Doom's 35
    /// tics a second. A surface showing frame i of a sequence shows frame (i + t) % count at step t, exactly like Doom.
    /// Boom's ANIMATED lump replaces the built-in list when a WAD has one.
    /// </summary>
    public sealed class TextureAnimations
    {
        public sealed class Anim
        {
            public bool IsFlat;
            public string[] Frames;
            public int Tics;
        }

        /// <summary>What a surface needs to animate: frames starting at its own texture, and the step length.</summary>
        public sealed class Cycle
        {
            public string[] Frames;
            public int Tics;
        }

        // Vanilla animdefs: istexture, last, first. All 8 tics.
        private static readonly object[][] Builtin =
        {
            new object[] { false, "NUKAGE3", "NUKAGE1" },
            new object[] { false, "FWATER4", "FWATER1" },
            new object[] { false, "SWATER4", "SWATER1" },
            new object[] { false, "LAVA4", "LAVA1" },
            new object[] { false, "BLOOD3", "BLOOD1" },
            new object[] { false, "RROCK08", "RROCK05" },
            new object[] { false, "SLIME04", "SLIME01" },
            new object[] { false, "SLIME08", "SLIME05" },
            new object[] { false, "SLIME12", "SLIME09" },
            new object[] { true, "BLODGR4", "BLODGR1" },
            new object[] { true, "SLADRIP3", "SLADRIP1" },
            new object[] { true, "BLODRIP4", "BLODRIP1" },
            new object[] { true, "FIREWALL", "FIREWALA" },
            new object[] { true, "GSTFONT3", "GSTFONT1" },
            new object[] { true, "FIRELAVA", "FIRELAV3" },
            new object[] { true, "FIREMAG3", "FIREMAG1" },
            new object[] { true, "FIREBLU2", "FIREBLU1" },
            new object[] { true, "ROCKRED3", "ROCKRED1" },
            new object[] { true, "BFALL4", "BFALL1" },
            new object[] { true, "SFALL4", "SFALL1" },
            new object[] { true, "WFALL4", "WFALL1" },
            new object[] { true, "DBRAIN4", "DBRAIN1" },
        };

        public readonly List<Anim> All = new List<Anim>();
        public readonly string Source;
        private readonly Dictionary<string, Cycle> _walls = new Dictionary<string, Cycle>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, Cycle> _flats = new Dictionary<string, Cycle>(StringComparer.OrdinalIgnoreCase);

        public TextureAnimations(WadFile wad, DoomTextures textures)
        {
            var defs = new List<object[]>();
            var animated = wad.Read("ANIMATED");
            if (animated != null && animated.Length >= 23)
            {
                Source = "ANIMATED lump";
                for (int o = 0; o + 23 <= animated.Length; o += 23)
                {
                    byte type = animated[o];
                    if (type == 0xFF) break;
                    string last = ReadName9(animated, o + 1), first = ReadName9(animated, o + 10);
                    int speed = BitConverter.ToInt32(animated, o + 19);
                    defs.Add(new object[] { (type & 1) != 0, last, first, speed });
                }
            }
            else
            {
                Source = "built-in list";
                foreach (var d in Builtin) defs.Add(new object[] { d[0], d[1], d[2], 8 });
            }

            long left = 1 << 22; // frames kept in all: a sequence of n is kept n times, once from each start
            foreach (var d in defs)
            {
                bool isTex = (bool)d[0];
                string last = ((string)d[1]).ToUpperInvariant(), first = ((string)d[2]).ToUpperInvariant();
                int tics = (int)d[3];
                if (tics <= 0) tics = 8;
                if (tics > 65535) tics = 8; // SMMU/Eternity "warp" flags: just cycle at Doom's normal speed

                var order = isTex ? textures.WallOrder : textures.FlatOrder;
                int a = isTex ? IndexOf(order, first) : LastIndexOf(order, first);
                int b = isTex ? IndexOf(order, last) : LastIndexOf(order, last);
                if (a < 0 || b < 0 || b - a + 1 < 2 || (left -= (b - a + 1L) * (b - a + 1L)) < 0) continue; // Doom skips missing starts; under two frames is an error there

                var frames = new List<string>();
                for (int i = a; i <= b; i++) frames.Add(order[i]);
                var anim = new Anim { IsFlat = !isTex, Frames = frames.ToArray(), Tics = tics };
                All.Add(anim);

                var map = isTex ? _walls : _flats;
                for (int i = 0; i < anim.Frames.Length; i++)
                {
                    var rotated = new string[anim.Frames.Length];
                    for (int k = 0; k < rotated.Length; k++) rotated[k] = anim.Frames[(i + k) % rotated.Length];
                    map[anim.Frames[i]] = new Cycle { Frames = rotated, Tics = tics }; // later definitions win, as in Doom
                }
            }
        }

        /// <summary>The cycle for a surface showing this texture, or null when it doesn't animate.</summary>
        public Cycle For(string name, bool isFlat)
        {
            if (DoomTextures.IsNone(name)) return null;
            Cycle c;
            return (isFlat ? _flats : _walls).TryGetValue(name, out c) ? c : null;
        }

        private static int IndexOf(IList<string> list, string name)
        {
            for (int i = 0; i < list.Count; i++) if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static int LastIndexOf(IList<string> list, string name)
        {
            for (int i = list.Count - 1; i >= 0; i--) if (string.Equals(list[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        private static string ReadName9(byte[] d, int o)
        {
            int n = 0;
            while (n < 9 && d[o + n] != 0) n++;
            return System.Text.Encoding.ASCII.GetString(d, o, n).Trim();
        }
    }
}
