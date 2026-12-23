using System;
using System.Collections.Generic;
using System.IO;

namespace DoomLoader.Doom
{
    public struct Vertex { public double X, Y; }

    public sealed class Thing
    {
        public int X, Y, Angle, Type, Flags;
    }

    public sealed class Linedef
    {
        public int V1, V2, Flags, Special, Tag;
        public int Front = -1, Back = -1; // sidedef indices, -1 = none

        public const int Blocking = 0x0001;
        public const int BlockMonsters = 0x0002;
        public const int TwoSided = 0x0004;
        public const int UpperUnpegged = 0x0008;
        public const int LowerUnpegged = 0x0010;
        public const int Secret = 0x0020;
        public const int BlockSound = 0x0040;
        public const int NeverOnMap = 0x0080;
        public const int AlwaysOnMap = 0x0100;

        public bool Has(int flag) { return (Flags & flag) != 0; }
    }

    public sealed class Sidedef
    {
        public int XOffset, YOffset;
        public string Upper, Lower, Middle;
        public int Sector;
    }

    public sealed class Sector
    {
        public int Floor, Ceiling;
        public string FloorTex, CeilingTex;
        public int Light, Special, Tag;
        public bool CeilingIsSky { get { return CeilingTex == "F_SKY1"; } }
        public bool FloorIsSky { get { return FloorTex == "F_SKY1"; } }
    }

    public sealed class Seg
    {
        public int V1, V2, Angle, Linedef, Direction, Offset;
    }

    public sealed class Subsector
    {
        public int SegCount, FirstSeg;
    }

    public sealed class Node
    {
        public int X, Y, DX, DY;
        public int RightChild, LeftChild; // bit 0x8000 = subsector
        public const int SubsectorBit = 0x8000;
    }

    /// <summary>A vanilla Doom-format map (with prebuilt NODES). UDMF/Hexen formats are not supported yet.</summary>
    public sealed class DoomMap
    {
        public string Name;
        public readonly List<Thing> Things = new List<Thing>();
        public readonly List<Linedef> Linedefs = new List<Linedef>();
        public readonly List<Sidedef> Sidedefs = new List<Sidedef>();
        public readonly List<Vertex> Vertices = new List<Vertex>();
        public readonly List<Seg> Segs = new List<Seg>();
        public readonly List<Subsector> Subsectors = new List<Subsector>();
        public readonly List<Node> Nodes = new List<Node>();
        public readonly List<Sector> Sectors = new List<Sector>();

