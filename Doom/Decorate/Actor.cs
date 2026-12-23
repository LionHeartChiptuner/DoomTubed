using System;
using System.Collections.Generic;

namespace DoomLoader.Doom.Decorate
{
    /// <summary>One live DECORATE actor (a monster, projectile, blood drop, gib...). Positions in Doom units; angles in
    /// degrees (0 = east, counter-clockwise); pitch positive = down, as in GZDoom.</summary>
    public sealed partial class DActor : IExprContext
    {
        public readonly DWorld W;
        public DClass Class;
        public int Serial;
        public int BornTic;
        public bool IsPlayer;
        public object Tag;              // the host's view of this actor

        public double X, Y, Z, VX, VY, VZ, Angle, Pitch, Roll;
        public double PrevX, PrevY, PrevZ;
        public double FloorZ = double.NegativeInfinity, CeilZ = double.PositiveInfinity;
        public double Radius, Height, Speed, Gravity, ScaleX, ScaleY, Alpha;
        public int Health, SpawnHealth;
        public string RenderStyle;
        public readonly HashSet<string> Flags;
        public readonly Dictionary<string, int> Inv = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> Vars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double[]> Arrays = new Dictionary<string, double[]>(StringComparer.OrdinalIgnoreCase);
        public DActor Target, Master, Tracer;

        public int StateIndex = -1;
        public DState State;
        public int Tics;
        public string Sprite = "TNT1";
        public char Frame = 'A';
        public bool Bright;
        public bool Removed;
        public bool Heard;            // the player's gunfire reached it
        public bool JustHit, JustAttacked, Crashed, Dead;
        public int ReactionTime, Threshold, MoveCount, BounceLeft;
        public string LastDamageType;
        public int ThingIndex = -1;    // the map thing it came from (monsters), else -1
        public int OriginalType;       // that thing's Doom type
        public bool Ambush;
        public DActor SpawnedBy;       // the actor whose action spawned this one

        private int _jumpTo = -2;
        private double _wanderX, _wanderY;
        private int _depth;

        internal DActor(DWorld w, DClass cls)
        {
            W = w; Class = cls;
            Flags = new HashSet<string>(cls.Flags, StringComparer.OrdinalIgnoreCase);
            Radius = cls.Radius; Height = cls.Height; Speed = cls.Speed; Gravity = cls.Gravity;
            ScaleX = cls.ScaleX; ScaleY = cls.ScaleY; Alpha = cls.Alpha; RenderStyle = cls.RenderStyle;
            Health = SpawnHealth = cls.Health;
            ReactionTime = cls.ReactionTime;
            BounceLeft = cls.BounceCount;
            Bounce = BounceBits(cls, Flags);
            foreach (var uv in cls.UserVars)
            {
                if (uv.Value > 0) Arrays[uv.Key] = new double[uv.Value];
                else Vars[uv.Key] = 0;
            }
            if (cls.Has("STEALTH")) Alpha = 0;
        }

        public bool Has(string flag) { return Flags.Contains(flag); }

        // GZDoom's bounce bits (BounceType plus the bounce flags).
        public const int BWalls = 1, BFloors = 2, BCeilings = 4, BActors = 8, BAutoOff = 16, BHeretic = 32, BMbf = 1024, BAutoOffFloor = 2048, BUseState = 4096;
        public const int BTypeMask = BWalls | BFloors | BCeilings | BActors | BAutoOff | BHeretic | BMbf;
        public int Bounce;

