using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>Doom's armor (health lives in H3VR; it is passed in as a Doom percentage).</summary>
    public sealed class DoomPlayerStatus
    {
        public float Armor;      // 0..200
        public int ArmorClass;   // 0 none, 1 green (absorbs 1/3), 2 blue (absorbs 1/2)
        public readonly HashSet<DoorKey> Keys = new HashSet<DoorKey>(); // keycards/skulls held on this level
        public readonly HashSet<DoorKey> Skulls = new HashSet<DoorKey>(); // which of those were skull keys (the status bar shows them)

        public bool HasKey(DoorKey k) { return k == DoorKey.None || Keys.Contains(k); }
        public void ClearKeys() { if (Keys.Count == 0) return; Keys.Clear(); Skulls.Clear(); Raise(); }

        public event Action Changed;
        public void Raise() { var h = Changed; if (h != null) h(); }

        public void Reset() { Armor = 0; ArmorClass = 0; Keys.Clear(); Skulls.Clear(); Raise(); }

        /// <summary>Doom's armor absorption: returns how much of <paramref name="damage"/> the armor soaks up and
        /// spends the armor. <paramref name="damagePerArmorPoint"/> converts the hit's units into Doom armor points.</summary>
        public float Absorb(float damage, float damagePerArmorPoint)
        {
            if (ArmorClass == 0 || Armor <= 0f || damage <= 0f || damagePerArmorPoint <= 0f) return 0f;
            float saved = ArmorClass >= 2 ? damage / 2f : damage / 3f;
            float armorAsDamage = Armor * damagePerArmorPoint;
            if (saved >= armorAsDamage) { saved = armorAsDamage; Armor = 0f; ArmorClass = 0; }
            else Armor -= saved / damagePerArmorPoint;
            Raise();
            return saved;
        }
    }

    /// <summary>Doom keycards and skull keys (a skull opens the same doors as the card of its colour).</summary>
    public sealed class KeyDef
    {
        public int DoomType;
        public string Sprite;
        public string Name;
        public DoorKey Key;

        public static readonly Dictionary<int, KeyDef> ByType = new Dictionary<int, KeyDef>
        {
            { 5,  new KeyDef { DoomType = 5,  Sprite = "BKEY", Name = "blue keycard",   Key = DoorKey.Blue } },
            { 6,  new KeyDef { DoomType = 6,  Sprite = "YKEY", Name = "yellow keycard", Key = DoorKey.Yellow } },
            { 13, new KeyDef { DoomType = 13, Sprite = "RKEY", Name = "red keycard",    Key = DoorKey.Red } },
            { 38, new KeyDef { DoomType = 38, Sprite = "RSKU", Name = "red skull key",    Key = DoorKey.Red } },
            { 39, new KeyDef { DoomType = 39, Sprite = "YSKU", Name = "yellow skull key", Key = DoorKey.Yellow } },
            { 40, new KeyDef { DoomType = 40, Sprite = "BSKU", Name = "blue skull key",   Key = DoorKey.Blue } },
        };

        /// <summary>Doom: you pick a key up unless you already hold that colour.</summary>
        public bool Apply(DoomPlayerStatus st)
        {
            if (st.Keys.Contains(Key)) return false;
            st.Keys.Add(Key);
            if (Sprite.EndsWith("SKU")) st.Skulls.Add(Key);
            st.Raise();
            return true;
        }

        public static string ColorName(DoorKey k) { return k == DoorKey.Blue ? "blue" : k == DoorKey.Yellow ? "yellow" : k == DoorKey.Red ? "red" : ""; }
    }

    public enum ItemKind { Health, Armor, ArmorBonus, Megasphere }

    /// <summary>Doom's health and armor pickups.</summary>
    public sealed class ItemPickupDef
    {
        public int DoomType;
        public string Sprite;
        public string Name;
        public ItemKind Kind;
        public int Amount;      // health or armor points
        public int Cap;         // the most it can bring you to
        public int ArmorClass;
        public bool Always;     // picked up even if it does nothing (bonuses, spheres)
        public string Sound = "DSITEMUP";

        public static readonly Dictionary<int, ItemPickupDef> ByType = new Dictionary<int, ItemPickupDef>();

        static ItemPickupDef()
        {
            Add(new ItemPickupDef { DoomType = 2011, Sprite = "STIM", Name = "Stimpack", Kind = ItemKind.Health, Amount = 10, Cap = 100 });
            Add(new ItemPickupDef { DoomType = 2012, Sprite = "MEDI", Name = "Medikit", Kind = ItemKind.Health, Amount = 25, Cap = 100 });
            Add(new ItemPickupDef { DoomType = 2014, Sprite = "BON1", Name = "Health bonus", Kind = ItemKind.Health, Amount = 1, Cap = 200, Always = true });
            Add(new ItemPickupDef { DoomType = 2013, Sprite = "SOUL", Name = "Soulsphere", Kind = ItemKind.Health, Amount = 100, Cap = 200, Always = true, Sound = "DSGETPOW" });
            Add(new ItemPickupDef { DoomType = 2018, Sprite = "ARM1", Name = "Green armor", Kind = ItemKind.Armor, Amount = 100, ArmorClass = 1 });
            Add(new ItemPickupDef { DoomType = 2019, Sprite = "ARM2", Name = "Blue armor", Kind = ItemKind.Armor, Amount = 200, ArmorClass = 2 });
            Add(new ItemPickupDef { DoomType = 2015, Sprite = "BON2", Name = "Armor bonus", Kind = ItemKind.ArmorBonus, Amount = 1, Cap = 200, Always = true });
            Add(new ItemPickupDef { DoomType = 83, Sprite = "MEGA", Name = "Megasphere", Kind = ItemKind.Megasphere, Amount = 200, Always = true, Sound = "DSGETPOW" });
        }

        private static void Add(ItemPickupDef d) { ByType[d.DoomType] = d; }

        /// <summary>Doom's pickup rules. <paramref name="health"/> is the player's health as a Doom percentage
        /// (100 = normal max). Returns false if the item would do nothing and Doom leaves it on the floor.</summary>
        public bool Apply(DoomPlayerStatus st, ref float health)
        {
            switch (Kind)
            {
                case ItemKind.Health:
                    if (health >= Cap && !Always) return false;
                    health = Math.Max(health, Math.Min(Cap, health + Amount));
                    return true;

                case ItemKind.Armor:
                    if (st.Armor >= Amount) return false; // Doom: only if it would raise your armor
                    st.Armor = Amount; st.ArmorClass = ArmorClass; st.Raise();
                    return true;

                case ItemKind.ArmorBonus:
                    st.Armor = Math.Min(Cap, st.Armor + Amount);
                    if (st.ArmorClass == 0) st.ArmorClass = 1;
                    st.Raise();
                    return true;

                case ItemKind.Megasphere:
                    health = Math.Max(health, 200);
                    st.Armor = 200; st.ArmorClass = 2; st.Raise();
                    return true;
            }
            return false;
        }
    }
}