        public static DoomMap Load(WadFile wad, string mapName)
        {
            mapName = mapName.ToUpperInvariant();
            int marker = -1;
            for (int i = wad.Lumps.Count - 1; i >= 0; i--)
                if (wad.Lumps[i].Name == mapName) { marker = i; break; }
            if (marker < 0) throw new InvalidOperationException("Map " + mapName + " not found in " + wad.Path);

            // Gather the map's lumps (they follow the marker until the next non-map lump).
            var lumps = new Dictionary<string, byte[]>();
            string[] known = { "THINGS", "LINEDEFS", "SIDEDEFS", "VERTEXES", "SEGS", "SSECTORS", "NODES", "SECTORS", "REJECT", "BLOCKMAP", "BEHAVIOR", "TEXTMAP" };
            for (int i = marker + 1; i < wad.Lumps.Count; i++)
            {
                var l = wad.Lumps[i];
                if (Array.IndexOf(known, l.Name) < 0) break;
                lumps[l.Name] = wad.Read(l);
            }
            if (lumps.ContainsKey("TEXTMAP")) throw new NotSupportedException(mapName + " is a UDMF map; only vanilla/Boom format is supported.");
            if (lumps.ContainsKey("BEHAVIOR")) throw new NotSupportedException(mapName + " is a Hexen-format map; only vanilla/Boom format is supported.");
            foreach (var req in new[] { "THINGS", "LINEDEFS", "SIDEDEFS", "VERTEXES", "SECTORS" })
                if (!lumps.ContainsKey(req)) throw new InvalidOperationException(mapName + " is missing lump " + req);

            var m = new DoomMap { Name = mapName };

            var d = lumps["VERTEXES"];
            for (int o = 0; o + 4 <= d.Length; o += 4)
                m.Vertices.Add(new Vertex { X = S16(d, o), Y = S16(d, o + 2) });

            d = lumps["SECTORS"];
            for (int o = 0; o + 26 <= d.Length; o += 26)
                m.Sectors.Add(new Sector
                {
                    Floor = S16(d, o), Ceiling = S16(d, o + 2),
                    FloorTex = WadFile.ReadName(d, o + 4), CeilingTex = WadFile.ReadName(d, o + 12),
                    Light = S16(d, o + 20), Special = S16(d, o + 22), Tag = S16(d, o + 24)
                });

            d = lumps["SIDEDEFS"];
            for (int o = 0; o + 30 <= d.Length; o += 30)
                m.Sidedefs.Add(new Sidedef
                {
                    XOffset = S16(d, o), YOffset = S16(d, o + 2),
                    Upper = WadFile.ReadName(d, o + 4), Lower = WadFile.ReadName(d, o + 12), Middle = WadFile.ReadName(d, o + 20),
                    Sector = U16(d, o + 28)
                });

            d = lumps["LINEDEFS"];
            for (int o = 0; o + 14 <= d.Length; o += 14)
            {
                int f = U16(d, o + 10), b = U16(d, o + 12);
                m.Linedefs.Add(new Linedef
                {
                    V1 = U16(d, o), V2 = U16(d, o + 2), Flags = U16(d, o + 4), Special = U16(d, o + 6), Tag = S16(d, o + 8),
                    Front = f == 0xFFFF ? -1 : f, Back = b == 0xFFFF ? -1 : b
                });
            }

            d = lumps["THINGS"];
            for (int o = 0; o + 10 <= d.Length; o += 10)
                m.Things.Add(new Thing { X = S16(d, o), Y = S16(d, o + 2), Angle = S16(d, o + 4), Type = U16(d, o + 6), Flags = U16(d, o + 8) });

            byte[] segs, ssec, nodes;
            if (lumps.TryGetValue("SEGS", out segs))
                for (int o = 0; o + 12 <= segs.Length; o += 12)
                    m.Segs.Add(new Seg { V1 = U16(segs, o), V2 = U16(segs, o + 2), Angle = S16(segs, o + 4), Linedef = U16(segs, o + 6), Direction = S16(segs, o + 8), Offset = S16(segs, o + 10) });
            if (lumps.TryGetValue("SSECTORS", out ssec))
                for (int o = 0; o + 4 <= ssec.Length; o += 4)
                    m.Subsectors.Add(new Subsector { SegCount = U16(ssec, o), FirstSeg = U16(ssec, o + 2) });
            if (lumps.TryGetValue("NODES", out nodes))
                for (int o = 0; o + 28 <= nodes.Length; o += 28)
                    m.Nodes.Add(new Node { X = S16(nodes, o), Y = S16(nodes, o + 2), DX = S16(nodes, o + 4), DY = S16(nodes, o + 6), RightChild = U16(nodes, o + 24), LeftChild = U16(nodes, o + 26) });

            if (m.Subsectors.Count == 0 || m.Segs.Count == 0)
                throw new NotSupportedException(mapName + " has no nodes built (SEGS/SSECTORS missing). Run it through a node builder first.");

            m.CheckNodes();
            return m;
        }

        /// <summary>The nodes must be a tree over real subsectors: one that loops back or never ends would hang the build.</summary>
        private void CheckNodes()
        {
            if (Nodes.Count == 0) return;
            var seen = new bool[Nodes.Count];
            var todo = new Stack<KeyValuePair<int, int>>();
            todo.Push(new KeyValuePair<int, int>(Nodes.Count - 1, 1));
            while (todo.Count > 0)
            {
                var at = todo.Pop();
                int i = at.Key;
                bool leaf = (i & Node.SubsectorBit) != 0;
                if (leaf ? (i & ~Node.SubsectorBit) >= Subsectors.Count : i >= Nodes.Count || seen[i] || at.Value > Limits.NodeDepth)
                    throw new InvalidOperationException(Name + " has damaged nodes. Run it through a node builder.");
                if (leaf) continue;
                seen[i] = true;
                todo.Push(new KeyValuePair<int, int>(Nodes[i].RightChild, at.Value + 1));
                todo.Push(new KeyValuePair<int, int>(Nodes[i].LeftChild, at.Value + 1));
            }
        }

        /// <summary>Sector a sidedef index belongs to, or null.</summary>
        public Sector SideSector(int side) { return side < 0 ? null : Sectors[Sidedefs[side].Sector]; }

        public int SubsectorSector(int ss)
        {
            var s = Segs[Subsectors[ss].FirstSeg];
            var l = Linedefs[s.Linedef];
            int side = s.Direction == 0 ? l.Front : l.Back;
            if (side < 0) side = l.Front;
            return Sidedefs[side].Sector;
        }

        public Thing FindPlayerStart(int player = 1)
        {
            foreach (var t in Things) if (t.Type == player) return t;
            return null;
        }

        private static int S16(byte[] d, int o) { return (short)(d[o] | (d[o + 1] << 8)); }
        private static int U16(byte[] d, int o) { return d[o] | (d[o + 1] << 8); }
    }
}

