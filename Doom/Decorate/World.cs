using System;
using System.Collections.Generic;

namespace DoomLoader.Doom.Decorate
{
    /// <summary>What the DECORATE world needs from the game: level geometry, navigation, sound and the player.
    /// All positions are Doom map units (x, y on the map; z up).</summary>
    public delegate void DecalHandler(DActor a, string decal, double x, double y, double z, double nx, double ny);

    public interface IDecorateHost
    {
        /// <summary>Floor and ceiling heights at a point (NaN floor = outside the level).</summary>
        void Sector(double x, double y, out double floor, out double ceil);
        /// <summary>Nothing solid between two points.</summary>
        bool Sight(double x0, double y0, double z0, double x1, double y1, double z1);
        /// <summary>The first wall / floor / ceiling along a segment: where (0..1) and its normal.</summary>
        bool Trace(double x0, double y0, double z0, double x1, double y1, double z1, out double frac, out double nx, out double ny, out double nz);
        /// <summary>One step of a walking monster toward a goal (pathfinding). False if it couldn't move.</summary>
        bool Walk(DActor a, double gx, double gy, double dist, out double nx, out double ny, out double nz);
        void Sound(DActor a, string lump, int channel, double volume, bool loop, double attenuation);
        void StopSound(DActor a, int channel);
        void HurtPlayer(int damage, DActor source, string damageType);
        /// <summary>A monster that counts died (kill tally, item drops).</summary>
        void Killed(DActor a, DActor source);
        void Removed(DActor a);
    }

    /// <summary>
    /// Runs DECORATE actors at Doom's 35 tics a second: monsters from the map (as the mod defines them), and everything
    /// they spawn (projectiles, blood, gibs, casings, smoke...). Physics are Doom's (gravity, friction, bouncing,
    /// missiles exploding on what they hit); level collisions and pathfinding come from the host.
    /// </summary>
    public sealed class DWorld
    {
        public readonly DecorateDb Db;
        public readonly SndInfo Snd;
        public IDecorateHost Host;
        public readonly Random Rng = new Random();
        public readonly List<DActor> Actors = new List<DActor>();
        public readonly DActor Player;
        public int Tic;
        /// <summary>Most effect actors (not monsters or missiles) alive at once; the oldest go first.</summary>
        public int MaxEffects = 700;
        public int Skill = 3;
        public readonly HashSet<string> MissingClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> UnknownActions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Action<string> Log;
        /// <summary>A missile with a Decal property hit a wall (GZDoom's P_ExplodeMissile): the actor, its decal name,
        /// the impact point and the wall's normal (facing the side the missile came from). The decal is null when the
        /// class has no Decal property (a DECALDEF generator may still name one).</summary>
        public DecalHandler OnDecal;
        private readonly List<DActor> _spawned = new List<DActor>();
        /// <summary>The actor whose action is running (spawns are credited to it).</summary>
        internal DActor Spawner;
        private int _serial;
        private bool _ticking;

        public DWorld(DecorateDb db, SndInfo snd, IDecorateHost host)
        {
            Db = db; Snd = snd; Host = host;
            Player = new DActor(this, Db.Get("DoomPlayer") ?? Db.Get("Actor")) { IsPlayer = true, Health = 100, Radius = 16, Height = 56 };
            Player.Flags.Add("SHOOTABLE"); Player.Flags.Add("SOLID");
        }

        /// <summary>Puts the player where the host says (each tic, before Tick).</summary>
        public void SetPlayer(double x, double y, double z, double height, double angle, int health)
        {
            Player.PrevX = Player.X; Player.PrevY = Player.Y; Player.PrevZ = Player.Z;
            Player.X = x; Player.Y = y; Player.Z = z; Player.Height = height; Player.Angle = angle; Player.Health = health;
        }

        public DActor Spawn(string className, double x, double y, double z)
        {
            var cls = Db.Spawnable(className);
            if (cls == null)
            {
                if (className != null && MissingClasses.Add(className) && Log != null) Log("DECORATE: no class '" + className + "'");
                return null;
            }
            return Spawn(cls, x, y, z);
        }

        public DActor Spawn(DClass cls, double x, double y, double z) { return Spawn(cls, x, y, z, null); }

        /// <summary>Spawns an actor; <paramref name="init"/> runs before its first state (pointers its spawn action reads).</summary>
        public DActor Spawn(DClass cls, double x, double y, double z, Action<DActor> init)
        {
            var a = new DActor(this, cls) { X = x, Y = y, Z = z, Serial = ++_serial, BornTic = Tic };
            a.PrevX = x; a.PrevY = y; a.PrevZ = z;
            double f, c;
            Host.Sector(x, y, out f, out c);
            if (!double.IsNaN(f)) { a.FloorZ = f; a.CeilZ = c; }
            if (a.Has("SPAWNCEILING") && !double.IsNaN(c)) a.Z = c - a.Height;
            a.SpawnedBy = Spawner;
            if (_ticking) _spawned.Add(a); else Actors.Add(a);
            if (init != null) init(a);
            a.Begin();
            return a;
        }

        public void Tick()
        {
            Tic++;
            _ticking = true;
            for (int i = 0; i < Actors.Count; i++)
            {
                var a = Actors[i];
                if (a.Removed) continue;
                try { a.Tick(); }
                catch (Exception ex)
                {
                    if (Log != null) Log("DECORATE: " + a.Class.Name + " failed in state " + a.StateIndex + ": " + ex.Message);
                    a.Remove();
                }
            }
            _ticking = false;
            Actors.AddRange(_spawned);
            _spawned.Clear();
            Actors.RemoveAll(a => a.Removed);
            CapEffects();
        }

        private void CapEffects()
        {
            int effects = 0;
            foreach (var a in Actors) if (a.IsEffect) effects++;
            if (effects <= MaxEffects) return;
            int drop = effects - MaxEffects;
            foreach (var a in Actors)
            {
                if (drop <= 0) break;
                if (a.IsEffect) { a.Remove(); drop--; }
            }
            Actors.RemoveAll(a => a.Removed);
        }

        public void Clear()
        {
            foreach (var a in Actors) a.Remove();
            Actors.Clear();
        }

        internal void NoteUnknown(string action)
        {
            int n;
            UnknownActions.TryGetValue(action, out n);
            UnknownActions[action] = n + 1;
        }

        /// <summary>The player made noise: monsters that can hear it (here: within range and line of sound) wake.</summary>
        public void Alert(double x, double y, double z, double range)
        {
            foreach (var a in Actors)
                if (a.IsMonster && !a.Removed && a.Health > 0 && Dist2(a.X - x, a.Y - y) < range * range) a.Heard = true;
        }

        /// <summary>An explosion from outside the DECORATE world (a barrel, a grenade): P_RadiusAttack from that point.</summary>
        public void Blast(double x, double y, double z, int damage, int distance, string type)
        {
            var probe = new DActor(this, Db.Get("Actor")) { X = x, Y = y, Z = z };
            probe.RadiusDamage(Player, damage, distance, false, type);
        }

        /// <summary>Live actors, including those spawned during the current tic.</summary>
        public IEnumerable<DActor> AllActors()
        {
            foreach (var a in Actors) yield return a;
            foreach (var a in _spawned) yield return a;
        }

        internal static double Dist2(double dx, double dy) { return dx * dx + dy * dy; }

        public static double AngleTo(double x0, double y0, double x1, double y1) { return Math.Atan2(y1 - y0, x1 - x0) * 180 / Math.PI; }
    }
}
