using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    public enum TriggerKind { WalkOnce, WalkRepeat, SwitchOnce, SwitchRepeat }

    public enum TriggerAction { Floor, Door, Exit, Teleport }

    public enum DoorAction { OpenWaitClose, OpenStay, Close, CloseWaitOpen }

    /// <summary>A sector whose floor moves. Low/High bound every height any trigger can send it to.</summary>
    public sealed class FloorMoverInfo
    {
        public int Sector;
        public int Original; // doom units (the height the geometry is built at)
        public int Low, High;
    }

    /// <summary>A linedef that does something when walked over or touched (switch).</summary>
    public sealed class LineTrigger
    {
        public int Line;
        public int Special;
        public TriggerKind Kind;
        public TriggerAction Action;
        public readonly List<int> Sectors = new List<int>();

        // Floor
        public readonly Dictionary<int, int> FloorTarget = new Dictionary<int, int>();
        public bool Lift;
        public float Speed; // doom units / second (floors and doors)

        // Door
        public DoorAction Door;
        public DoorKey Key;

        // Exit
        public bool SecretExit;

        // Teleport (filled in by the geometry builder, which can locate sectors)
        public bool HasDest;
        public int DestX, DestY, DestAngle, DestFloor;
        /// <summary>125/126: only monsters teleport (the player walks over it).</summary>
        public bool MonsterOnly;
        /// <summary>Monsters can set this line off by walking over it. Doom's P_CrossSpecialLine allows only teleporters
        /// (39, 97, 125, 126), W1 door open (4) and the lifts (10 W1, 88 WR) for non-players.</summary>
        public bool MonstersUse
        {
            get
            {
                if (Action == TriggerAction.Teleport) return true;
                return IsWalk && (Special == 4 || Special == 10 || Special == 88);
            }
        }

        public bool IsSwitch { get { return Kind == TriggerKind.SwitchOnce || Kind == TriggerKind.SwitchRepeat; } }
        public bool IsWalk { get { return !IsSwitch; } }
        public bool Repeats { get { return Kind == TriggerKind.WalkRepeat || Kind == TriggerKind.SwitchRepeat; } }
    }

    /// <summary>Recognises the vanilla linedef specials we implement beyond manual doors.</summary>
    public static class Specials
    {
        private const float Floor1 = 1 * 35f, Floor4 = 4 * 35f, PlatSlow = 0.5f * 35f, Lift = 4 * 35f, TurboLift = 8 * 35f;
        private const float DoorNormal = 2 * 35f, DoorBlaze = 8 * 35f;

        private enum Dest { Lowest, Highest, HighestPlus8, LowestCeiling, LowestCeilingMinus8, NextHigher, RaiseBy, Lift }

        private struct FloorDef
        {
            public TriggerKind Kind; public Dest Dest; public float Speed; public int Amount;
            public FloorDef(TriggerKind k, Dest d, float s, int amount = 0) { Kind = k; Dest = d; Speed = s; Amount = amount; }
        }

        private struct DoorDef
        {
            public TriggerKind Kind; public DoorAction Action; public float Speed; public DoorKey Key;
            public DoorDef(TriggerKind k, DoorAction a, float s, DoorKey key = DoorKey.None) { Kind = k; Action = a; Speed = s; Key = key; }
        }

        private const TriggerKind W1 = TriggerKind.WalkOnce, WR = TriggerKind.WalkRepeat, S1 = TriggerKind.SwitchOnce, SR = TriggerKind.SwitchRepeat;

        private static readonly Dictionary<int, FloorDef> Floors = new Dictionary<int, FloorDef>
        {
            // Lifts (down, wait, back up)
            { 10, new FloorDef(W1, Dest.Lift, Lift) }, { 88, new FloorDef(WR, Dest.Lift, Lift) },
            { 21, new FloorDef(S1, Dest.Lift, Lift) }, { 62, new FloorDef(SR, Dest.Lift, Lift) },
            { 121, new FloorDef(W1, Dest.Lift, TurboLift) }, { 120, new FloorDef(WR, Dest.Lift, TurboLift) },
            { 122, new FloorDef(S1, Dest.Lift, TurboLift) }, { 123, new FloorDef(SR, Dest.Lift, TurboLift) },
            // Lower
            { 38, new FloorDef(W1, Dest.Lowest, Floor1) }, { 82, new FloorDef(WR, Dest.Lowest, Floor1) },
            { 23, new FloorDef(S1, Dest.Lowest, Floor1) }, { 60, new FloorDef(SR, Dest.Lowest, Floor1) },
            { 37, new FloorDef(W1, Dest.Lowest, Floor1) }, { 84, new FloorDef(WR, Dest.Lowest, Floor1) }, // (+ texture change, not done)
            { 19, new FloorDef(W1, Dest.Highest, Floor1) }, { 83, new FloorDef(WR, Dest.Highest, Floor1) },
            { 102, new FloorDef(S1, Dest.Highest, Floor1) }, { 45, new FloorDef(SR, Dest.Highest, Floor1) },
            { 36, new FloorDef(W1, Dest.HighestPlus8, Floor4) }, { 98, new FloorDef(WR, Dest.HighestPlus8, Floor4) },
            { 71, new FloorDef(S1, Dest.HighestPlus8, Floor4) }, { 70, new FloorDef(SR, Dest.HighestPlus8, Floor4) },
            // Raise to lowest ceiling (crush variants stop 8 short)
            { 5, new FloorDef(W1, Dest.LowestCeiling, Floor1) }, { 91, new FloorDef(WR, Dest.LowestCeiling, Floor1) },
            { 101, new FloorDef(S1, Dest.LowestCeiling, Floor1) }, { 64, new FloorDef(SR, Dest.LowestCeiling, Floor1) },
            { 24, new FloorDef(S1, Dest.LowestCeiling, Floor1) }, // G1 (shoot) -> touch
            { 56, new FloorDef(W1, Dest.LowestCeilingMinus8, Floor1) }, { 94, new FloorDef(WR, Dest.LowestCeilingMinus8, Floor1) },
            { 55, new FloorDef(S1, Dest.LowestCeilingMinus8, Floor1) }, { 65, new FloorDef(SR, Dest.LowestCeilingMinus8, Floor1) },
            // Raise to next higher floor
            { 18, new FloorDef(S1, Dest.NextHigher, Floor1) }, { 69, new FloorDef(SR, Dest.NextHigher, Floor1) },
            { 119, new FloorDef(W1, Dest.NextHigher, Floor1) }, { 128, new FloorDef(WR, Dest.NextHigher, Floor1) },
            { 130, new FloorDef(W1, Dest.NextHigher, Floor4) }, { 129, new FloorDef(WR, Dest.NextHigher, Floor4) },
            { 131, new FloorDef(S1, Dest.NextHigher, Floor4) }, { 132, new FloorDef(SR, Dest.NextHigher, Floor4) },
            { 20, new FloorDef(S1, Dest.NextHigher, PlatSlow) }, { 68, new FloorDef(SR, Dest.NextHigher, PlatSlow) },
            { 22, new FloorDef(W1, Dest.NextHigher, PlatSlow) }, { 95, new FloorDef(WR, Dest.NextHigher, PlatSlow) },
            { 47, new FloorDef(S1, Dest.NextHigher, PlatSlow) }, // G1 (shoot) -> touch
            // Raise by a fixed amount
            { 58, new FloorDef(W1, Dest.RaiseBy, Floor1, 24) }, { 92, new FloorDef(WR, Dest.RaiseBy, Floor1, 24) },
            { 59, new FloorDef(W1, Dest.RaiseBy, Floor1, 24) }, { 93, new FloorDef(WR, Dest.RaiseBy, Floor1, 24) },
            { 15, new FloorDef(S1, Dest.RaiseBy, PlatSlow, 24) }, { 66, new FloorDef(SR, Dest.RaiseBy, PlatSlow, 24) },
            { 14, new FloorDef(S1, Dest.RaiseBy, PlatSlow, 32) }, { 67, new FloorDef(SR, Dest.RaiseBy, PlatSlow, 32) },
        };

        private static readonly Dictionary<int, DoorDef> Doors = new Dictionary<int, DoorDef>
        {
            { 2, new DoorDef(W1, DoorAction.OpenStay, DoorNormal) }, { 3, new DoorDef(W1, DoorAction.Close, DoorNormal) },
            { 4, new DoorDef(W1, DoorAction.OpenWaitClose, DoorNormal) }, { 16, new DoorDef(W1, DoorAction.CloseWaitOpen, DoorNormal) },
            { 86, new DoorDef(WR, DoorAction.OpenStay, DoorNormal) }, { 75, new DoorDef(WR, DoorAction.Close, DoorNormal) },
            { 90, new DoorDef(WR, DoorAction.OpenWaitClose, DoorNormal) }, { 76, new DoorDef(WR, DoorAction.CloseWaitOpen, DoorNormal) },
            { 103, new DoorDef(S1, DoorAction.OpenStay, DoorNormal) }, { 50, new DoorDef(S1, DoorAction.Close, DoorNormal) },
            { 29, new DoorDef(S1, DoorAction.OpenWaitClose, DoorNormal) },
            { 61, new DoorDef(SR, DoorAction.OpenStay, DoorNormal) }, { 42, new DoorDef(SR, DoorAction.Close, DoorNormal) },
            { 63, new DoorDef(SR, DoorAction.OpenWaitClose, DoorNormal) },
            { 46, new DoorDef(SR, DoorAction.OpenStay, DoorNormal) }, // GR (shoot) -> touch
            // Blazing
            { 105, new DoorDef(WR, DoorAction.OpenWaitClose, DoorBlaze) }, { 106, new DoorDef(WR, DoorAction.OpenStay, DoorBlaze) },
            { 107, new DoorDef(WR, DoorAction.Close, DoorBlaze) }, { 108, new DoorDef(W1, DoorAction.OpenWaitClose, DoorBlaze) },
            { 109, new DoorDef(W1, DoorAction.OpenStay, DoorBlaze) }, { 110, new DoorDef(W1, DoorAction.Close, DoorBlaze) },
            { 111, new DoorDef(S1, DoorAction.OpenWaitClose, DoorBlaze) }, { 112, new DoorDef(S1, DoorAction.OpenStay, DoorBlaze) },
            { 113, new DoorDef(S1, DoorAction.Close, DoorBlaze) }, { 114, new DoorDef(SR, DoorAction.OpenWaitClose, DoorBlaze) },
            { 115, new DoorDef(SR, DoorAction.OpenStay, DoorBlaze) }, { 116, new DoorDef(SR, DoorAction.Close, DoorBlaze) },
            // Key-locked switches
            { 133, new DoorDef(S1, DoorAction.OpenStay, DoorBlaze, DoorKey.Blue) }, { 99, new DoorDef(SR, DoorAction.OpenStay, DoorBlaze, DoorKey.Blue) },
            { 135, new DoorDef(S1, DoorAction.OpenStay, DoorBlaze, DoorKey.Red) }, { 134, new DoorDef(SR, DoorAction.OpenStay, DoorBlaze, DoorKey.Red) },
            { 137, new DoorDef(S1, DoorAction.OpenStay, DoorBlaze, DoorKey.Yellow) }, { 136, new DoorDef(SR, DoorAction.OpenStay, DoorBlaze, DoorKey.Yellow) },
        };

        public static bool IsFloorSpecial(int special) { return Floors.ContainsKey(special); }
        public static bool IsRemoteDoorSpecial(int special) { return Doors.ContainsKey(special); }

        public static bool IsHandled(int special)
        {
            return Floors.ContainsKey(special) || Doors.ContainsKey(special) || special == 11 || special == 51 || special == 52 ||
                   special == 124 || special == 39 || special == 97;
        }

        /// <summary>Finds floor movers and every trigger line (floors, remote doors, exits, teleporters).</summary>
        public static void Analyze(DoomMap m, out List<FloorMoverInfo> movers, out List<LineTrigger> triggers)
        {
            movers = new List<FloorMoverInfo>();
            triggers = new List<LineTrigger>();
            var bySector = new Dictionary<int, FloorMoverInfo>();

            for (int li = 0; li < m.Linedefs.Count; li++)
            {
                var l = m.Linedefs[li];
                FloorDef fd; DoorDef dd;

                if (l.Special == 11 || l.Special == 51)
                    triggers.Add(new LineTrigger { Line = li, Special = l.Special, Kind = S1, Action = TriggerAction.Exit, SecretExit = l.Special == 51 });
                else if (l.Special == 52 || l.Special == 124)
                    triggers.Add(new LineTrigger { Line = li, Special = l.Special, Kind = W1, Action = TriggerAction.Exit, SecretExit = l.Special == 124 });
                else if ((l.Special == 39 || l.Special == 97 || l.Special == 125 || l.Special == 126) && l.Tag != 0)
                    triggers.Add(new LineTrigger { Line = li, Special = l.Special, Kind = l.Special == 39 || l.Special == 125 ? W1 : WR, Action = TriggerAction.Teleport,
                                                   MonsterOnly = l.Special == 125 || l.Special == 126 });
                else if (l.Tag != 0 && Doors.TryGetValue(l.Special, out dd))
                {
                    var t = new LineTrigger { Line = li, Special = l.Special, Kind = dd.Kind, Action = TriggerAction.Door, Door = dd.Action, Speed = dd.Speed, Key = dd.Key };
                    for (int si = 0; si < m.Sectors.Count; si++) if (m.Sectors[si].Tag == l.Tag) t.Sectors.Add(si);
                    if (t.Sectors.Count > 0) triggers.Add(t);
                }
                else if (l.Tag != 0 && Floors.TryGetValue(l.Special, out fd))
                {
                    var t = new LineTrigger { Line = li, Special = l.Special, Kind = fd.Kind, Action = TriggerAction.Floor, Speed = fd.Speed, Lift = fd.Dest == Dest.Lift };
                    for (int si = 0; si < m.Sectors.Count; si++)
                    {
                        if (m.Sectors[si].Tag != l.Tag) continue;
                        var s = m.Sectors[si];
                        int target = FloorTarget(m, si, fd);
                        if (target == s.Floor) continue;
                        FloorMoverInfo mv;
                        if (!bySector.TryGetValue(si, out mv))
                        {
                            mv = new FloorMoverInfo { Sector = si, Original = s.Floor, Low = s.Floor, High = s.Floor };
                            bySector[si] = mv;
                            movers.Add(mv);
                        }
                        mv.Low = Math.Min(mv.Low, target);
                        mv.High = Math.Max(mv.High, target);
                        t.Sectors.Add(si);
                        t.FloorTarget[si] = target;
                    }
                    if (t.Sectors.Count > 0) triggers.Add(t);
                }
            }
        }

        private static int FloorTarget(DoomMap m, int si, FloorDef fd)
        {
            var s = m.Sectors[si];
            switch (fd.Dest)
            {
                case Dest.Lift:
                case Dest.Lowest: return Math.Min(s.Floor, LowestNeighborFloor(m, si));
                case Dest.Highest: return Math.Min(s.Floor, HighestNeighborFloor(m, si));
                case Dest.HighestPlus8:
                    {
                        int h = HighestNeighborFloor(m, si);
                        return Math.Min(s.Floor, h != s.Floor ? h + 8 : h);
                    }
                case Dest.LowestCeiling: return Math.Max(s.Floor, Math.Min(s.Ceiling, LowestNeighborCeiling(m, si)));
                case Dest.LowestCeilingMinus8: return Math.Max(s.Floor, Math.Min(s.Ceiling, LowestNeighborCeiling(m, si)) - 8);
                case Dest.NextHigher: return Math.Max(s.Floor, NextHigherNeighborFloor(m, si));
                case Dest.RaiseBy: return Math.Min(s.Floor + fd.Amount, s.Ceiling);
            }
            return s.Floor;
        }

        public static int LowestNeighborFloor(DoomMap m, int sec)
        {
            int best = int.MaxValue;
            foreach (int n in Neighbors(m, sec)) best = Math.Min(best, m.Sectors[n].Floor);
            return best == int.MaxValue ? m.Sectors[sec].Floor : best;
        }

        public static int HighestNeighborFloor(DoomMap m, int sec)
        {
            int best = -32000;
            foreach (int n in Neighbors(m, sec)) best = Math.Max(best, m.Sectors[n].Floor);
            return best == -32000 ? m.Sectors[sec].Floor : best;
        }

        public static int LowestNeighborCeiling(DoomMap m, int sec)
        {
            int best = int.MaxValue;
            foreach (int n in Neighbors(m, sec)) best = Math.Min(best, m.Sectors[n].Ceiling);
            return best == int.MaxValue ? m.Sectors[sec].Ceiling : best;
        }

        public static int NextHigherNeighborFloor(DoomMap m, int sec)
        {
            int cur = m.Sectors[sec].Floor, best = int.MaxValue;
            foreach (int n in Neighbors(m, sec)) { int f = m.Sectors[n].Floor; if (f > cur && f < best) best = f; }
            return best == int.MaxValue ? cur : best;
        }

        public static IEnumerable<int> Neighbors(DoomMap m, int sec)
        {
            var seen = new HashSet<int>();
            foreach (var l in m.Linedefs)
            {
                if (l.Front < 0 || l.Back < 0) continue;
                int a = m.Sidedefs[l.Front].Sector, b = m.Sidedefs[l.Back].Sector;
                int o = a == sec ? b : b == sec ? a : -1;
                if (o >= 0 && o != sec && seen.Add(o)) yield return o;
            }
        }

        // ------------------------------------------------------------------ map progression

        private static readonly int[] SecretReturnDoom1 = { 4, 6, 7, 3 }; // E1M9 -> E1M4, E2M9 -> E2M6, E3M9 -> E3M7, E4M9 -> E4M3

        /// <summary>The map Doom goes to after <paramref name="map"/>, or null at the end of the game.</summary>
        public static string NextMap(string map, bool secret, ICollection<string> available)
        {
            map = map.ToUpperInvariant();
            string next = null;
            if (map.Length == 4 && map[0] == 'E' && map[2] == 'M')
            {
                int e = map[1] - '0', mm = map[3] - '0';
                if (secret) next = "E" + e + "M9";
                else if (mm == 9) next = e >= 1 && e <= 4 ? "E" + e + "M" + SecretReturnDoom1[e - 1] : null;
                else if (mm == 8) next = "E" + (e + 1) + "M1"; // end of episode: on to the next one if this WAD has it
                else next = "E" + e + "M" + (mm + 1);
            }
            else if (map.StartsWith("MAP"))
            {
                int n;
                try { n = int.Parse(map.Substring(3)); } catch { return null; }
                int to;
                if (secret) to = n == 15 ? 31 : n == 31 ? 32 : n + 1;
                else to = n == 31 || n == 32 ? 16 : n + 1;
                next = "MAP" + to.ToString("00");
            }
            return next != null && available.Contains(next) ? next : null;
        }
    }
}