        private static int BounceBits(DClass c, HashSet<string> f)
        {
            int b = 0;
            switch ((c.BounceType ?? "").ToLowerInvariant())
            {
                case "doom": case "doomcompat": b = BWalls | BFloors | BCeilings | BActors | BAutoOff; break;
                case "hexen": case "hexencompat": b = BWalls | BFloors | BCeilings | BActors; break;
                case "heretic": b = BFloors | BCeilings | BHeretic; break;
                case "grenade": b = BMbf | BWalls | BFloors | BCeilings | BActors | BAutoOff; break;
                case "classic": b = BMbf | BFloors | BCeilings; break;
            }
            if (f.Contains("DOOMBOUNCE")) b |= BWalls | BFloors | BCeilings | BActors | BAutoOff;
            if (f.Contains("HEXENBOUNCE")) b |= BWalls | BFloors | BCeilings | BActors;
            if (f.Contains("HERETICBOUNCE")) b |= BFloors | BCeilings | BHeretic;
            if (f.Contains("GRENADEBOUNCE") || f.Contains("MBFBOUNCER")) b |= BMbf | BWalls | BFloors | BCeilings | BActors | BAutoOff;
            if (f.Contains("BOUNCEONWALLS")) b |= BWalls;
            if (f.Contains("BOUNCEONFLOORS")) b |= BFloors;
            if (f.Contains("BOUNCEONCEILINGS")) b |= BCeilings;
            if (f.Contains("ALLOWBOUNCEONACTORS") || f.Contains("BOUNCEONACTORS")) b |= BActors;
            if (f.Contains("BOUNCEAUTOOFF")) b |= BAutoOff;
            if (f.Contains("BOUNCEAUTOOFFFLOORONLY")) b |= BAutoOffFloor;
            if (f.Contains("USEBOUNCESTATE")) b |= BUseState;
            return b;
        }
        public bool IsMonster { get { return Has("ISMONSTER") || Has("COUNTKILL"); } }
        public bool IsMissile { get { return Has("MISSILE"); } }
        /// <summary>Gore, smoke, casings...: the actors the effect cap may remove.</summary>
        public bool IsEffect { get { return !IsMonster && !IsMissile && ThingIndex < 0 && !Has("SHOOTABLE"); } }
        public bool Visible { get { return !Removed && Sprite != "TNT1" && Alpha > 0.01 && !Has("INVISIBLE") && !string.Equals(RenderStyle, "None", StringComparison.OrdinalIgnoreCase); } }
        public double CenterZ { get { return Z + Height / 2; } }
        public bool OnFloor { get { return Z <= FloorZ + 0.01; } }

        internal void Begin()
        {
            int spawn = Class.Label("Spawn");
            if (spawn < 0) { Remove(); return; }
            var s = Class.States[spawn];
            if (s.NoDelay) { SetState(spawn); return; }
            // GZDoom doesn't run the first spawn frame's action.
            StateIndex = spawn; State = s;
            if (s.Sprite != "####") Sprite = s.Sprite;
            if (s.Frame != '#') Frame = s.Frame;
            Bright = s.Bright;
            Tics = s.TicsMax > s.Tics ? W.Rng.Next(s.Tics, s.TicsMax + 1) : s.Tics;
            if (Has("RANDOMIZE") && Tics > 0) Tics = Math.Max(1, Tics - (W.Rng.Next(256) & 3));
        }

        public void Remove()
        {
            if (Removed) return;
            Removed = true;
            // A map monster that swaps itself for another actor (a variant, a stand-in): that one carries its map thing on.
            if (ThingIndex >= 0 && !Dead)
                foreach (var o in W.AllActors())
                    if (o.SpawnedBy == this && !o.Removed && o.ThingIndex < 0 && (o.IsMonster || o.Has("SHOOTABLE")))
                    { o.ThingIndex = ThingIndex; o.OriginalType = OriginalType; o.Ambush |= Ambush; break; }
            W.Host.Removed(this);
        }

        // ------------------------------------------------------------------ the tic

        internal void Tick()
        {
            PrevX = X; PrevY = Y; PrevZ = Z;
            if (Has("NOINTERACTION")) { X += VX; Y += VY; Z += VZ; }
            else Physics();
            if (Removed) return;
            if (Tics != -1)
            {
                if (--Tics <= 0) SetState(State != null ? State.Next : -1);
            }
        }

