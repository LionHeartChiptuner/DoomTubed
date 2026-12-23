using System;
using System.Collections.Generic;

namespace DoomLoader.Doom
{
    /// <summary>Unity-space vector (x right, y up, z forward). Kept Unity-free so it can be unit tested.</summary>
    public struct V3
    {
        public float X, Y, Z;
        public V3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 Cross(V3 a, V3 b) { return new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
        public static float Dot(V3 a, V3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
    }

    public struct V2
    {
        public float U, V;
        public V2(float u, float v) { U = u; V = v; }
    }

    /// <summary>A batch of triangles sharing one material (texture + light level). Max ~64k verts (Unity 5.6 16-bit indices).</summary>
    public sealed class Surface
    {
        public const int MaxVerts = 64000;
        public string Texture;
        public bool IsFlat;
        public bool Masked;
        public int Light;
        public int Line = -1; // >= 0: a switch line's own surface (so its texture can flip SW1 <-> SW2)
        public readonly List<V3> Verts = new List<V3>();
        public readonly List<V2> Uvs = new List<V2>();
        public readonly List<int> Tris = new List<int>();
    }

    public sealed class CollisionChunk
    {
        /// <summary>Blocks bodies (you, monsters) but not shots: Doom's impassable lines through open space (cage bars, fences).</summary>
        public bool BlockOnly;
        public readonly List<V3> Verts = new List<V3>();
        public readonly List<int> Tris = new List<int>();
    }

    /// <summary>Geometry that moves together. Owner -1 = static world; otherwise a sector index (door/lift).</summary>
    public sealed class GeometryGroup
    {
        public int OwnerSector = -1;
        public bool IsFloor;            // true: a moving floor (lift / lowering floor); false: door ceiling or static
        public string Name = "Static";
        public readonly List<Surface> Surfaces = new List<Surface>();
        public readonly List<CollisionChunk> Collision = new List<CollisionChunk>();
        private readonly Dictionary<string, Surface> _open = new Dictionary<string, Surface>();

        public Surface Get(string tex, bool flat, int light, bool masked, int extraVerts, int line = -1)
        {
            string key = tex + "|" + flat + "|" + light + "|" + masked + "|" + line;
            Surface s;
            if (!_open.TryGetValue(key, out s) || s.Verts.Count + extraVerts > Surface.MaxVerts)
            {
                s = new Surface { Texture = tex, IsFlat = flat, Light = light, Masked = masked, Line = line };
                Surfaces.Add(s);
                _open[key] = s;
            }
            return s;
        }

        public CollisionChunk GetCollision(int extraVerts, bool blockOnly = false)
        {
            for (int i = Collision.Count - 1; i >= 0; i--)
                if (Collision[i].BlockOnly == blockOnly && Collision[i].Verts.Count + extraVerts <= Surface.MaxVerts) return Collision[i];
            var c = new CollisionChunk { BlockOnly = blockOnly };
            Collision.Add(c);
            return c;
        }
    }

    public enum DoorKey { None, Blue, Yellow, Red }

    public sealed class DoorInfo
    {
        public int Sector;
        public int ClosedCeiling;   // doom units: the height the door geometry is built at (= InitialCeiling)
        public int InitialCeiling;  // doom units: ceiling height at map start
        public int FloorHeight;     // doom units: where the door closes to
        public int OpenCeiling;     // doom units
        public bool Remote;         // opened by switches / walk-over lines rather than by walking up to it
        public float Speed;         // doom units per second
        public bool StayOpen;
        public DoorKey Key;
        public readonly List<int> TriggerLines = new List<int>();
        public readonly HashSet<int> SecretLines = new HashSet<int>(); // secret-flagged: open by touching the wall, not by walking up
    }

    public sealed class LevelGeometry
    {
        public readonly List<GeometryGroup> Groups = new List<GeometryGroup>();
        public readonly List<DoorInfo> Doors = new List<DoorInfo>();
        public List<FloorMoverInfo> FloorMovers = new List<FloorMoverInfo>();
        public List<LineTrigger> Triggers = new List<LineTrigger>();
        public V3 PlayerStart;
        public float PlayerStartAngleDeg; // Doom angle: 0 = east, counter-clockwise
        public float MinY, MaxY;
        public float MetersPerUnit;
        public int SubsectorPolys, SkippedSubsectors;
    }

    /// <summary>Converts a DoomMap into renderable / collidable triangle soup.</summary>
    public sealed class LevelGeometryBuilder
    {
        private struct D2
        {
            public double X, Y;
            public D2(double x, double y) { X = x; Y = y; }
        }

        private readonly DoomMap _map;
        private readonly DoomTextures _tex;
        private readonly float _s; // meters per doom unit
        private readonly Dictionary<int, GeometryGroup> _groups = new Dictionary<int, GeometryGroup>();
        private readonly Dictionary<int, DoorInfo> _doorBySector = new Dictionary<int, DoorInfo>();
        private readonly Dictionary<int, FloorMoverInfo> _floorBySector = new Dictionary<int, FloorMoverInfo>();
        private readonly HashSet<int> _switchLines = new HashSet<int>();
        private int _curLine = -1;
        private LevelGeometry _out;

        public LevelGeometryBuilder(DoomMap map, DoomTextures textures, float metersPerUnit)
        {
            _map = map; _tex = textures; _s = metersPerUnit;
        }

        public LevelGeometry Build()
        {
            _out = new LevelGeometry { MetersPerUnit = _s };
            Group(-1);
            FindDoors();
            List<FloorMoverInfo> movers; List<LineTrigger> triggers;
            Specials.Analyze(_map, out movers, out triggers);
            _out.FloorMovers = movers; _out.Triggers = triggers;
            foreach (var mv in movers) { _floorBySector[mv.Sector] = mv; FloorGroup(mv.Sector); }
            foreach (var t in triggers)
            {
                if (t.IsSwitch) _switchLines.Add(t.Line);
                if (t.Action == TriggerAction.Door) foreach (int sec in t.Sectors) AddRemoteDoor(sec);
                if (t.Action == TriggerAction.Teleport) FindTeleportDest(t);
            }
            BuildFlats();
            BuildWalls();

            var start = _map.FindPlayerStart(1);
            if (start != null)
            {
                int sec = SectorAt(start.X, start.Y);
                double z = sec >= 0 ? _map.Sectors[sec].Floor : 0;
                _out.PlayerStart = P(start.X, start.Y, z);
                _out.PlayerStartAngleDeg = start.Angle;
            }

            _out.MinY = float.MaxValue; _out.MaxY = float.MinValue;
            foreach (var s in _map.Sectors)
            {
                _out.MinY = Math.Min(_out.MinY, s.Floor * _s);
                _out.MaxY = Math.Max(_out.MaxY, s.Ceiling * _s);
            }
            return _out;
        }

        private GeometryGroup Group(int owner)
        {
            GeometryGroup g;
            if (!_groups.TryGetValue(owner, out g))
            {
                g = new GeometryGroup { OwnerSector = owner, Name = owner < 0 ? "Static" : "Sector_" + owner };
                _groups[owner] = g;
                _out.Groups.Add(g);
            }
            return g;
        }

        private const int FloorKey = 1 << 20;

        /// <summary>Group for a moving floor (separate from a door group on the same sector).</summary>
        private GeometryGroup FloorGroup(int sector)
        {
            GeometryGroup g;
            if (!_groups.TryGetValue(sector + FloorKey, out g))
            {
                g = new GeometryGroup { OwnerSector = sector, IsFloor = true, Name = "Floor_" + sector };
                _groups[sector + FloorKey] = g;
                _out.Groups.Add(g);
            }
            return g;
        }

        // Doom (x, y, z-up) -> Unity (x, y-up, z-forward)
        private V3 P(double x, double y, double z) { return new V3((float)(x * _s), (float)(z * _s), (float)(y * _s)); }

        // ------------------------------------------------------------------ doors

        private void FindDoors()
        {
            for (int i = 0; i < _map.Linedefs.Count; i++)
            {
                var l = _map.Linedefs[i];
                float speed; bool stay; DoorKey key;
                if (!ManualDoor(l.Special, out speed, out stay, out key) || l.Back < 0) continue;
                int sec = _map.Sidedefs[l.Back].Sector;
                DoorInfo d;
                if (!_doorBySector.TryGetValue(sec, out d))
                {
                    var s = _map.Sectors[sec];
                    d = new DoorInfo
                    {
                        Sector = sec, ClosedCeiling = s.Ceiling, InitialCeiling = s.Ceiling, FloorHeight = s.Floor, Speed = speed, StayOpen = stay, Key = key,
                        OpenCeiling = LowestNeighborCeiling(sec) - 4
                    };
                    if (d.OpenCeiling <= s.Floor) continue; // nonsense door, keep static
                    _doorBySector[sec] = d;
                    _out.Doors.Add(d);
                    Group(sec);
                }
                d.TriggerLines.Add(i);
                if (l.Has(Linedef.Secret)) d.SecretLines.Add(i);
            }
        }

        /// <summary>A sector opened/closed by switches or walk-over lines.</summary>
        private void AddRemoteDoor(int sec)
        {
            if (_doorBySector.ContainsKey(sec)) return; // also a manual door: share it
            var s = _map.Sectors[sec];
            var d = new DoorInfo
            {
                Sector = sec, ClosedCeiling = s.Ceiling, InitialCeiling = s.Ceiling, FloorHeight = s.Floor,
                OpenCeiling = Math.Max(s.Ceiling, LowestNeighborCeiling(sec) - 4), Speed = 2 * 35f, Remote = true
            };
            _doorBySector[sec] = d;
            _out.Doors.Add(d);
            Group(sec);
        }

        /// <summary>Teleport destination: the teleport-landing thing (type 14) in a sector tagged like the line.</summary>
        private void FindTeleportDest(LineTrigger t)
        {
            int tag = _map.Linedefs[t.Line].Tag;
            foreach (var th in _map.Things)
            {
                if (th.Type != 14) continue;
                int sec = SectorAt(th.X, th.Y);
                if (sec < 0 || _map.Sectors[sec].Tag != tag) continue;
                t.HasDest = true; t.DestX = th.X; t.DestY = th.Y; t.DestAngle = th.Angle; t.DestFloor = _map.Sectors[sec].Floor;
                return;
            }
        }

        private static bool ManualDoor(int special, out float speed, out bool stay, out DoorKey key)
        {
            const float normal = 2 * 35f, turbo = 8 * 35f; // doom units per second
            speed = normal; stay = false; key = DoorKey.None;
            switch (special)
            {
                case 1: return true;
                case 26: key = DoorKey.Blue; return true;
                case 27: key = DoorKey.Yellow; return true;
                case 28: key = DoorKey.Red; return true;
                case 31: stay = true; return true;
                case 32: stay = true; key = DoorKey.Blue; return true;
                case 33: stay = true; key = DoorKey.Red; return true;
                case 34: stay = true; key = DoorKey.Yellow; return true;
                case 117: speed = turbo; return true;
                case 118: speed = turbo; stay = true; return true;
                default: return false;
            }
        }

        private int LowestNeighborCeiling(int sec)
        {
            int best = int.MaxValue;
            foreach (var l in _map.Linedefs)
            {
                if (l.Front < 0 || l.Back < 0) continue;
                int a = _map.Sidedefs[l.Front].Sector, b = _map.Sidedefs[l.Back].Sector;
                int other = a == sec ? b : b == sec ? a : -1;
                if (other < 0 || other == sec) continue;
                best = Math.Min(best, _map.Sectors[other].Ceiling);
            }
            return best == int.MaxValue ? _map.Sectors[sec].Ceiling : best;
        }

        // ------------------------------------------------------------------ flats (BSP)

        private void BuildFlats()
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var v in _map.Vertices)
            {
                minX = Math.Min(minX, v.X); minY = Math.Min(minY, v.Y);
                maxX = Math.Max(maxX, v.X); maxY = Math.Max(maxY, v.Y);
            }
            const double pad = 256;
            var box = new List<D2>
            {
                new D2(minX - pad, minY - pad), new D2(minX - pad, maxY + pad),
                new D2(maxX + pad, maxY + pad), new D2(maxX + pad, minY - pad)
            };

            _flatJobs.Clear();
            if (_map.Nodes.Count == 0) EmitSubsector(0, box);
            else Walk(_map.Nodes.Count - 1, box);
            SealFlats();
            foreach (var j in _flatJobs) AddFlat(j.Group, j.Tex, j.Light, j.Poly, j.Z, j.Up, true);
            _flatJobs.Clear();
        }

