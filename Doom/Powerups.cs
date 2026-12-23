using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    public enum PowerupKind { Invulnerability, Berserk, Invisibility, RadiationSuit, ComputerMap, LightAmp }

    /// <summary>Doom's powerup things. In H3VR each is a picatinny rail attachment: mounting it on a gun turns it on.</summary>
    public sealed class PowerupDef
    {
        public int DoomType;
        public string Sprite;
        public string Name;          // config key
        public string Message;       // Doom's pickup message
        public PowerupKind Kind;
        public float Seconds;        // 0 = until the end of the level
        public string[] Features;    // H3VR attachment features tried in order when picking an attachment automatically
        public string Mount = "Picatinny"; // the H3VR mount the bonus attachment fits (Picatinny rail, Muzzle...)

        public static readonly Dictionary<int, PowerupDef> ByType = new Dictionary<int, PowerupDef>();
        public static readonly List<PowerupDef> All = new List<PowerupDef>();

        static PowerupDef()
        {
            // Durations: Doom's INVULNTICS 30 s, INVISTICS 60 s, IRONTICS 60 s, INFRATICS 120 s; berserk and the map last the level.
            Add(new PowerupDef { DoomType = 2022, Sprite = "PINV", Name = "Invulnerability", Message = "Invulnerability!", Kind = PowerupKind.Invulnerability, Seconds = 30f, Features = new[] { "Reflex", "IronSight" } });
            Add(new PowerupDef { DoomType = 2023, Sprite = "PSTR", Name = "Berserk", Message = "Berserk!", Kind = PowerupKind.Berserk, Seconds = 0f, Features = new[] { "Grip", "Bayonet" } });
            Add(new PowerupDef { DoomType = 2024, Sprite = "PINS", Name = "PartialInvisibility", Message = "Partial Invisibility", Kind = PowerupKind.Invisibility, Seconds = 60f, Features = new[] { "Laser" } });
            Add(new PowerupDef { DoomType = 2025, Sprite = "SUIT", Name = "RadiationSuit", Message = "Radiation Shielding Suit", Kind = PowerupKind.RadiationSuit, Seconds = 60f, Features = new[] { "RecoilMitigation" }, Mount = "Muzzle" }); // a muzzle brake
            Add(new PowerupDef { DoomType = 2026, Sprite = "PMAP", Name = "ComputerMap", Message = "Computer Area Map", Kind = PowerupKind.ComputerMap, Seconds = 0f, Features = new[] { "Magnification" } });
            Add(new PowerupDef { DoomType = 2045, Sprite = "PVIS", Name = "LightAmp", Message = "Light Amplification Visor", Kind = PowerupKind.LightAmp, Seconds = 120f, Features = new[] { "NightVision", "Illumination" } });
        }

        private static void Add(PowerupDef d) { ByType[d.DoomType] = d; All.Add(d); }
    }

    /// <summary>Doom's damaging floors (sector specials), checked every 32 tics while you stand on the floor.</summary>
    public struct FloorDamage
    {
        public int Damage;        // Doom health points per hit
        public bool SuitBlocks;   // the radiation suit stops it
        public bool SuitLeaks;    // ...except for a 5/256 chance per hit (the strongest floors)
        public bool ExitBelow11;  // E1M8: the level ends when your health drops to 10 or less

        public const float IntervalSeconds = 32f / 35f;

        /// <summary>The damage for a sector special, or false if it doesn't hurt.</summary>
        public static bool For(int special, out FloorDamage d)
        {
            d = new FloorDamage();
            switch (special)
            {
                case 7: d.Damage = 5; d.SuitBlocks = true; return true;                      // 5% (nukage)
                case 5: d.Damage = 10; d.SuitBlocks = true; return true;                     // 10% (slime)
                case 16:                                                                     // 20%
                case 4: d.Damage = 20; d.SuitBlocks = true; d.SuitLeaks = true; return true; // 20% + strobe
                case 11: d.Damage = 20; d.ExitBelow11 = true; return true;                   // 20%, exit when nearly dead
            }
            return false;
        }

        /// <summary>Damage dealt by one tick on this floor. <paramref name="random"/> is a Doom P_Random() value (0-255).</summary>
        public int Tick(bool suit, int random)
        {
            if (!suit || !SuitBlocks) return Damage;
            return SuitLeaks && random < 5 ? Damage : 0;
        }
    }

    /// <summary>Doom's exploding barrel (thing 2035) and its blast (A_Explode: 128 damage, falling off 1 per unit).</summary>
    public static class BarrelRules
    {
        public const int DoomType = 2035;
        public const int Health = 20;
        public const int BlastDamage = 128;
        public const int Radius = 10, Height = 42;

        /// <summary>Doom's blast damage at a given distance: distance is the larger of |dx|,|dy| (units), less the target's radius.</summary>
        public static int DamageAt(double dx, double dy, double targetRadius, int blast = BlastDamage)
        {
            double dist = Math.Max(Math.Abs(dx), Math.Abs(dy)) - targetRadius;
            if (dist < 0) dist = 0;
            int dmg = blast - (int)dist;
            return dmg > 0 ? dmg : 0;
        }
    }
}