        /// <summary>Enter a state and run through zero-tic states (calling their actions) until one has a duration.</summary>
        public bool SetState(int idx)
        {
            int guard = 0;
            while (true)
            {
                if (idx < 0 || idx >= Class.States.Length) { Remove(); return false; }
                var s = Class.States[idx];
                StateIndex = idx; State = s;
                if (s.Sprite != "####") Sprite = s.Sprite;
                if (s.Frame != '#') Frame = s.Frame;
                Bright = s.Bright;
                Tics = s.TicsMax > s.Tics ? W.Rng.Next(s.Tics, s.TicsMax + 1) : s.Tics;
                int saved = _jumpTo;
                _jumpTo = -2;
                if (s.Action != null && _depth < 8)
                {
                    _depth++;
                    var prev = W.Spawner;
                    W.Spawner = this;
                    try { CallAction(s); }
                    finally { _depth--; W.Spawner = prev; }
                    if (Removed) { _jumpTo = saved; return false; }
                }
                int jump = _jumpTo;
                _jumpTo = saved;
                if (jump != -2)
                {
                    if (jump == -3) return true; // the action entered another state itself
                    idx = jump;
                    if (++guard > 200) { Tics = 1; return true; }
                    continue;
                }
                if (Tics != 0) return true;
                idx = s.Next;
                if (++guard > 200) { Tics = 1; return true; }
            }
        }

        /// <summary>From inside an action: continue at another state when the action returns.</summary>
        private void Jump(int idx) { if (idx >= 0) _jumpTo = idx; else if (idx == -1) _jumpTo = -1; }

        /// <summary>Change state now (from outside the state loop: damage, death).</summary>
        public void Enter(int idx)
        {
            if (idx < 0) return;
            if (_depth > 0) { _jumpTo = idx; return; }
            SetState(idx);
        }

        // ------------------------------------------------------------------ physics

        private const double Friction = 0.90625, StopSpeed = 1.0 / 16;

        private void Physics()
        {
            double f, c;
            W.Host.Sector(X, Y, out f, out c);
            if (!double.IsNaN(f)) { FloorZ = f; CeilZ = c; }

            bool skull = Has("SKULLFLY");
            if (VX != 0 || VY != 0)
            {
                if (IsMissile || skull) MissileMove();
                else SlideMove();
                if (Removed) return;
            }
            // Floaters drift toward their target's height.
            if (Has("FLOAT") && Target != null && !skull && !Has("CORPSE") && Health > 0)
            {
                double dist = Math.Sqrt(DWorld.Dist2(Target.X - X, Target.Y - Y));
                double delta = Target.Z + Target.Height / 2 - (Z + Height / 2);
                if (delta < 0 && dist < -delta * 3) Z -= Math.Min(4, -delta);
                else if (delta > 0 && dist < delta * 3) Z += Math.Min(4, delta);
            }
            ZMove();
            if (Removed) return;
            // Friction on the ground.
            if (!IsMissile && !skull && OnFloor && !Has("NOFRICTION") && (VX != 0 || VY != 0))
            {
                VX *= Friction; VY *= Friction;
                if (Math.Abs(VX) < StopSpeed && Math.Abs(VY) < StopSpeed) { VX = VY = 0; }
            }
        }

        private void ZMove()
        {
            if (!Has("NOGRAVITY") && Z > FloorZ) VZ -= Gravity;
            if (VZ != 0) Z += VZ;
            if (Z <= FloorZ)
            {
                Z = FloorZ;
                bool missile = IsMissile && !Has("NOCLIP");
                if (missile && VZ <= 0)
                {
                    if ((Bounce & BFloors) != 0) { PlaneBounce(true); return; }
                    if (Has("NOEXPLODEFLOOR")) { VZ = 0; return; }
                    if (Has("FLOORHUGGER")) return;
                    VZ = 0;
                    Explode(null, false);
                    return;
                }
                if (!missile && (Bounce & BMbf) != 0 && VZ < 0) { PlaneBounce(true); if (VZ > 0) return; }
                if (VZ < 0) VZ = 0;
                if (Has("SKULLFLY")) VZ = -VZ;
                if (Has("CORPSE") && !Crashed) Crash();
            }
            if (Z + Height > CeilZ && CeilZ > FloorZ)
            {
                Z = Math.Max(FloorZ, CeilZ - Height);
                if (VZ > 0)
                {
                    bool missile = IsMissile && !Has("NOCLIP");
                    if (missile && (Bounce & BCeilings) != 0) { PlaneBounce(false); return; }
                    if (missile) { VZ = 0; Explode(null, false); return; }
                    VZ = 0;
                }
            }
        }

