using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>What the player achieved on a level (Doom's wbplayerstruct_t / wbstartstruct_t).</summary>
    public sealed class LevelStats
    {
        public string Map, NextMap;
        public int Kills, TotalKills, Items, TotalItems, Secrets, TotalSecrets;
        public int Seconds;
        public int ParSeconds = -1;        // -1: no par (DOOM 1 episode 4, PWAD maps...)
        public bool Secret;                // left by the secret exit
        public readonly List<string> Visited = new List<string>(); // levels done this episode (for the splats)

        /// <summary>Doom's percentages: count * 100 / total, with a total of 0 treated as 1 (so 0%).</summary>
        public static int Percent(int n, int total) { return n * 100 / Math.Max(1, total); }
        public int KillPct { get { return Percent(Kills, TotalKills); } }
        public int ItemPct { get { return Percent(Items, TotalItems); } }
        public int SecretPct { get { return Percent(Secrets, TotalSecrets); } }
    }

    /// <summary>Doom's intermission rules and tables (wi_stuff.c, g_game.c).</summary>
    public static class Intermission
    {
        /// <summary>Things that count towards ITEMS (MF_COUNTITEM): bonuses, spheres and powerups.</summary>
        public static readonly HashSet<int> CountItems = new HashSet<int> { 2014, 2015, 2013, 83, 2022, 2023, 2024, 2025, 2026, 2045 };

        /// <summary>Things that count towards KILLS (MF_COUNTKILL): every monster.</summary>
        public static bool CountKill(int type) { return MonsterDef.ByType.ContainsKey(type); }

        /// <summary>Sector special 9: a secret, counted the first time the player stands in it.</summary>
        public const int SecretSpecial = 9;

        // Par times in seconds (g_game.c pars / cpars).
        private static readonly int[,] Pars =
        {
            { 30, 75, 120, 90, 165, 180, 180, 30, 165 },
            { 90, 90, 90, 120, 90, 360, 240, 30, 170 },
            { 90, 45, 90, 150, 90, 90, 165, 30, 135 },
        };
        private static readonly int[] CPars =
        {
            30, 90, 120, 120, 90, 150, 120, 120, 270, 90,
            210, 150, 150, 150, 210, 150, 420, 150, 210, 150,
            240, 150, 180, 150, 150, 300, 330, 420, 300, 180,
            120, 30
        };

        /// <summary>Par for a map name (ExMy / MAPxx), or -1 if Doom has none.</summary>
        public static int Par(string map)
        {
            int e, m;
            if (ParseEpisode(map, out e, out m)) return e >= 1 && e <= 3 && m >= 1 && m <= 9 ? Pars[e - 1, m - 1] : -1;
            int n;
            if (ParseMapNumber(map, out n)) return n >= 1 && n <= 32 ? CPars[n - 1] : -1;
            return -1;
        }

        public static bool ParseEpisode(string map, out int e, out int m)
        {
            e = m = 0;
            if (map == null || map.Length != 4 || map[0] != 'E' || map[2] != 'M') return false;
            return int.TryParse(map.Substring(1, 1), out e) && int.TryParse(map.Substring(3, 1), out m);
        }

        public static bool ParseMapNumber(string map, out int n)
        {
            n = 0;
            return map != null && map.StartsWith("MAP") && int.TryParse(map.Substring(3), out n);
        }

        /// <summary>The background graphic: DOOM 1 episodes 1-3 have their episode maps, everything else INTERPIC.</summary>
        public static string Background(string map)
        {
            int e, m;
            return ParseEpisode(map, out e, out m) && e >= 1 && e <= 3 ? "WIMAP" + (e - 1) : "INTERPIC";
        }

        /// <summary>The level-name graphic (WILVem for DOOM, CWILVnn for DOOM II), or null.</summary>
        public static string NamePatch(string map)
        {
            int e, m, n;
            if (ParseEpisode(map, out e, out m)) return "WILV" + (e - 1) + (m - 1);
            if (ParseMapNumber(map, out n)) return "CWILV" + (n - 1).ToString("00");
            return null;
        }

        /// <summary>Where each level sits on the DOOM 1 episode maps (wi_stuff.c lnodes), in 320x200 screen pixels.</summary>
        private static readonly int[,,] Nodes =
        {
            { { 185, 164 }, { 148, 143 }, { 69, 122 }, { 209, 102 }, { 116, 89 }, { 166, 55 }, { 71, 56 }, { 135, 29 }, { 71, 24 } },
            { { 254, 25 }, { 97, 50 }, { 188, 64 }, { 128, 78 }, { 214, 92 }, { 133, 130 }, { 208, 136 }, { 148, 140 }, { 235, 158 } },
            { { 156, 168 }, { 48, 154 }, { 174, 95 }, { 265, 75 }, { 130, 48 }, { 279, 23 }, { 198, 48 }, { 140, 25 }, { 281, 136 } },
        };

        /// <summary>The spot of a DOOM 1 level (episodes 1-3) on its episode map.</summary>
        public static bool MapSpot(string map, out int x, out int y)
        {
            x = y = 0;
            int e, m;
            if (!ParseEpisode(map, out e, out m) || e < 1 || e > 3 || m < 1 || m > 9) return false;
            x = Nodes[e - 1, m - 1, 0]; y = Nodes[e - 1, m - 1, 1];
            return true;
        }

        // ---------------------------------------------------------------- the counting (WI_updateStats)

        public const int CountPerTic = 2;       // percent per tic
        public const int TimePerTic = 3;        // seconds per tic
        public const int PistolEveryTics = 4;   // a pistol tick every 4 tics while counting

        /// <summary>Doom's drawTime: "M:SS" (hours roll into minutes), "SUCKS" past 61:59.</summary>
        public static string TimeText(int seconds)
        {
            if (seconds < 0) return "";
            if (seconds > 61 * 59) return "SUCKS";
            return (seconds / 60) + ":" + (seconds % 60).ToString("00");
        }
    }
}
