using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>What a Sosig template's weapons must be for it to stand in for a Doom monster.</summary>
    public enum WeaponClass { Any, Pistol, Shotgun, Melee }

    /// <summary>A monster's own weapon, as a pickup it can drop (the matching weapon slot's gun).</summary>
    public enum DropWeapon { None, Pistol, Shotgun, Chaingun }

    /// <summary>How a Doom monster is cast as an H3VR Sosig.</summary>
    public sealed class MonsterDef
    {
        public int DoomType;
        public string Name;          // also the config key
        public string[] Auto;        // SosigEnemyIDs tried in order when the config says "auto"
        public WeaponClass Weapons;  // required weapon class for the template (Any = no check)
        public bool PrimaryOnly;     // spawn with just the primary weapon (no backup guns / grenades)
        public float Toughness = 1f; // incoming damage is divided by this
        public bool Invisible;       // Spectre
        public int DropType;         // Doom item dropped on death (0 = none)
        public int DropAmount;
        public DropWeapon WeaponDrop;  // the gun it may also drop (its ammo drop always happens too)

        public static readonly List<MonsterDef> All = new List<MonsterDef>();
        public static readonly Dictionary<int, MonsterDef> ByType = new Dictionary<int, MonsterDef>();

        static MonsterDef()
        {
            // --- DOOM / Ultimate DOOM
            Add(3004, "Zombieman", WeaponClass.Pistol, 1f, true, 2007, 5,
                "M_Swat_Guard", "W_Grey_Guard", "W_Tan_Guard", "W_Green_Guard", "W_Brown_Guard", "J_Guard",
                "M_MercWiener_Guard", "M_GreaseGremlins_Guard", "M_Popsicles_Guard", "M_VeggieDawgs_Guard", "M_GrinchyGoobs_Guard",
                "MountainMeat_Pistol", "RWP_Prospector_Pistol", "Kolbasa_Scavenger_Pistols", "H_CivicErection_Pistol");
            Add(9, "ShotgunGuy", WeaponClass.Shotgun, 1f, true, 2008, 4,
                "MountainMeat_Shotgun", "RWP_Prospector_Shotgun", "RWP_Skulker_Shotgun", "Kolbasa_Scavenger_Shotguns",
                "MG_Soldier_LInfantry_Shotgun", "Comperator_Light_Tier2_Shotgun", "H_OberwurstSoldier_Shotgun", "Kolbasa_MercHeavy_Shotgun");
            Add(3001, "Imp", WeaponClass.Any, 1.5f, false, 0, 0,
                "W_Grey_Flamewiener", "J_Flamewiener", "W_Brown_Flamewiener", "Junkbot_Flamer", "W_Grey_Grenadier");
            Add(3002, "Demon", WeaponClass.Melee, 2f, true, 0, 0,
                "Bullshoot_Bullface_Melee", "H_BreadCrabZombie_Fast", "MountainMeat_Melee", "Comperator_Light_Tier1_Melee", "H_CivicErection_Melee");
            Add(58, "Spectre", WeaponClass.Melee, 2f, true, 0, 0,
                "Bullshoot_Bullface_Melee", "H_BreadCrabZombie_Fast", "MountainMeat_Melee", "Comperator_Light_Tier1_Melee", "H_CivicErection_Melee").Invisible = true;
            Add(3006, "LostSoul", WeaponClass.Any, 1f, false, 0, 0,
                "RW_Floater", "H_BreadCrabZombie_Fast", "RW_Prick");
            Add(3005, "Cacodemon", WeaponClass.Any, 3f, false, 0, 0,
                "RW_Spurter", "W_Grey_Grenadier", "J_Grenadier", "Comperator_Light_Tier5_M79");
            Add(3003, "BaronOfHell", WeaponClass.Any, 4f, false, 0, 0,
                "M_Swat_Heavy", "M_MercWiener_Heavy", "Kolbasa_MercHeavy_Rifle", "Comperator_Heavy_Tier4_Rifle", "W_Grey_HeavyRiflewiener");
            Add(16, "Cyberdemon", WeaponClass.Any, 10f, false, 0, 0,
                "W_Grey_Antitank", "Junkbot_Rocket", "Comperator_Medium_Tier5_RG6", "W_Green_Antitank");
            Add(7, "SpiderMastermind", WeaponClass.Any, 8f, false, 0, 0,
                "Comperator_Heavy_Tier5_Minigun", "W_Grey_Machinegunner", "Comperator_Heavy_Tier5_LMG", "J_Machinegunner");

            // --- DOOM II
            Add(65, "Chaingunner", WeaponClass.Any, 1.2f, false, 2007, 10,
                "W_Grey_Machinegunner", "J_Machinegunner", "Comperator_Medium_Tier5_LMG", "W_Green_Machinegunner");
            Add(84, "WolfensteinSS", WeaponClass.Any, 1f, false, 2007, 5, "J_Commando", "J_Riflewiener", "W_Grey_Riflewiener");
            Add(69, "HellKnight", WeaponClass.Any, 3f, false, 0, 0,
                "M_MercWiener_Heavy", "M_Swat_Heavy", "Kolbasa_MercHeavy_Rifle", "Comperator_Heavy_Tier4_Rifle");
            Add(66, "Revenant", WeaponClass.Any, 2.5f, false, 0, 0, "Junkbot_Rocket", "RW_Boner", "W_Grey_Antitank");
            Add(67, "Mancubus", WeaponClass.Any, 3.5f, false, 0, 0, "Junkbot_Flamer", "Junkbot_Heavy", "W_Grey_Flamewiener");
            Add(68, "Arachnotron", WeaponClass.Any, 3f, false, 0, 0, "Junkbot_Heavy", "Comperator_Heavy_Tier5_LMG", "W_Grey_Machinegunner");
            Add(71, "PainElemental", WeaponClass.Any, 3f, false, 0, 0, "RW_Floater", "RW_Spurter");
            Add(64, "ArchVile", WeaponClass.Any, 3.5f, false, 0, 0, "MG_Special_Telekine", "Kolbasa_Boss_Kotleta", "MG_Special_Boss");

            // The gun each gun-toting monster may drop, besides its usual ammo.
            ByType[3004].WeaponDrop = DropWeapon.Pistol;
            ByType[9].WeaponDrop = DropWeapon.Shotgun;
            ByType[65].WeaponDrop = DropWeapon.Chaingun;
            ByType[84].WeaponDrop = DropWeapon.Chaingun;
        }

        private static MonsterDef Add(int type, string name, WeaponClass w, float tough, bool primaryOnly, int drop, int dropAmount, params string[] auto)
        {
            var d = new MonsterDef
            {
                DoomType = type, Name = name, Weapons = w, Toughness = tough, PrimaryOnly = primaryOnly,
                DropType = drop, DropAmount = dropAmount, Auto = auto
            };
            All.Add(d);
            ByType[type] = d;
            return d;
        }
    }
}