        /// <summary>AActor::FloorBounceMissile: off a floor (or ceiling), the whole velocity keeps BounceFactor of itself.</summary>
        private void PlaneBounce(bool floor)
        {
            if (BounceLeft > 0 && --BounceLeft == 0)
            {
                if (IsMissile) Explode(null, false); else VZ = 0;
                return;
            }
            double bf = Class.BounceFactor;
            if ((Bounce & (BHeretic | BMbf)) != 0)
            {
                VZ = 0; // the velocity along the plane stays
                if ((Bounce & BMbf) == 0)
                {
                    int d = Class.Label("Death");
                    if (d >= 0) Enter(d); else Remove();
                    return;
                }
            }
            else
            {
                VX *= bf; VY *= bf; VZ = -VZ * bf;
                if (VX != 0 || VY != 0) Angle = Math.Atan2(VY, VX) * 180 / Math.PI;
            }
            if (Class.BounceSound != null) Sound(Class.BounceSound, 0, 1);
            if ((Bounce & BUseState) != 0)
            {
                int st = Class.Label("Bounce." + (floor ? "Floor" : "Ceiling"));
                if (st < 0) st = Class.Label("Bounce");
                if (st >= 0) Enter(st);
            }
            if ((Bounce & BMbf) != 0)
            {
                if (Math.Abs(VZ) < Class.Mass * Gravity / 64) VZ = 0;
            }
            else if ((Bounce & (BAutoOff | BAutoOffFloor)) != 0)
            {
                if (!Has("NOGRAVITY") && VZ < 3) Bounce &= ~BTypeMask;
            }
        }

        private void Crash()
        {
            Crashed = true;
            int st = Class.Label("Crash", LastDamageType, false);
            if (st >= 0) Enter(st);
        }

        /// <summary>Non-missiles with momentum (thrown gibs, knocked-back monsters): stopped (or bounced) by walls.</summary>
        private void SlideMove()
        {
            double nx = X + VX, ny = Y + VY;
            if (!Has("NOCLIP"))
            {
                double frac, wx, wy, wz;
                double z = Z + Math.Min(Height * 0.5, 24);
                if (W.Host.Trace(X, Y, z, nx, ny, z, out frac, out wx, out wy, out wz))
                {
                    if ((Bounce & BMbf) != 0 && (Bounce & BWalls) != 0)
                    {
                        Reflect(wx, wy, Class.WallBounceFactor);
                        return;
                    }
                    double back = Math.Max(0, frac - Radius / Math.Max(1, Math.Sqrt(VX * VX + VY * VY)));
                    X += VX * back; Y += VY * back;
                    VX = VY = 0;
                    return;
                }
            }
            X = nx; Y = ny;
        }

        private void Reflect(double nx, double ny, double factor)
        {
            double d = VX * nx + VY * ny;
            VX = (VX - 2 * d * nx) * factor;
            VY = (VY - 2 * d * ny) * factor;
            Angle = Math.Atan2(VY, VX) * 180 / Math.PI;
            if (Class.BounceSound != null) Sound(Class.BounceSound, 0, 1);
        }