        // ------------------------------------------------------------------ watertight flats

        /// <summary>A floor or ceiling polygon waiting to be emitted (they're sealed against each other first).</summary>
        private sealed class FlatJob
        {
            public GeometryGroup Group; public string Tex; public int Light; public List<D2> Poly; public double Z; public bool Up;
        }

        private readonly List<FlatJob> _flatJobs = new List<FlatJob>();

        /// <summary>
        /// Makes floors and ceilings watertight. The BSP cuts each sector into convex pieces whose corners don't line
        /// up: one piece's corner sits in the middle of its neighbour's edge (a T-junction), and corners computed on each
        /// side of a line differ by tiny fractions of a unit. GPUs leave hairline cracks there. So: snap corners onto the
        /// map's vertices when they're a hair off, then add to every edge the corners of other pieces at the same height
        /// that lie on it.
        /// </summary>
        private void SealFlats()
        {
            // 1) Snap near-misses onto the map's own vertices (within 1/16 unit); weld any other corners closer than
            //    1/20 unit into one point (the first one seen), so pieces on either side of a cut share exact corners.
            //    (Doom's own vertices are whole units apart, so nothing real is merged.)
            var mapVerts = new Dictionary<long, List<D2>>();
            foreach (var v in _map.Vertices) AddToGrid(mapVerts, new D2(v.X, v.Y), 4.0);
            var welded = new Dictionary<long, List<D2>>();
            foreach (var j in _flatJobs)
                for (int i = 0; i < j.Poly.Count; i++)
                {
                    var p = j.Poly[i];
                    D2 best = p; double bestD = 1.0 / 16; bool snapped = false;
                    foreach (var q in Near(mapVerts, p, 4.0))
                    {
                        double d = Math.Max(Math.Abs(q.X - p.X), Math.Abs(q.Y - p.Y));
                        if (d < bestD) { bestD = d; best = q; snapped = true; }
                    }
                    if (!snapped)
                    {
                        foreach (var q in Near(welded, p, 1.0))
                            if (Math.Max(Math.Abs(q.X - p.X), Math.Abs(q.Y - p.Y)) < 0.05) { best = q; snapped = true; break; }
                        if (!snapped) AddToGrid(welded, p, 1.0);
                    }
                    j.Poly[i] = best;
                }
            foreach (var j in _flatJobs) j.Poly = Dedupe(j.Poly);

            // 2) Per height, insert other pieces' corners that lie on an edge (T-junction removal).
            var byZ = new Dictionary<long, Dictionary<long, List<D2>>>();
            foreach (var j in _flatJobs)
            {
                long zk = (long)Math.Round(j.Z * 16);
                Dictionary<long, List<D2>> grid;
                if (!byZ.TryGetValue(zk, out grid)) byZ[zk] = grid = new Dictionary<long, List<D2>>();
                foreach (var p in j.Poly) AddToGrid(grid, p, 64.0);
            }
            foreach (var j in _flatJobs)
            {
                var grid = byZ[(long)Math.Round(j.Z * 16)];
                var sealedPoly = new List<D2>(j.Poly.Count + 4);
                for (int i = 0; i < j.Poly.Count; i++)
                {
                    D2 a = j.Poly[i], b = j.Poly[(i + 1) % j.Poly.Count];
                    sealedPoly.Add(a);
                    double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
                    if (len2 < 1e-6) continue;
                    var onEdge = new List<KeyValuePair<double, D2>>();
                    foreach (var v in AlongSegment(grid, a, b, 64.0))
                    {
                        double u = ((v.X - a.X) * dx + (v.Y - a.Y) * dy) / len2;
                        if (u <= 1e-6 || u >= 1 - 1e-6) continue;
                        double px = a.X + dx * u - v.X, py = a.Y + dy * u - v.Y;
                        if (px * px + py * py < 0.01 * 0.01) onEdge.Add(new KeyValuePair<double, D2>(u, v));
                    }
                    if (onEdge.Count == 0) continue;
                    onEdge.Sort((x, y) => x.Key.CompareTo(y.Key));
                    D2 last = a;
                    foreach (var kv in onEdge)
                    {
                        if (Math.Abs(kv.Value.X - last.X) < 1e-6 && Math.Abs(kv.Value.Y - last.Y) < 1e-6) continue;
                        sealedPoly.Add(kv.Value); last = kv.Value;
                    }
                }
                j.Poly = sealedPoly;
            }
        }

