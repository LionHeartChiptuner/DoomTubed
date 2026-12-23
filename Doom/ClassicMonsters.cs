using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    public enum AttackKind { None, Hitscan, Projectile, Charge, SpawnSoul, VileFire }

    /// <summary>One state in a monster's animation: a sprite frame held for some tics, maybe fullbright, maybe acting.</summary>
    public struct FrameStep
    {
        public char Frame;
        public int Tics;        // -1 = hold forever (corpse)
        public bool Bright;
        public bool Action;     // fire / bite / charge on entering this step

        /// <summary>"E10,F8*!,E8": frame letter, tics, '*' fullbright, '!' action.</summary>
        public static FrameStep[] Parse(string s)
        {
            if (string.IsNullOrEmpty(s)) return new FrameStep[0];
            var parts = s.Split(',');
            var r = new FrameStep[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i].Trim();
                var st = new FrameStep { Frame = p[0] };
                int j = 1;
                while (j < p.Length && (char.IsDigit(p[j]) || p[j] == '-')) j++;
                st.Tics = int.Parse(p.Substring(1, j - 1));
                for (; j < p.Length; j++) { if (p[j] == '*') st.Bright = true; else if (p[j] == '!') st.Action = true; }
                r[i] = st;
            }
            return r;
        }
    }

    /// <summary>A monster's projectile (imp fireball, cacodemon ball, baron plasma, cyberdemon rocket).</summary>
    public sealed class ProjectileDef
    {
        public string Sprite;
        public string ExplodeSprite;  // null = same as Sprite
        public FrameStep[] Fly, Explode;
        public bool Homing;           // revenant: steers toward its target (half of them, as in Doom)
        public int Speed;         // units per tic
        public int DamageMul;     // damage = DamageMul * (1..8)
        public int Blast;         // radius damage (rockets: 128)
        public int Radius = 6;
        public string FireSound, HitSound;

        public static readonly ProjectileDef ImpBall = new ProjectileDef { Sprite = "BAL1", Fly = FrameStep.Parse("A4*,B4*"), Explode = FrameStep.Parse("C6*,D6*,E6*"), Speed = 10, DamageMul = 3, FireSound = "DSFIRSHT", HitSound = "DSFIRXPL" };
        public static readonly ProjectileDef CacoBall = new ProjectileDef { Sprite = "BAL2", Fly = FrameStep.Parse("A4*,B4*"), Explode = FrameStep.Parse("C6*,D6*,E6*"), Speed = 10, DamageMul = 5, FireSound = "DSFIRSHT", HitSound = "DSFIRXPL" };
        public static readonly ProjectileDef BaronBall = new ProjectileDef { Sprite = "BAL7", Fly = FrameStep.Parse("A4*,B4*"), Explode = FrameStep.Parse("C6*,D6*,E6*"), Speed = 15, DamageMul = 8, FireSound = "DSFIRSHT", HitSound = "DSFIRXPL" };
        public static readonly ProjectileDef Rocket = new ProjectileDef { Sprite = "MISL", Fly = FrameStep.Parse("A1*"), Explode = FrameStep.Parse("B8*,C6*,D4*"), Speed = 20, DamageMul = 20, Blast = 128, Radius = 11, FireSound = "DSRLAUNC", HitSound = "DSBAREXP" };
        public static readonly ProjectileDef FatShot = new ProjectileDef { Sprite = "MANF", ExplodeSprite = "MISL", Fly = FrameStep.Parse("A4*,B4*"), Explode = FrameStep.Parse("B8*,C6*,D4*"), Speed = 20, DamageMul = 8, FireSound = "DSFIRSHT", HitSound = "DSFIRXPL" };
        public static readonly ProjectileDef Tracer = new ProjectileDef { Sprite = "FATB", ExplodeSprite = "FBXP", Fly = FrameStep.Parse("A2*,B2*"), Explode = FrameStep.Parse("A8*,B6*,C4*"), Speed = 10, DamageMul = 10, Radius = 11, Homing = true, FireSound = "DSSKEATK", HitSound = "DSBAREXP" };
        public static readonly ProjectileDef Plasma = new ProjectileDef { Sprite = "APLS", ExplodeSprite = "APBX", Fly = FrameStep.Parse("A5*,B5*"), Explode = FrameStep.Parse("A5*,B5*,C5*,D5*,E5*"), Speed = 25, DamageMul = 5, Radius = 13, FireSound = "DSPLASMA", HitSound = "DSFIRXPL" };
    }

    /// <summary>A Doom monster drawn as its own sprites with Doom's behaviour (the "Classic" monster style).</summary>
    public sealed class ClassicDef
    {
        public int DoomType;
        public string Sprite;
        public int Health, Speed, ChaseTics, Radius, Height, PainChance;
        public bool Float, Shadow, NoCorpse;
        public FrameStep[] Look, Chase, Melee, Missile, Pain, Death, XDeath;
        public AttackKind Attack;
        public int Bullets;            // hitscan: bullets per shot
        public ProjectileDef Projectile;
        public int MeleeMul, MeleeDice; // melee damage = MeleeMul * (1..MeleeDice)
        public int ChargeMul = 3;      // lost soul: 3 * (1..8)
        public bool LongRange;         // cyberdemon / spider: shoots from further away
        public float[][] Volleys;      // projectile: yaw offsets (degrees) fired by the 1st, 2nd... action of an attack; null = sound only
        public bool MissileOnly;       // its missile attack never turns into a punch (revenant: separate fist attack)
        public int RefireFrom = -1;    // after an attack, keep firing from this step while the target is in sight...
        public int RefireStop;         // ...unless P_Random() < this (A_SpidRefire 10, A_CPosRefire 40)
        public bool NoRaise;           // an arch-vile can't bring it back
        public string[] SightSounds = new string[0];
        public string ActiveSound, PainSound = "DSPOPAIN", AttackSound, MeleeSound;
        public string[] DeathSounds = new string[0];

        public static readonly Dictionary<int, ClassicDef> ByType = new Dictionary<int, ClassicDef>();

        /// <summary>Monster speed in Doom units per second (A_Chase moves Speed units each chase step).</summary>
        public float UnitsPerSecond { get { return Speed * 35f / Math.Max(1, ChaseTics); } }

        static ClassicDef()
        {
            var poss = new[] { "DSPOSIT1", "DSPOSIT2", "DSPOSIT3" };
            var podth = new[] { "DSPODTH1", "DSPODTH2", "DSPODTH3" };
            Add(new ClassicDef
            {
                DoomType = 3004, Sprite = "POSS", Health = 20, Speed = 8, ChaseTics = 4, Radius = 20, Height = 56, PainChance = 200,
                Look = S("A10,B10"), Chase = S("A4,A4,B4,B4,C4,C4,D4,D4"), Missile = S("E10,F8*!,E8"), Pain = S("G3,G3"),
                Death = S("H5,I5,J5,K5,L-1"), XDeath = S("M5,N5,O5,P5,Q5,R5,S5,T5,U-1"),
                Attack = AttackKind.Hitscan, Bullets = 1, SightSounds = poss, ActiveSound = "DSPOSACT", AttackSound = "DSPISTOL", DeathSounds = podth
            });
            Add(new ClassicDef
            {
                DoomType = 9, Sprite = "SPOS", Health = 30, Speed = 8, ChaseTics = 3, Radius = 20, Height = 56, PainChance = 170,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3"), Missile = S("E10,F10*!,E10"), Pain = S("G3,G3"),
                Death = S("H5,I5,J5,K5,L-1"), XDeath = S("M5,N5,O5,P5,Q5,R5,S5,T5,U-1"),
                Attack = AttackKind.Hitscan, Bullets = 3, SightSounds = poss, ActiveSound = "DSPOSACT", AttackSound = "DSSHOTGN", DeathSounds = podth
            });
            Add(new ClassicDef
            {
                DoomType = 65, Sprite = "CPOS", Health = 70, Speed = 8, ChaseTics = 3, Radius = 20, Height = 56, PainChance = 170,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3"), Missile = S("E10,F4*!,E4*!,F4*!,E4*!,F4*!,E4*!"), Pain = S("G3,G3"),
                Death = S("H5,I5,J5,K5,L5,M5,N-1"), XDeath = S("O5,P5,Q5,R5,S5,T-1"),
                Attack = AttackKind.Hitscan, Bullets = 1, SightSounds = poss, ActiveSound = "DSPOSACT", AttackSound = "DSSHOTGN", DeathSounds = podth
            });
            Add(new ClassicDef
            {
                DoomType = 3001, Sprite = "TROO", Health = 60, Speed = 8, ChaseTics = 3, Radius = 20, Height = 56, PainChance = 200,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3"), Melee = S("E8,F8,G6!"), Missile = S("E8,F8,G6!"), Pain = S("H2,H2"),
                Death = S("I8,J8,K6,L6,M-1"), XDeath = S("N5,O5,P5,Q5,R5,S5,T5,U-1"),
                Attack = AttackKind.Projectile, Projectile = ProjectileDef.ImpBall, MeleeMul = 3, MeleeDice = 8,
                SightSounds = new[] { "DSBGSIT1", "DSBGSIT2" }, ActiveSound = "DSBGACT", MeleeSound = "DSCLAW", DeathSounds = new[] { "DSBGDTH1", "DSBGDTH2" }
            });
            var demon = new ClassicDef
            {
                DoomType = 3002, Sprite = "SARG", Health = 150, Speed = 10, ChaseTics = 2, Radius = 30, Height = 56, PainChance = 180,
                Look = S("A10,B10"), Chase = S("A2,A2,B2,B2,C2,C2,D2,D2"), Melee = S("E8,F8,G8!"), Pain = S("H2,H2"),
                Death = S("I8,J8,K4,L4,M4,N-1"), MeleeMul = 4, MeleeDice = 10,
                SightSounds = new[] { "DSSGTSIT" }, ActiveSound = "DSDMACT", PainSound = "DSDMPAIN", MeleeSound = "DSSGTATK", DeathSounds = new[] { "DSSGTDTH" }
            };
            Add(demon);
            var spectre = demon.Clone(); spectre.DoomType = 58; spectre.Shadow = true; Add(spectre);
            Add(new ClassicDef
            {
                DoomType = 3006, Sprite = "SKUL", Health = 100, Speed = 8, ChaseTics = 6, Radius = 16, Height = 56, PainChance = 256, Float = true, NoCorpse = true,
                Look = S("A10*,B10*"), Chase = S("A6*,B6*"), Missile = S("C10*,D4*!,C4*,D4*"), Pain = S("E3*,E3*"),
                Death = S("F6*,G6*,H6*,I6*,J6,K6"), Attack = AttackKind.Charge,
                ActiveSound = "DSDMACT", AttackSound = "DSSKLATK", PainSound = "DSDMPAIN", DeathSounds = new[] { "DSFIRXPL" }
            });
            Add(new ClassicDef
            {
                DoomType = 3005, Sprite = "HEAD", Health = 400, Speed = 8, ChaseTics = 3, Radius = 31, Height = 56, PainChance = 128, Float = true,
                Look = S("A10"), Chase = S("A3"), Melee = S("B5,C5,D5*!"), Missile = S("B5,C5,D5*!"), Pain = S("E3,E3,F6"),
                Death = S("G8,H8,I8,J8,K8,L-1"), Attack = AttackKind.Projectile, Projectile = ProjectileDef.CacoBall, MeleeMul = 10, MeleeDice = 6,
                SightSounds = new[] { "DSCACSIT" }, ActiveSound = "DSDMACT", PainSound = "DSDMPAIN", DeathSounds = new[] { "DSCACDTH" }
            });
            var baron = new ClassicDef
            {
                DoomType = 3003, Sprite = "BOSS", Health = 1000, Speed = 8, ChaseTics = 3, Radius = 24, Height = 64, PainChance = 50,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3"), Melee = S("E8,F8,G8!"), Missile = S("E8,F8,G8!"), Pain = S("H2,H2"),
                Death = S("I8,J8,K8,L8,M8,N8,O-1"), Attack = AttackKind.Projectile, Projectile = ProjectileDef.BaronBall, MeleeMul = 10, MeleeDice = 8,
                SightSounds = new[] { "DSBRSSIT" }, ActiveSound = "DSDMACT", PainSound = "DSDMPAIN", MeleeSound = "DSCLAW", DeathSounds = new[] { "DSBRSDTH" }
            };
            Add(baron);
            var knight = baron.Clone(); knight.DoomType = 69; knight.Sprite = "BOS2"; knight.Health = 500;
            knight.SightSounds = new[] { "DSKNTSIT" }; knight.DeathSounds = new[] { "DSKNTDTH" }; Add(knight);
            Add(new ClassicDef
            {
                DoomType = 16, Sprite = "CYBR", Health = 4000, Speed = 16, ChaseTics = 3, Radius = 40, Height = 110, PainChance = 20, LongRange = true,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3"), Missile = S("E6,F12*!,E12,F12*!,E12,F12*!"), Pain = S("G10"),
                Death = S("H10,I10,J10,K10,L10,M10,N10,O30,P-1"), Attack = AttackKind.Projectile, Projectile = ProjectileDef.Rocket,
                SightSounds = new[] { "DSCYBSIT" }, ActiveSound = "DSDMACT", PainSound = "DSDMPAIN", DeathSounds = new[] { "DSCYBDTH" }
            });
            // ---- DOOM II
            Add(new ClassicDef
            {
                DoomType = 84, Sprite = "SSWV", Health = 50, Speed = 8, ChaseTics = 3, Radius = 20, Height = 56, PainChance = 170,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3"), Missile = S("E10,F10,G4*!,F6,G4*!,F1"), Pain = S("H3,H3"),
                Death = S("I5,J5,K5,L5,M-1"), XDeath = S("N5,O5,P5,Q5,R5,S5,T5,U5,V-1"), RefireFrom = 1, RefireStop = 40,
                Attack = AttackKind.Hitscan, Bullets = 1, SightSounds = new[] { "DSSSSIT" }, ActiveSound = "DSPOSACT", AttackSound = "DSSHOTGN", DeathSounds = new[] { "DSSSDTH" }
            });
            Add(new ClassicDef
            {
                DoomType = 66, Sprite = "SKEL", Health = 300, Speed = 10, ChaseTics = 2, Radius = 20, Height = 56, PainChance = 100,
                Look = S("A10,B10"), Chase = S("A2,A2,B2,B2,C2,C2,D2,D2,E2,E2,F2,F2"), Melee = S("G6,H6,I6!"), Missile = S("J10*,K10!,K10"), Pain = S("L5,L5"),
                Death = S("L7,M7,N7,O7,P7,Q-1"), Attack = AttackKind.Projectile, Projectile = ProjectileDef.Tracer, MissileOnly = true, MeleeMul = 6, MeleeDice = 10,
                SightSounds = new[] { "DSSKESIT" }, ActiveSound = "DSSKEACT", MeleeSound = "DSSKEPCH", DeathSounds = new[] { "DSSKEDTH" }
            });
            Add(new ClassicDef
            {
                DoomType = 67, Sprite = "FATT", Health = 600, Speed = 8, ChaseTics = 4, Radius = 48, Height = 64, PainChance = 80,
                Look = S("A15,B15"), Chase = S("A4,A4,B4,B4,C4,C4,D4,D4,E4,E4,F4,F4"), Missile = S("G20!,H10*!,I5,G5,H10*!,I5,G5,H10*!,I5,G5"), Pain = S("J3,J3"),
                Death = S("K6,L6,M6,N6,O6,P6,Q6,R6,S6,T-1"), Attack = AttackKind.Projectile, Projectile = ProjectileDef.FatShot,
                Volleys = new[] { null, new[] { 0f, 11.25f }, new[] { 0f, -22.5f }, new[] { -5.625f, 5.625f } }, // A_FatAttack1-3 (FATSPREAD = 11.25°)
                SightSounds = new[] { "DSMANSIT" }, ActiveSound = "DSPOSACT", PainSound = "DSMNPAIN", AttackSound = "DSMANATK", DeathSounds = new[] { "DSMANDTH" }
            });
            Add(new ClassicDef
            {
                DoomType = 68, Sprite = "BSPI", Health = 500, Speed = 12, ChaseTics = 3, Radius = 64, Height = 64, PainChance = 128,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3,E3,E3,F3,F3"), Missile = S("A20*,G4*!,H4*"), Pain = S("I3,I3"),
                Death = S("J20,K7,L7,M7,N7,O7,P-1"), Attack = AttackKind.Projectile, Projectile = ProjectileDef.Plasma, RefireFrom = 1, RefireStop = 10,
                SightSounds = new[] { "DSBSPSIT" }, ActiveSound = "DSBSPACT", PainSound = "DSDMPAIN", DeathSounds = new[] { "DSBSPDTH" }
            });
            Add(new ClassicDef
            {
                DoomType = 71, Sprite = "PAIN", Health = 400, Speed = 8, ChaseTics = 3, Radius = 31, Height = 56, PainChance = 128, Float = true, NoCorpse = true, NoRaise = true,
                Look = S("A10"), Chase = S("A3,A3,B3,B3,C3,C3"), Missile = S("D5,E5,F5*,F1*!"), Pain = S("G6,G6"),
                Death = S("H8*,I8*,J8*,K8*,L8*!,M8*"), Attack = AttackKind.SpawnSoul,
                SightSounds = new[] { "DSPESIT" }, ActiveSound = "DSDMACT", PainSound = "DSPEPAIN", DeathSounds = new[] { "DSPEDTH" }
            });
            Add(new ClassicDef
            {
                DoomType = 64, Sprite = "VILE", Health = 700, Speed = 15, ChaseTics = 2, Radius = 20, Height = 56, PainChance = 10, NoRaise = true,
                Look = S("A10,B10"), Chase = S("A2,A2,B2,B2,C2,C2,D2,D2,E2,E2,F2,F2"),
                Missile = S("G10*!,H8*!,I8*,J8*,K8*,L8*,M8*,N8*,O8*!,P20*"), Pain = S("Q5,Q5"),
                Death = S("Q7,R7,S7,T7,U7,V7,W7,X5,Y5,Z-1"), Attack = AttackKind.VileFire,
                SightSounds = new[] { "DSVILSIT" }, ActiveSound = "DSVILACT", PainSound = "DSVIPAIN", DeathSounds = new[] { "DSVILDTH" }
            });
            Add(new ClassicDef
            {
                DoomType = 7, Sprite = "SPID", Health = 3000, Speed = 12, ChaseTics = 3, Radius = 128, Height = 100, PainChance = 40, LongRange = true,
                Look = S("A10,B10"), Chase = S("A3,A3,B3,B3,C3,C3,D3,D3,E3,E3,F3,F3"), Missile = S("A20,G4*!,H4*!,G4*!,H4*!,G4*!,H4*!"), Pain = S("I3,I3"),
                Death = S("J20,K10,L10,M10,N10,O10,P10,Q10,R10,S-1"), Attack = AttackKind.Hitscan, Bullets = 3,
                SightSounds = new[] { "DSSPISIT" }, ActiveSound = "DSDMACT", PainSound = "DSDMPAIN", AttackSound = "DSSHOTGN", DeathSounds = new[] { "DSSPIDTH" }
            });
            foreach (var t in new[] { 16, 7, 3006 }) ByType[t].NoRaise = true; // Doom gives these no raise state
        }

        /// <summary>The arch-vile's raise: the death animation played backwards (Doom's raisestates).</summary>
        public FrameStep[] Raise
        {
            get
            {
                if (_raise != null) return _raise;
                var r = new List<FrameStep>();
                for (int i = Death.Length - 2; i >= 0; i--) r.Add(new FrameStep { Frame = Death[i].Frame, Tics = 5 });
                if (r.Count == 0) r.Add(new FrameStep { Frame = Look[0].Frame, Tics = 5 });
                return _raise = r.ToArray();
            }
        }
        private FrameStep[] _raise;

        private static FrameStep[] S(string s) { return FrameStep.Parse(s); }
        private static void Add(ClassicDef d) { ByType[d.DoomType] = d; }
        private ClassicDef Clone() { return (ClassicDef)MemberwiseClone(); }

        /// <summary>Doom's P_CheckMissileRange odds: the chance (0-255 roll must be at least this) of NOT attacking at
        /// <paramref name="dist"/> units. Returns the threshold; attack if P_Random() &gt;= it.</summary>
        public int MissileThreshold(double dist)
        {
            double d = dist - 64;
            if (Melee == null) d -= 128;           // no melee: more eager to shoot
            if (DoomType == 64 && dist > 14 * 64) return 256; // arch-vile: only within 896 units
            if (DoomType == 66) { if (d < 196) return 256; d /= 2; } // revenant: punches up close, fires from further
            if (DoomType == 16 || DoomType == 7 || DoomType == 3006) d /= 2; // cyberdemon, spider, lost soul
            if (d < 0) d = 0;
            if (d > 200) d = 200;
            if (DoomType == 16 && d > 160) d = 160;
            return (int)d;
        }
    }

    /// <summary>Doom rules shared by classic monsters.</summary>
    public static class ClassicRules
    {
        public const int MeleeRange = 64;
        public const int PlayerRadius = 16;
        public const int MissileRange = 2048;      // hitscan reach (32 * 64 units)
        public const int ReactionTics = 8;         // a freshly woken monster can't shoot for this many chase steps
        public const float ThresholdSeconds = 100f / 35f; // BASETHRESHOLD: sticks with a new target this long

        /// <summary>One monster bullet's sideways spread in degrees: (P_Random() - P_Random()) &lt;&lt; 20 angle units
        /// (triangular, up to about ±22.4°), doubled-up with an extra &lt;&lt; 21 spread when the target is partially invisible.</summary>
        public static double SpreadDegrees(Random rng, bool invisible)
        {
            double unit = 360.0 / 4294967296.0;
            double a = (rng.Next(256) - rng.Next(256)) * unit * (1 << 20);
            if (invisible) a += (rng.Next(256) - rng.Next(256)) * unit * (1 << 21);
            return a;
        }

        /// <summary>Doom: a monster's missile never hurts its own kind (barons and hell knights count as one kind).</summary>
        public static bool SameSpecies(int typeA, int typeB)
        {
            if (typeA == typeB) return true;
            return (typeA == 3003 && typeB == 69) || (typeA == 69 && typeB == 3003);
        }

        /// <summary>Converting an H3VR hit (its energy, about joules for bullets) into Doom damage.</summary>
        public sealed class DamageTuning
        {
            public float NineMil = 10f;        // Doom points for a 9mm hit (~500 J): Doom's pistol does 5-15
            public float Curve = 0.5f;         // 1 = linear in energy, 0.5 = square root (big rounds don't one-shot barons)
            public float Explosive = 3f;       // multiplier for explosions
            public float Melee = 1f;           // multiplier for blades / blunt hits
            public const float NineMilJoules = 500f;
        }

        public enum HitKind { Bullet, Explosive, Melee, Other }

        /// <summary>Doom damage for an H3VR hit of <paramref name="energy"/>. With the default square-root curve a
        /// buckshot pellet (~280 J) does ~7 (nine pellets ≈ Doom's shotgun blast of 70), 5.56 ~18, 7.62 NATO ~26,
        /// .50 BMG ~60; a 9mm does exactly <see cref="DamageTuning.NineMil"/>.</summary>
        public static int HitDamage(float energy, HitKind kind, DamageTuning t)
        {
            if (energy <= 0f) return 0;
            double d = t.NineMil * Math.Pow(energy / DamageTuning.NineMilJoules, t.Curve);
            if (kind == HitKind.Explosive) d *= t.Explosive;
            else if (kind == HitKind.Melee) d *= t.Melee;
            return Math.Max(1, (int)Math.Round(d));
        }

        /// <summary>Doom's P_SpawnBlood: which BLUD frame a hit starts on (bigger hits splash more).</summary>
        public static char BloodStartFrame(int damage)
        {
            if (damage < 9) return 'A';
            if (damage <= 12) return 'B';
            return 'C';
        }

        /// <summary>Doom's P_CheckMeleeRange: centre distance under MELEERANGE - 20 + the target's radius.</summary>
        public static bool InMelee(double dist) { return dist < MeleeRange - 20 + PlayerRadius; }

        /// <summary>Monster hitscan damage per bullet: ((P_Random() % 5) + 1) * 3.</summary>
        public static int BulletDamage(Random rng) { return (rng.Next(256) % 5 + 1) * 3; }

        /// <summary>Whether one monster bullet hits a target of radius <paramref name="targetRadius"/> at <paramref name="dist"/>
        /// units: Doom spreads monster bullets by (P_Random() - P_Random()) * 2^20 angle units (about ±22.4°), doubled when
        /// the target is partially invisible.</summary>
        public static bool BulletHits(double dist, double targetRadius, bool invisible, Random rng)
        {
            double spreadDeg = (rng.Next(256) - rng.Next(256)) * (360.0 / 4294967296.0) * (1 << 20);
            if (invisible) spreadDeg += (rng.Next(256) - rng.Next(256)) * (360.0 / 4294967296.0) * (1 << 21);
            double half = Math.Atan2(targetRadius, Math.Max(1.0, dist)) * 180.0 / Math.PI;
            return Math.Abs(spreadDeg) <= half;
        }

        /// <summary>Doom's sprite rotation (1-8) for a monster facing <paramref name="facingDeg"/> seen from
        /// <paramref name="viewerToThingDeg"/> (the angle from the viewer to the monster).</summary>
        public static int Rotation(double viewerToThingDeg, double facingDeg)
        {
            double a = viewerToThingDeg - facingDeg + 202.5;
            a %= 360; if (a < 0) a += 360;
            return (int)(a / 45) + 1;
        }
    }

    /// <summary>Which sprite lump draws a frame from a given rotation (Doom's sprite naming: NAMEFR or NAMEFRFR).</summary>
    public sealed class SpriteIndex
    {
        public struct Entry { public string Lump; public bool Flip; }

        private readonly Dictionary<string, Entry[]> _frames = new Dictionary<string, Entry[]>(); // "POSSA" -> [8]

        public SpriteIndex(WadFile wad)
        {
            foreach (var l in wad.Between("S_START", "S_END"))
            {
                var n = l.Name;
                if (n.Length >= 6) Put(n.Substring(0, 4), n[4], n[5] - '0', n, false);
                if (n.Length >= 8) Put(n.Substring(0, 4), n[6], n[7] - '0', n, true);
            }
        }

        public int Count { get { return _frames.Count; } }

        private void Put(string prefix, char frame, int rot, string lump, bool flip)
        {
            string key = prefix + frame;
            Entry[] e;
            if (!_frames.TryGetValue(key, out e)) _frames[key] = e = new Entry[8];
            if (rot == 0) { for (int i = 0; i < 8; i++) e[i] = new Entry { Lump = lump, Flip = flip }; }
            else if (rot >= 1 && rot <= 8) e[rot - 1] = new Entry { Lump = lump, Flip = flip };
        }

        /// <summary>The lump for a frame at rotation 1-8; null if the WAD has no such frame.</summary>
        public bool TryGet(string prefix, char frame, int rotation, out Entry entry)
        {
            entry = new Entry();
            Entry[] e;
            if (!_frames.TryGetValue(prefix + frame, out e)) return false;
            entry = e[Math.Max(0, Math.Min(7, rotation - 1))];
            if (entry.Lump == null) { foreach (var x in e) if (x.Lump != null) { entry = x; break; } }
            return entry.Lump != null;
        }
    }

    /// <summary>Doom's noise alert (P_RecursiveSound): a gunshot carries through every connected sector whose opening
    /// isn't shut, but stops at the second sound-blocking line.</summary>
    public sealed class SoundFlood
    {
        private readonly int _sectors;
        private readonly List<int[]>[] _links; // sector -> (other sector, blocks sound 0/1)

        public SoundFlood(DoomMap map)
        {
            _sectors = map.Sectors.Count;
            _links = new List<int[]>[_sectors];
            for (int i = 0; i < _sectors; i++) _links[i] = new List<int[]>();
            foreach (var l in map.Linedefs)
            {
                if (l.Front < 0 || l.Back < 0 || !l.Has(Linedef.TwoSided)) continue;
                int a = map.Sidedefs[l.Front].Sector, b = map.Sidedefs[l.Back].Sector;
                if (a == b) continue;
                int block = l.Has(Linedef.BlockSound) ? 1 : 0;
                _links[a].Add(new[] { b, block });
                _links[b].Add(new[] { a, block });
            }
        }

        /// <summary>Sectors that hear a noise made in <paramref name="start"/>. <paramref name="open"/>(a, b) says whether
        /// the opening between two sectors is currently open (ceiling above floor on both sides).</summary>
        public bool[] Flood(int start, Func<int, int, bool> open)
        {
            var heard = new bool[_sectors];
            if (start < 0 || start >= _sectors) return heard;
            var level = new int[_sectors]; // 0 = not reached, 1 = reached clean, 2 = reached through one sound block
            var stack = new Stack<int[]>();
            stack.Push(new[] { start, 1 });
            while (stack.Count > 0)
            {
                var cur = stack.Pop();
                int sec = cur[0], lv = cur[1];
                if (level[sec] != 0 && level[sec] <= lv) continue;
                level[sec] = lv;
                heard[sec] = true;
                foreach (var link in _links[sec])
                {
                    if (!open(sec, link[0])) continue;
                    int next = lv + link[1];
                    if (next > 2) continue; // second sound block stops it
                    stack.Push(new[] { link[0], next });
                }
            }
            return heard;
        }
    }
}