        /// <summary>A missile's (or charging lost soul's) move: it hits the first actor, the player or wall in its way.</summary>
        private void MissileMove()
        {
            double x1 = X + VX, y1 = Y + VY, z1 = Z + VZ;
            double best = 1.0;
            DActor hitActor = null;
            bool hitWall = false; double wx = 0, wy = 0;
            if (!Has("NOCLIP"))
            {
                double frac, nx, ny, nz;
                double zc = Z + Height / 2;
                if (W.Host.Trace(X, Y, zc, x1, y1, zc + VZ, out frac, out nx, out ny, out nz) && Math.Abs(nz) < 0.7)
                { best = frac; hitWall = true; wx = nx; wy = ny; }
                if (!Has("THRUACTORS"))
                {
                    foreach (var o in Candidates())
                    {
                        double t;
                        if (SweepHits(o, x1, y1, z1, out t) && t < best) { best = t; hitActor = o; hitWall = false; }
                    }
                }
            }
            if (hitActor != null)
            {
                X += VX * best; Y += VY * best; Z += VZ * best;
                if (Has("SKULLFLY")) { SkullHit(hitActor); return; }
                if ((Bounce & BActors) != 0 && Class.Damage == null) { Reflect(Math.Cos(Angle * Math.PI / 180), Math.Sin(Angle * Math.PI / 180), Class.BounceFactor); return; }
                MissileHit(hitActor);
                return;
            }
            if (hitWall)
            {
                if (W.OnDecal != null && (Bounce & BWalls) == 0)
                {
                    // The Decal property, else (null) the host's DECALDEF generator for the class.
                    Expr[] dv;
                    string decal = Class.Props.TryGetValue("decal", out dv) && dv.Length > 0 ? dv[0].Str(this) : null;
                    // Face the side the missile came from.
                    if (wx * VX + wy * VY > 0) { wx = -wx; wy = -wy; }
                    if (decal == null || decal.Length > 0) W.OnDecal(this, decal, X + VX * best, Y + VY * best, Z + Height / 2 + VZ * best, wx, wy);
                }
                X += VX * best * 0.95; Y += VY * best * 0.95; Z += VZ * best * 0.95;
                if (Has("SKULLFLY")) { SkullHit(null); return; }
                if ((Bounce & BWalls) != 0)
                {
                    if (BounceLeft > 0 && --BounceLeft == 0) { Explode(null, true); return; }
                    Reflect(wx, wy, Class.WallBounceFactor);
                    return;
                }
                Explode(null, true);
                return;
            }
            X = x1; Y = y1;
            // Z is moved by ZMove.
        }

        private IEnumerable<DActor> Candidates()
        {
            yield return W.Player;
            foreach (var o in W.Actors)
                if (o != this && !o.Removed && (o.Has("SHOOTABLE") || o.Has("SOLID")) && !o.Has("CORPSE")) yield return o;
        }

        /// <summary>Does this missile's move this tic run into <paramref name="o"/> (a cylinder)? t = where (0..1).</summary>
        private bool SweepHits(DActor o, double x1, double y1, double z1, out double t)
        {
            t = 1;
            if (o == Target && IsMissile) return false; // its shooter
            if (o == this) return false;
            if (o.IsPlayer && Target != null && Target.IsPlayer) return false;
            double r = o.Radius + Radius;
            double dx = x1 - X, dy = y1 - Y;
            double ox = X - o.X, oy = Y - o.Y;
            double a = dx * dx + dy * dy, b = 2 * (ox * dx + oy * dy), c = ox * ox + oy * oy - r * r;
            double tt;
            if (c <= 0) tt = 0; // already overlapping
            else
            {
                if (a < 1e-9) return false;
                double disc = b * b - 4 * a * c;
                if (disc < 0) return false;
                tt = (-b - Math.Sqrt(disc)) / (2 * a);
                if (tt < 0 || tt > 1) return false;
            }
            double z = Z + (z1 - Z) * tt;
            if (z + Height < o.Z || z > o.Z + o.Height) return false;
            t = tt;
            return true;
        }