        private static long GridKey(int cx, int cy) { return ((long)cx << 32) ^ (uint)cy; }

        private static void AddToGrid(Dictionary<long, List<D2>> grid, D2 p, double cell)
        {
            long k = GridKey((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Y / cell));
            List<D2> l;
            if (!grid.TryGetValue(k, out l)) grid[k] = l = new List<D2>();
            foreach (var q in l) if (q.X == p.X && q.Y == p.Y) return;
            l.Add(p);
        }

        private static IEnumerable<D2> Near(Dictionary<long, List<D2>> grid, D2 p, double cell)
        {
            int cx = (int)Math.Floor(p.X / cell), cy = (int)Math.Floor(p.Y / cell);
            for (int x = cx - 1; x <= cx + 1; x++)
                for (int y = cy - 1; y <= cy + 1; y++)
                {
                    List<D2> l;
                    if (grid.TryGetValue(GridKey(x, y), out l)) foreach (var q in l) yield return q;
                }
        }

        private static IEnumerable<D2> AlongSegment(Dictionary<long, List<D2>> grid, D2 a, D2 b, double cell)
        {
            int x0 = (int)Math.Floor(Math.Min(a.X, b.X) / cell) - 1, x1 = (int)Math.Floor(Math.Max(a.X, b.X) / cell) + 1;
            int y0 = (int)Math.Floor(Math.Min(a.Y, b.Y) / cell) - 1, y1 = (int)Math.Floor(Math.Max(a.Y, b.Y) / cell) + 1;
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                {
                    List<D2> l;
                    if (grid.TryGetValue(GridKey(x, y), out l)) foreach (var q in l) yield return q;
                }
        }

