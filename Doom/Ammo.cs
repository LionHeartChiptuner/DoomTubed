using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    public enum DoomAmmo { Bullets = 0, Shells = 1, Rockets = 2, Cells = 3 }

    /// <summary>Doom's ammo counters with vanilla limits (doubled by a backpack).</summary>
    public sealed class AmmoPool
    {
        private static readonly int[] BaseMax = { 200, 50, 50, 300 };
        private readonly int[] _count = new int[4];
        public bool Backpack { get; private set; }

        public event Action Changed;

        public int this[DoomAmmo t] { get { return _count[(int)t]; } }
        public int Max(DoomAmmo t) { return BaseMax[(int)t] * (Backpack ? 2 : 1); }

        /// <summary>Doom's starting loadout: pistol + 50 bullets.</summary>
        public void ResetToStart()
        {
            Array.Clear(_count, 0, 4);
            Backpack = false;
            _count[(int)DoomAmmo.Bullets] = 50;
            Raise();
        }

        /// <summary>Adds up to the cap. Returns how many were actually accepted.</summary>
        public int Add(DoomAmmo t, int n)
        {
            if (n <= 0) return 0;
            int room = Max(t) - _count[(int)t];
            int took = Math.Min(room, n);
            if (took <= 0) return 0;
            _count[(int)t] += took;
            Raise();
            return took;
        }

        /// <summary>Removes up to n. Returns how many were actually taken.</summary>
        public int Take(DoomAmmo t, int n)
        {
            int took = Math.Min(n, _count[(int)t]);
            if (took <= 0) return 0;
            _count[(int)t] -= took;
            Raise();
            return took;
        }

        public void GiveBackpack()
        {
            Backpack = true;
            Raise();
        }

        private void Raise() { var h = Changed; if (h != null) h(); }
    }

    /// <summary>Doom thing types that are ammo pickups.</summary>
    public sealed class AmmoPickupDef
    {
        public int DoomType;
        public string Sprite;   // 4-char sprite name; frame A, rotation 0
        public DoomAmmo Ammo;
        public int Amount;
        public bool IsBackpack;
        public string Name;

        public static readonly Dictionary<int, AmmoPickupDef> ByType = new Dictionary<int, AmmoPickupDef>();

        static AmmoPickupDef()
        {
            Def(2007, "CLIP", DoomAmmo.Bullets, 10, "Clip");
            Def(2048, "AMMO", DoomAmmo.Bullets, 50, "Box of bullets");
            Def(2008, "SHEL", DoomAmmo.Shells, 4, "4 shotgun shells");
            Def(2049, "SBOX", DoomAmmo.Shells, 20, "Box of shotgun shells");
            Def(2010, "ROCK", DoomAmmo.Rockets, 1, "Rocket");
            Def(2046, "BROK", DoomAmmo.Rockets, 5, "Box of rockets");
            Def(2047, "CELL", DoomAmmo.Cells, 20, "Energy cell");
            Def(17, "CELP", DoomAmmo.Cells, 100, "Energy cell pack");
            ByType[8] = new AmmoPickupDef { DoomType = 8, Sprite = "BPAK", IsBackpack = true, Name = "Backpack" };
        }

        private static void Def(int type, string sprite, DoomAmmo ammo, int amount, string name)
        {
            ByType[type] = new AmmoPickupDef { DoomType = type, Sprite = sprite, Ammo = ammo, Amount = amount, Name = name };
        }

        /// <summary>Applies the pickup. Returns false if nothing could be taken (Doom leaves it on the floor).</summary>
        public bool Apply(AmmoPool pool)
        {
            if (IsBackpack)
            {
                bool had = pool.Backpack;
                pool.GiveBackpack();
                // A backpack also gives one clip's worth of each ammo type.
                int m = ThingFlags.AmmoMultiplier;
                int got = pool.Add(DoomAmmo.Bullets, 10 * m) + pool.Add(DoomAmmo.Shells, 4 * m) + pool.Add(DoomAmmo.Rockets, 1 * m) + pool.Add(DoomAmmo.Cells, 20 * m);
                return !had || got > 0;
            }
            return pool.Add(Ammo, Amount * ThingFlags.AmmoMultiplier) > 0;
        }
    }

    public static class ThingFlags
    {
        public const int Easy = 1, Medium = 2, Hard = 4, Ambush = 8, MultiplayerOnly = 16;

        /// <summary>Present on "Hurt Me Plenty" in single player?</summary>
        public static bool InSinglePlayerMedium(int flags) { return (flags & Medium) != 0 && (flags & MultiplayerOnly) == 0; }

        /// <summary>Current skill, 1-5 (Doom's numbering). 3 = Hurt Me Plenty.</summary>
        public static int Skill = 3;

        public static readonly string[] SkillNames = { "I'm Too Young To Die", "Hey, Not Too Rough", "Hurt Me Plenty", "Ultra-Violence", "Nightmare!" };

        public static string SkillName { get { return SkillNames[Math.Max(1, Math.Min(5, Skill)) - 1]; } }

        /// <summary>Is a thing with these flags present at the current skill, in single player?</summary>
        public static bool Present(int flags)
        {
            if ((flags & MultiplayerOnly) != 0) return false;
            int bit = Skill <= 2 ? Easy : Skill == 3 ? Medium : Hard;
            return (flags & bit) != 0;
        }

        /// <summary>Doom doubles ammo pickups on I'm Too Young To Die and Nightmare.</summary>
        public static int AmmoMultiplier { get { return Skill == 1 || Skill == 5 ? 2 : 1; } }
    }
}