        /// <summary>P_DamageMobj from a missile, then it explodes.</summary>
        private void MissileHit(DActor victim)
        {
            int dmg = MissileDamage();
            bool bleeds = victim.IsPlayer || !victim.Has("NOBLOOD");
            if (dmg > 0)
            {
                var source = Target;
                if (victim.IsPlayer) W.Host.HurtPlayer(dmg, source, DamageTypeName());
                else
                {
                    if (bleeds && !Has("BLOODLESSIMPACT")) victim.SpawnBlood(X, Y, Z + Height / 2, Angle + 180, dmg);
                    victim.DamageMobj(dmg, this, source, DamageTypeName());
                }
            }
            if (Removed) return;
            if (Has("RIPPER")) return;
            Explode(victim, false, bleeds);
        }

        private string DamageTypeName()
        {
            Expr[] v;
            return Class.Props.TryGetValue("damagetype", out v) && v.Length > 0 ? v[0].Str(this) : null;
        }

        private int MissileDamage()
        {
            if (Class.Damage == null) return 0;
            if (Class.DamageIsExact) return Class.Damage.Int(this);
            int d = Class.Damage.Int(this);
            return d * (W.Rng.Next(8) + 1);
        }

        /// <summary>P_ExplodeMissile: stop, and go to Death (XDeath / Crash on actors).</summary>
        public void Explode(DActor victim, bool wall, bool bleeds = true)
        {
            VX = VY = VZ = 0;
            Flags.Remove("MISSILE");
            int st = -1;
            if (victim != null)
            {
                if (!bleeds) st = Class.Label("Crash");
                if (st < 0) st = Class.Label("Death.Extreme");
            }
            if (st < 0) st = Class.Label("Death");
            if (Class.DeathSound != null) Sound(Class.DeathSound, 4, 1);
            if (st < 0) { Remove(); return; }
            Enter(st);
        }

        private void SkullHit(DActor victim)
        {
            Flags.Remove("SKULLFLY");
            VX = VY = VZ = 0;
            if (victim != null)
            {
                int dmg = Class.Damage != null ? MissileDamage() : (W.Rng.Next(8) + 1) * 3;
                if (victim.IsPlayer) W.Host.HurtPlayer(dmg, this, null);
                else victim.DamageMobj(dmg, this, this, null);
            }
            int st = Class.Label("See");
            if (st < 0) st = Class.Label("Spawn");
            Enter(st);
        }

        // ------------------------------------------------------------------ damage

        /// <summary>P_DamageMobj: damage factors, death (by damage type / gibbing), pain chance, retaliation.</summary>
        public void DamageMobj(int damage, DActor inflictor, DActor source, string type)
        {
            if (Removed || IsPlayer || Health <= 0 || !Has("SHOOTABLE") || Has("INVULNERABLE") || Has("DORMANT")) return;
            double factor = 1;
            double f;
            if (type != null && Class.DamageFactors.TryGetValue(type, out f)) factor = f;
            else if (Class.DamageFactors.TryGetValue("Normal", out f)) factor = f;
            damage = (int)(damage * factor);
            if (damage <= 0) return;
            LastDamageType = type;

            // Knockback.
            if (inflictor != null && !Has("NODAMAGETHRUST") && !Has("DONTTHRUST") && Class.Mass > 0)
            {
                double ang = DWorld.AngleTo(inflictor.X, inflictor.Y, X, Y) * Math.PI / 180;
                double thrust = Math.Min(damage * 12.5 / Class.Mass, 30);
                VX += Math.Cos(ang) * thrust; VY += Math.Sin(ang) * thrust;
            }
            Health -= damage;
            if (Health <= 0) { Die(source, type); return; }

            int pc;
            if (type == null || !Class.PainChances.TryGetValue(type, out pc)) pc = Class.PainChance;
            bool pained = false;
            if (!Has("SKULLFLY") && W.Rng.Next(256) < pc)
            {
                JustHit = true;
                int st = Class.Label("Pain", type, false);
                if (st >= 0) { Enter(st); pained = true; }
            }
            ReactionTime = 0;
            bool wasIdle = Target == null;
            if (source != null && source != this && !source.Has("NOTARGET") && (Threshold <= 0 || Target == null || Target.Health <= 0)
                && !(source.Class.Species != null && source.Class.Species == Class.Species && !Has("DOHARMSPECIES") && !source.IsPlayer))
            {
                Target = source;
                Threshold = 100;
            }
            if (wasIdle && Target == null) Target = W.Player;
            if (wasIdle && !pained) { int see = Class.Label("See"); if (see >= 0) Enter(see); }
        }