        private void Walk(int child, List<D2> poly)
        {
            if (poly.Count < 3) return;
            if ((child & Node.SubsectorBit) != 0) { EmitSubsector(child & ~Node.SubsectorBit, poly); return; }

            var n = _map.Nodes[child];
            double len = Math.Sqrt((double)n.DX * n.DX + (double)n.DY * n.DY);
            if (len < 1e-9) { Walk(n.RightChild, poly); return; }
            double dx = n.DX / len, dy = n.DY / len;
            Walk(n.RightChild, Clip(poly, n.X, n.Y, dx, dy, true));
            Walk(n.LeftChild, Clip(poly, n.X, n.Y, dx, dy, false));
        }

        /// <summary>Sutherlandâ€“Hodgman half-plane clip. Right side of the directed line has cross(d, p-o) &lt; 0.</summary>
        private static List<D2> Clip(List<D2> poly, double ox, double oy, double dx, double dy, bool keepRight)
        {
            const double eps = 0.01;
            double sign = keepRight ? 1 : -1;
            var res = new List<D2>(poly.Count + 2);
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                D2 cur = poly[i], prev = poly[(i + n - 1) % n];
                double gc = sign * (dx * (cur.Y - oy) - dy * (cur.X - ox));
                double gp = sign * (dx * (prev.Y - oy) - dy * (prev.X - ox));
                bool inC = gc <= eps, inP = gp <= eps;
                if (inC)
                {
                    if (!inP) res.Add(Lerp(prev, cur, gp / (gp - gc)));
                    res.Add(cur);
                }
                else if (inP)
                {
                    res.Add(Lerp(prev, cur, gp / (gp - gc)));
                }
            }
            return res;
        }

        private static D2 Lerp(D2 a, D2 b, double t) { return new D2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t); }

        private void EmitSubsector(int ssIndex, List<D2> poly)
        {
            if (ssIndex < 0 || ssIndex >= _map.Subsectors.Count) return;
            var ss = _map.Subsectors[ssIndex];

            // Trim the node-bounded region by the subsector's own segs (sector lies to the right of each seg).
            for (int i = 0; i < ss.SegCount && poly.Count >= 3; i++)
            {
                var seg = _map.Segs[ss.FirstSeg + i];
                var a = _map.Vertices[seg.V1]; var b = _map.Vertices[seg.V2];
                double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
                if (len < 1e-9) continue;
                poly = Clip(poly, a.X, a.Y, dx / len, dy / len, true);
            }
            poly = Dedupe(poly);
            if (poly.Count < 3 || Math.Abs(Area(poly)) < 0.5) { _out.SkippedSubsectors++; return; }
            _out.SubsectorPolys++;

            int secIdx = _map.SubsectorSector(ssIndex);
            var sec = _map.Sectors[secIdx];

            // Floor: static unless it's a lift / lowering floor. Queued; emitted once all pieces are sealed together.
            _flatJobs.Add(new FlatJob { Group = _floorBySector.ContainsKey(secIdx) ? FloorGroup(secIdx) : Group(-1), Tex = sec.FloorTex, Light = sec.Light, Poly = new List<D2>(poly), Z = sec.Floor, Up = true });

            if (!sec.CeilingIsSky)
            {
                var g = _doorBySector.ContainsKey(secIdx) ? Group(secIdx) : Group(-1);
                _flatJobs.Add(new FlatJob { Group = g, Tex = sec.CeilingTex, Light = sec.Light, Poly = new List<D2>(poly), Z = sec.Ceiling, Up = false });
            }
        }

        private static List<D2> Dedupe(List<D2> poly)
        {
            var r = new List<D2>(poly.Count);
            foreach (var p in poly)
            {
                if (r.Count > 0)
                {
                    var q = r[r.Count - 1];
                    if (Math.Abs(p.X - q.X) < 0.01 && Math.Abs(p.Y - q.Y) < 0.01) continue;
                }
                r.Add(p);
            }
            while (r.Count > 1 && Math.Abs(r[0].X - r[r.Count - 1].X) < 0.01 && Math.Abs(r[0].Y - r[r.Count - 1].Y) < 0.01)
                r.RemoveAt(r.Count - 1);
            return r;
        }

        private static double Area(List<D2> p)
        {
            double a = 0;
            for (int i = 0; i < p.Count; i++)
            {
                var c = p[i]; var n = p[(i + 1) % p.Count];
                a += c.X * n.Y - n.X * c.Y;
            }
            return a * 0.5;
        }

        private void AddFlat(GeometryGroup g, string tex, int light, List<D2> poly, double z, bool up, bool collide)
        {
            var normal = new V3(0, up ? 1 : -1, 0);
            // Sealed polygons have extra corners along straight edges; a fan from one corner would make zero-area
            // slivers (cracks again), so polygons with more than 3 corners fan from their centre instead.
            bool centre = poly.Count > 3;
            double cx = 0, cy = 0;
            if (centre) { foreach (var p in poly) { cx += p.X; cy += p.Y; } cx /= poly.Count; cy /= poly.Count; }
            var flatImg = _tex.GetFlat(tex);
            if (flatImg != null)
            {
                double fw = flatImg.Width, fh = flatImg.Height; // 64 for Doom's flats; pk3 flats can be any size
                var s = g.Get(tex, true, light, false, poly.Count + 1);
                int b = s.Verts.Count;
                foreach (var p in poly)
                {
                    s.Verts.Add(P(p.X, p.Y, z));
                    s.Uvs.Add(new V2((float)(p.X / fw), (float)(p.Y / fh)));
                }
                if (centre)
                {
                    int c0 = s.Verts.Count;
                    s.Verts.Add(P(cx, cy, z)); s.Uvs.Add(new V2((float)(cx / fw), (float)(cy / fh)));
                    for (int i = 0; i < poly.Count; i++) AddTri(s.Verts, s.Tris, c0, b + i, b + (i + 1) % poly.Count, normal);
                }
                else for (int i = 1; i + 1 < poly.Count; i++) AddTri(s.Verts, s.Tris, b, b + i, b + i + 1, normal);
            }
            if (collide)
            {
                var c = g.GetCollision(poly.Count + 1);
                int b = c.Verts.Count;
                foreach (var p in poly) c.Verts.Add(P(p.X, p.Y, z));
                if (centre)
                {
                    int c0 = c.Verts.Count;
                    c.Verts.Add(P(cx, cy, z));
                    for (int i = 0; i < poly.Count; i++)
                    {
                        int i1 = b + i, i2 = b + (i + 1) % poly.Count;
                        c.Tris.Add(c0); c.Tris.Add(i1); c.Tris.Add(i2);
                        c.Tris.Add(c0); c.Tris.Add(i2); c.Tris.Add(i1);
                    }
                }
                else
                    for (int i = 1; i + 1 < poly.Count; i++)
                    {
                        c.Tris.Add(b); c.Tris.Add(b + i); c.Tris.Add(b + i + 1);
                        c.Tris.Add(b); c.Tris.Add(b + i + 1); c.Tris.Add(b + i);
                    }
            }
        }

        /// <summary>Adds a triangle wound so that its front face points along <paramref name="normal"/> (Unity: clockwise = front).</summary>
        private static void AddTri(List<V3> verts, List<int> tris, int a, int b, int c, V3 normal)
        {
            var n = V3.Cross(verts[b] - verts[a], verts[c] - verts[a]);
            if (V3.Dot(n, normal) >= 0) { tris.Add(a); tris.Add(b); tris.Add(c); }
            else { tris.Add(a); tris.Add(c); tris.Add(b); }
        }

        // ------------------------------------------------------------------ walls

        private void BuildWalls()
        {
            for (int li = 0; li < _map.Linedefs.Count; li++)
            {
                var l = _map.Linedefs[li];
                if (l.Front < 0) continue;
                _curLine = li;
                var v1 = _map.Vertices[l.V1]; var v2 = _map.Vertices[l.V2];
                var a = new D2(v1.X, v1.Y); var b = new D2(v2.X, v2.Y);

                if (l.Back < 0)
                {
                    OneSided(l, _map.Sidedefs[l.Front], a, b);
                    continue;
                }

                TwoSidedFace(l, l.Front, l.Back, a, b);
                TwoSidedFace(l, l.Back, l.Front, b, a);

                int sf = _map.Sidedefs[l.Front].Sector, sb = _map.Sidedefs[l.Back].Sector;
                if (l.Has(Linedef.Blocking))
                {
                    // Impassable but open: stops you and monsters, not shots. Up to the highest a door beside it opens.
                    var F = _map.Sectors[sf]; var B = _map.Sectors[sb];
                    DoorInfo df, db;
                    double cf = _doorBySector.TryGetValue(sf, out df) ? Math.Max(F.Ceiling, df.OpenCeiling) : F.Ceiling;
                    double cb = _doorBySector.TryGetValue(sb, out db) ? Math.Max(B.Ceiling, db.OpenCeiling) : B.Ceiling;
                    double lo = Math.Max(F.Floor, B.Floor), hi = Math.Min(cf, cb);
                    if (hi > lo) AddWallCollision(Group(-1), a, b, lo, hi, true);
                }
            }
        }

        private void OneSided(Linedef l, Sidedef side, D2 a, D2 b)
        {
            int secIdx = side.Sector;
            var S = _map.Sectors[secIdx];
            double floor = S.Floor, ceil = S.Ceiling;

            DoorInfo door;
            if (_doorBySector.TryGetValue(secIdx, out door)) ceil = door.OpenCeiling; // door track, pre-built at open height

            var img = _tex.GetWall(side.Middle);
            double texH = img != null ? img.Height : 128;
            double textop = l.Has(Linedef.LowerUnpegged) ? floor + texH : ceil;
            // A lift / lowering floor in a walled shaft: the wall reaches down to the floor's lowest point, so the shaft
            // isn't open void when the floor drops (the extra part is hidden under the floor until then).
            FloorMoverInfo mover;
            double bottom = _floorBySector.TryGetValue(secIdx, out mover) ? Math.Min(floor, mover.Low) : floor;
            AddWall(Group(-1), side.Middle, S.Light, a, b, bottom, ceil, textop, side, false, true);
        }

        private void TwoSidedFace(Linedef l, int sideIdx, int otherSideIdx, D2 a, D2 b)
        {
            var side = _map.Sidedefs[sideIdx];
            int sIdx = side.Sector, oIdx = _map.Sidedefs[otherSideIdx].Sector;
            var S = _map.Sectors[sIdx]; var O = _map.Sectors[oIdx];
            if (sIdx == oIdx && DoomTextures.IsNone(side.Middle)) return;

            // Upper: S ceiling above O ceiling. If O is a door, this face belongs to the door and moves with it.
            bool oIsDoor = _doorBySector.ContainsKey(oIdx);
            if (!(S.CeilingIsSky && O.CeilingIsSky))
            {
                var img = _tex.GetWall(side.Upper);
                double texH = img != null ? img.Height : 128;
                double textop = l.Has(Linedef.UpperUnpegged) ? S.Ceiling : O.Ceiling + texH;
                if (oIsDoor)
                {
                    // Door face seen from outside. It moves with the door, so it is built tall enough to cover the whole
                    // way down; the extra part sits above S's ceiling, out of sight, until the door lowers.
                    double travelDown = Math.Max(0, O.Ceiling - _doorBySector[oIdx].FloorHeight);
                    double top = S.Ceiling + travelDown;
                    if (top > O.Ceiling)
                        AddWall(Group(oIdx), MoverUpper(side, otherSideIdx, sIdx, oIdx), S.Light, a, b, O.Ceiling, top, textop, side, false, true);
                }
                else if (O.Ceiling < S.Ceiling)
                {
                    AddWall(Group(-1), side.Upper, S.Light, a, b, O.Ceiling, S.Ceiling, textop, side, false, true);
                }
            }
            // Lower: O floor above S floor.
            FloorMoverInfo sMover, oMover;
            _floorBySector.TryGetValue(sIdx, out sMover);
            _floorBySector.TryGetValue(oIdx, out oMover);
            if (!(S.FloorIsSky && O.FloorIsSky))
            {
                double textop = l.Has(Linedef.LowerUnpegged) ? S.Ceiling : O.Floor;
                if (oMover != null)
                {
                    // The moving floor's edge, seen from outside: rides with the floor. It reaches down as far as the floor
                    // can rise, so no gap opens under it when it goes up (the extra part is below S's floor, out of sight)
                    // — and, when S moves too, as far down as S can drop, so no hole opens under it when S lowers.
                    double bottom = S.Floor - Math.Max(0, oMover.High - oMover.Original);
                    if (sMover != null) bottom = Math.Min(bottom, sMover.Low - Math.Max(0, oMover.High - oMover.Original));
                    if (O.Floor > bottom)
                        AddWall(FloorGroup(oIdx), MoverLower(side, otherSideIdx, sIdx, oIdx), S.Light, a, b, bottom, O.Floor, textop, side, false, true);
                }
                else if (sMover != null)
                {
                    // Shaft wall: pre-built down to the mover's lowest point; hidden under the floor until it drops.
                    if (O.Floor > sMover.Low)
                        AddWall(Group(-1), MoverLower(side, otherSideIdx, sIdx, oIdx), S.Light, a, b, sMover.Low, O.Floor, textop, side, false, true);
                }
                else if (O.Floor > S.Floor)
                {
                    AddWall(Group(-1), side.Lower, S.Light, a, b, S.Floor, O.Floor, textop, side, false, true);
                }
            }

            // Masked middle (grates, fences): one texture-height tall, clamped to the opening. It's drawn two-sided, so
            // when both sides carry the same texture only the front one is built (no coplanar pair).
            bool sameAsFront = sideIdx == l.Back && _map.Sidedefs[l.Front].Middle == side.Middle;
            if (!DoomTextures.IsNone(side.Middle) && !sameAsFront)
            {
                var img = _tex.GetWall(side.Middle);
                if (img != null)
                {
                    double maxF = Math.Max(S.Floor, O.Floor), minC = Math.Min(S.Ceiling, O.Ceiling);
                    double textop = l.Has(Linedef.LowerUnpegged) ? maxF + img.Height : minC;
                    double top = Math.Min(textop + side.YOffset, minC);
                    double bot = Math.Max(textop + side.YOffset - img.Height, maxF);
                    if (top > bot)
                        AddWall(Group(-1), side.Middle, S.Light, a, b, bot, top, textop, side, img.HasTransparency, false);
                }
            }
        }

        /// <summary>
        /// The texture for a wall that only shows when a floor moves. Some maps leave it blank (vanilla Doom then smears
        /// the view, "hall of mirrors"); like modern ports, borrow one instead: the other side's lower texture, then this
        /// side's upper / middle, then the lower texture most used around either moving sector.
        /// </summary>
        private string MoverUpper(Sidedef side, int otherSideIdx, int sIdx, int oIdx)
        {
            // A door face that only shows when the door comes down. Left blank, the closed door would be an
            // invisible wall: borrow the other side's upper, then the lowers, then the upper most used around it.
            if (_tex.GetWall(side.Upper) != null) return side.Upper;
            var other = _map.Sidedefs[otherSideIdx];
            foreach (var t in new[] { other.Upper, side.Lower, other.Lower })
                if (_tex.GetWall(t) != null) return t;
            var counts = new Dictionary<string, int>();
            foreach (var ln in _map.Linedefs)
            {
                if (ln.Front < 0) continue;
                int f = _map.Sidedefs[ln.Front].Sector, bk = ln.Back >= 0 ? _map.Sidedefs[ln.Back].Sector : -1;
                if (f != sIdx && bk != sIdx && f != oIdx && bk != oIdx) continue;
                foreach (var sd in ln.Back >= 0 ? new[] { _map.Sidedefs[ln.Front], _map.Sidedefs[ln.Back] } : new[] { _map.Sidedefs[ln.Front] })
                    foreach (var t in new[] { sd.Upper, sd.Middle })
                        if (_tex.GetWall(t) != null && !_tex.GetWall(t).HasTransparency) { int n; counts.TryGetValue(t, out n); counts[t] = n + 1; }
            }
            string best = null; int bestN = 0;
            foreach (var kv in counts) if (kv.Value > bestN) { best = kv.Key; bestN = kv.Value; }
            return best ?? side.Upper;
        }

        private string MoverLower(Sidedef side, int otherSideIdx, int sIdx, int oIdx)
        {
            if (_tex.GetWall(side.Lower) != null) return side.Lower;
            var other = _map.Sidedefs[otherSideIdx];
            foreach (var t in new[] { other.Lower, side.Upper, other.Upper })
                if (_tex.GetWall(t) != null) return t;
            var counts = new Dictionary<string, int>();
            foreach (var ln in _map.Linedefs)
            {
                if (ln.Front < 0 || ln.Back < 0) continue;
                int f = _map.Sidedefs[ln.Front].Sector, bk = _map.Sidedefs[ln.Back].Sector;
                if (f != sIdx && bk != sIdx && f != oIdx && bk != oIdx) continue;
                foreach (var sd in new[] { _map.Sidedefs[ln.Front], _map.Sidedefs[ln.Back] })
                    if (_tex.GetWall(sd.Lower) != null) { int n; counts.TryGetValue(sd.Lower, out n); counts[sd.Lower] = n + 1; }
            }
            string best = null; int bestN = 0;
            foreach (var kv in counts) if (kv.Value > bestN) { best = kv.Key; bestN = kv.Value; }
            if (best != null) return best;
            return _tex.GetWall(side.Middle) != null && !_tex.GetWall(side.Middle).HasTransparency ? side.Middle : side.Lower;
        }

        /// <summary>One wall quad from a to b, visible from the right-hand side (where the sidedef's sector is).</summary>
        /// <summary>How far (Doom units) solid walls are drawn past their floor and ceiling to hide seams.</summary>
        private const double SeamPad = 0.05;

        private void AddWall(GeometryGroup g, string tex, int light, D2 a, D2 b, double zBot, double zTop, double textop, Sidedef side, bool masked, bool collide)
        {
            if (zTop - zBot < 0.001) return;
            double dx = b.X - a.X, dy = b.Y - a.Y, len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6) return;

            var img = _tex.GetWall(tex);
            if (img != null)
            {
                // Solid walls reach a hair past their floor and ceiling (hidden inside them), so the line where a wall
                // meets a floor piece that's split along it can never show a crack. Texture coordinates follow, so the
                // texture doesn't shift. See-through middles (grates) stay exact.
                double rBot = masked ? zBot : zBot - SeamPad, rTop = masked ? zTop : zTop + SeamPad;
                double w = img.Width, h = img.Height;
                float u0 = (float)(side.XOffset / w), u1 = (float)((side.XOffset + len) / w);
                float vTop = (float)(1.0 - (textop - rTop + side.YOffset) / h);
                float vBot = (float)(1.0 - (textop - rBot + side.YOffset) / h);
                // Switch textures on switch lines get their own surface so they can flip SW1 <-> SW2 when used.
                int lineKey = _switchLines.Contains(_curLine) && (tex.StartsWith("SW1") || tex.StartsWith("SW2")) ? _curLine : -1;
                var s = g.Get(tex, false, light, masked, 4, lineKey);
                int i0 = s.Verts.Count;
                s.Verts.Add(P(a.X, a.Y, rBot)); s.Uvs.Add(new V2(u0, vBot));
                s.Verts.Add(P(b.X, b.Y, rBot)); s.Uvs.Add(new V2(u1, vBot));
                s.Verts.Add(P(b.X, b.Y, rTop)); s.Uvs.Add(new V2(u1, vTop));
                s.Verts.Add(P(a.X, a.Y, rTop)); s.Uvs.Add(new V2(u0, vTop));
                // Right-hand normal of (dx,dy) in Doom space is (dy,-dx) -> Unity (dy, 0, -dx).
                var normal = new V3((float)dy, 0, (float)-dx);
                AddTri(s.Verts, s.Tris, i0, i0 + 1, i0 + 2, normal);
                AddTri(s.Verts, s.Tris, i0, i0 + 2, i0 + 3, normal);
            }
            if (collide) AddWallCollision(g, a, b, zBot, zTop);
        }

        private void AddWallCollision(GeometryGroup g, D2 a, D2 b, double zBot, double zTop, bool blockOnly = false)
        {
            var c = g.GetCollision(4, blockOnly);
            int i = c.Verts.Count;
            c.Verts.Add(P(a.X, a.Y, zBot)); c.Verts.Add(P(b.X, b.Y, zBot));
            c.Verts.Add(P(b.X, b.Y, zTop)); c.Verts.Add(P(a.X, a.Y, zTop));
            int[] q = { 0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2 }; // both windings
            foreach (var k in q) c.Tris.Add(i + k);
        }

        // ------------------------------------------------------------------ queries

        /// <summary>Sector containing a Doom-space point (via the BSP), or -1.</summary>
        public int SectorAt(double x, double y)
        {
            if (_map.Nodes.Count == 0) return _map.Subsectors.Count > 0 ? _map.SubsectorSector(0) : -1;
            int child = _map.Nodes.Count - 1;
            while ((child & Node.SubsectorBit) == 0)
            {
                var n = _map.Nodes[child];
                double cross = n.DX * (y - n.Y) - n.DY * (x - n.X);
                child = cross <= 0 ? n.RightChild : n.LeftChild;
            }
            return _map.SubsectorSector(child & ~Node.SubsectorBit);
        }
    }
}