        public void Die(DActor source, string type)
        {
            if (Dead) return;
            Dead = true;
            Flags.Remove("SHOOTABLE"); Flags.Remove("FLOAT"); Flags.Remove("SKULLFLY");
            Flags.Add("CORPSE"); Flags.Add("DROPOFF");
            if (!Has("DONTFALL")) Flags.Remove("NOGRAVITY");
            Expr[] dh;
            Height = Class.Props.TryGetValue("deathheight", out dh) && dh.Length > 0 ? dh[0].Eval(null) : Height / 4;
            if (source != null) Target = source;
            if (Has("COUNTKILL") || ThingIndex >= 0) W.Host.Killed(this, source);
            int gib = Class.GibHealth != int.MinValue ? Class.GibHealth : -SpawnHealth;
            bool extreme = Health < gib && !Has("NOEXTREMEDEATH");
            int st = -1;
            if (type != null) st = Class.Label("Death." + type);
            if (st < 0 && extreme) st = Class.Label("Death.Extreme");
            if (st < 0) st = Class.Label("Death");
            if (st < 0) { Remove(); return; }
            Enter(st);
        }

        /// <summary>P_SpawnBlood: the class's blood actor where it was hit; Doom's blood shows less for small hits.</summary>
        /// <summary>The decal this actor's blood sprays on walls behind it (its blood class's Decal), or null.</summary>
        public string BleedDecal()
        {
            if (Has("NOBLOOD")) return null;
            string type = Class.BloodTypes != null && Class.BloodTypes.Length > 0 ? Class.BloodTypes[0] : "Blood";
            var cls = W.Db.Spawnable(type);
            Expr[] v;
            if (cls == null || !cls.Props.TryGetValue("decal", out v) || v.Length == 0) return null;
            string d = v[0].Str(this);
            return string.IsNullOrEmpty(d) || string.Equals(d, "none", StringComparison.OrdinalIgnoreCase) ? null : d;
        }

        public void SpawnBlood(double x, double y, double z, double angle, int damage)
        {
            if (Has("NOBLOOD")) return;
            string type = Class.BloodTypes != null && Class.BloodTypes.Length > 0 ? Class.BloodTypes[0] : "Blood";
            var cls = W.Db.Spawnable(type);
            if (cls == null) { W.Spawn(type, x, y, z); return; }
            var self = this;
            // The blood's spawn state reads its target (Brutal Doom tells head and leg shots apart that way).
            var b = W.Spawn(cls, x, y, z + (W.Rng.Next(256) - 128) / 64.0, n => { n.Target = self; n.Angle = angle; n.VZ = 2; });
            if (b == null) return;
            if (b.Class.Is("Blood") && b.Class.Label("Spawn") >= 0)
            {
                int sp = b.Class.Label("Spawn");
                if (damage <= 12 && damage >= 9) b.Enter(sp + 1);
                else if (damage < 9) b.Enter(sp + 2);
            }
        }

        // ------------------------------------------------------------------ sound

        public void Sound(string name, int channel, double volume, bool loop = false, double atten = 1)
        {
            if (string.IsNullOrEmpty(name) || W.Snd == null) return;
            var lump = W.Snd.Resolve(name);
            if (lump != null) W.Host.Sound(this, lump, channel, volume, loop, atten);
        }
    }
}
