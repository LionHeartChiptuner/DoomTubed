using System;
using System.Collections.Generic;
using System.Globalization;

namespace DoomLoader.Doom.Decorate
{
    public sealed partial class DActor
    {
        private Expr[] _args;
        private const double D2R = Math.PI / 180;

        private double N(int i, double def = 0) { return _args != null && i < _args.Length ? _args[i].Eval(this) : def; }
        private int I(int i, int def = 0) { return _args != null && i < _args.Length ? _args[i].Int(this) : def; }
        private bool B(int i, bool def = false) { return _args != null && i < _args.Length ? _args[i].Eval(this) != 0 : def; }
        private string S(int i, string def = null) { return _args != null && i < _args.Length ? _args[i].Str(this) : def; }
        private bool HasArg(int i) { return _args != null && i < _args.Length; }

        /// <summary>A state argument: a label name, "Label+N", or a number of states forward from this one.</summary>
        private int StateArg(int i)
        {
            if (!HasArg(i)) return -2;
            var e = _args[i];
            if (e is Expr.Num || (e.IsConst && !(e is Expr.Str_)))
            {
                int off = e.Int(this);
                return off == 0 ? -2 : StateIndex + off;
            }
            string name = e.Str(this);
            if (string.IsNullOrEmpty(name)) return -2;
            int n;
            if (int.TryParse(name, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) return n == 0 ? -2 : StateIndex + n;
            return FindLabel(name);
        }

        public int FindLabel(string name)
        {
            if (name.Equals("null", StringComparison.OrdinalIgnoreCase)) return -1;
            int plus = 0;
            int p = name.IndexOf('+');
            if (p > 0) { int.TryParse(name.Substring(p + 1), out plus); name = name.Substring(0, p).Trim(); }
            if (name.StartsWith("super::", StringComparison.OrdinalIgnoreCase))
            {
                name = name.Substring(7);
                int si = Class.Parent != null ? Class.Parent.Label(name) : -1;
                return si < 0 ? -2 : si + plus;
            }
            int idx = Class.Label(name);
            return idx < 0 ? -2 : idx + plus;
        }

        private void JumpArg(int i) { int st = StateArg(i); if (st != -2) Jump(st); }

        private DActor Ptr(int code, DActor def = null)
        {
            switch (code)
            {
                case 0: return def ?? this;
                case 1: return null;
                case 2: return Target;
                case 4: return Master;
                case 8: return Tracer;
            }
            if (code >= 64) return W.Player;
            return def ?? this;
        }

        private double DistTo(DActor o) { return Math.Sqrt(DWorld.Dist2(o.X - X, o.Y - Y)); }
        private double Dist3(DActor o)
        {
            double dz = (o.Z + o.Height / 2) - (Z + Height / 2);
            return Math.Sqrt(DWorld.Dist2(o.X - X, o.Y - Y) + dz * dz);
        }
        private double AngleTo(DActor o) { return DWorld.AngleTo(X, Y, o.X, o.Y); }

        public bool CanSee(DActor o)
        {
            if (o == null) return false;
            return W.Host.Sight(X, Y, Z + Height * 0.75, o.X, o.Y, o.Z + o.Height * (o.IsPlayer ? 0.9 : 0.5));
        }

        // ------------------------------------------------------------------ dispatch

        private void CallAction(DState s)
        {
            _args = s.Args;
            switch (s.Action)
            {
                // ---- flow
                case "a_jump":
                    {
                        int chance = I(0);
                        int count = _args != null ? _args.Length - 1 : 0;
                        if (count > 0 && (chance >= 256 || W.Rng.Next(256) < chance)) JumpArg(1 + W.Rng.Next(count));
                        break;
                    }
                case "a_jumpif": if (B(0)) JumpArg(1); break;
                case "a_jumpifinventory": { var a = Ptr(I(3)); if (a != null && HasEnough(a, S(0), I(1))) JumpArg(2); break; }
                case "a_jumpifintargetinventory": { var a = Target; if (a != null && HasEnough(a, S(0), I(1))) JumpArg(2); break; }
                case "a_jumpifcloser":
                    {
                        var t = Target;
                        if (t != null && (B(2) ? DistTo(t) : Dist3(t)) < N(0)) JumpArg(1);
                        break;
                    }
                case "a_jumpifmastercloser": if (Master != null && Dist3(Master) < N(0)) JumpArg(1); break;
                case "a_jumpiftracercloser": if (Tracer != null && Dist3(Tracer) < N(0)) JumpArg(1); break;
                case "a_jumpifhealthlower": { var a = Ptr(I(2)); if (a != null && a.Health < N(0)) JumpArg(1); break; }
                case "a_jumpiftargetinlos":
                case "a_jumpifinTargetlos":
                case "a_jumpifintargetlos":
                    {
                        var t = Target;
                        if (t == null || t.Health <= 0) break;
                        double fov = N(1);
                        if (fov > 0 && fov < 360 && s.Action == "a_jumpiftargetinlos" && Math.Abs(DeltaAngle(Angle, AngleTo(t))) > fov / 2) break;
                        double maxd = N(3);
                        if (maxd > 0 && Dist3(t) > maxd) break;
                        if (CanSee(t)) JumpArg(0);
                        break;
                    }
                case "a_jumpiftargetinsidemeleerange": if (Target != null && InMelee(Target)) JumpArg(0); break;
                case "a_jumpiftargetoutsidemeleerange": if (Target == null || !InMelee(Target)) JumpArg(0); break;
                case "a_checksight": if (!W.Player.CanSee(this)) JumpArg(0); break;
                case "a_checksightorrange": if (!W.Player.CanSee(this) && DistTo(W.Player) > N(0)) JumpArg(1); break;
                case "a_checkrange": if (DistTo(W.Player) > N(0)) JumpArg(1); break;
                case "a_checkfloor": if (Z <= FloorZ + 0.5) JumpArg(0); break;
                case "a_checkceiling": if (Z + Height >= CeilZ - 0.5) JumpArg(0); break;
                case "a_checkflag": { var a = Ptr(I(2)); if (a != null && a.Has(StripFlag(S(0)))) JumpArg(1); break; }
                case "a_checkproximity":
                    {
                        string cls = S(1); double dist = N(2); int need = Math.Max(1, I(3, 1)); int n = 0;
                        foreach (var o in W.Actors)
                            if (o != this && !o.Removed && o.Class.Is(cls) && Dist3(o) <= dist && ++n >= need) { JumpArg(0); break; }
                        break;
                    }
                case "a_jumpifnoammo": break;
                case "a_jumpiftargetinventory": break;

                // ---- inventory and variables
                case "a_giveinventory": { var a = Ptr(I(2)); if (a != null) a.Give(S(0), HasArg(1) ? I(1) : 1); break; }
                case "a_takeinventory": { var a = Ptr(I(3)); if (a != null) a.Take(S(0), I(1)); break; }
                case "a_givetotarget": if (Target != null) Target.Give(S(0), HasArg(1) ? I(1) : 1); break;
                case "a_takefromtarget": if (Target != null) Target.Take(S(0), I(1)); break;
                case "a_givetochildren": foreach (var o in W.Actors) if (o.Master == this) o.Give(S(0), HasArg(1) ? I(1) : 1); break;
                case "a_takefromchildren": foreach (var o in W.Actors) if (o.Master == this) o.Take(S(0), I(1)); break;
                case "a_givetosiblings": if (Master != null) foreach (var o in W.Actors) if (o.Master == Master && o != this) o.Give(S(0), HasArg(1) ? I(1) : 1); break;
                case "a_radiusgive": RadiusGive(); break;
                case "a_setuservar": case "a_setuservarfloat": Vars[S(0).ToLowerInvariant()] = N(1); break;
                case "a_setuserarray": case "a_setuserarrayfloat":
                    {
                        double[] arr;
                        if (Arrays.TryGetValue(S(0).ToLowerInvariant(), out arr)) { int i = I(1); if (i >= 0 && i < arr.Length) arr[i] = N(2); }
                        break;
                    }

                // ---- monster AI
                case "a_look": case "a_lookex": Look(); break;
                case "a_chase": Chase(s); break;
                case "a_vilechase": Chase(s); break;
                case "a_fastchase": Chase(s); break;
                case "a_wander": Wander(); break;
                case "a_facetarget": if (Target != null) FaceActor(Target); break;
                case "a_facetracer": if (Tracer != null) FaceActor(Tracer); break;
                case "a_facemaster": if (Master != null) FaceActor(Master); break;
                case "a_clearTarget": case "a_cleartarget": Target = null; break;
                case "a_pain": Sound(Class.PainSound, 2, 1); break;
                case "a_scream": Sound(Class.DeathSound, 2, 1, false, Has("BOSS") ? 0 : 1); break;
                case "a_xscream": Sound("misc/gibbed", 2, 1); break;
                case "a_playerscream": Sound(Class.DeathSound, 2, 1); break;
                case "a_activesound": Sound(Class.ActiveSound, 2, 1); break;
                case "a_noblocking": case "a_fall": Flags.Remove("SOLID"); break;
                case "a_die": DamageMobj(Health + 1000, null, null, S(0)); if (Health > 0) Die(null, S(0)); break;
                case "a_stop": VX = VY = VZ = 0; break;
                case "a_recoil": { double f = N(0); VX -= Math.Cos(Angle * D2R) * f; VY -= Math.Sin(Angle * D2R) * f; break; }
                case "thrustthing":
                    {
                        double a = N(0) * 360.0 / 256, f = N(1);
                        VX += Math.Cos(a * D2R) * f; VY += Math.Sin(a * D2R) * f;
                        break;
                    }
                case "thrustthingz":
                    {
                        double v = N(1) / 4.0 * (I(2) != 0 ? -1 : 1);
                        if (I(3) != 0) VZ += v; else VZ = v;
                        break;
                    }
                case "a_changevelocity":
                    {
                        var a = Ptr(I(4));
                        if (a == null) break;
                        double x = N(0), y = N(1), z = N(2); int fl = I(3);
                        if ((fl & 1) != 0) { double c = Math.Cos(a.Angle * D2R), sn = Math.Sin(a.Angle * D2R); double rx = x * c - y * sn, ry = x * sn + y * c; x = rx; y = ry; }
                        if ((fl & 2) != 0) { a.VX = x; a.VY = y; a.VZ = z; } else { a.VX += x; a.VY += y; a.VZ += z; }
                        break;
                    }
                case "a_scalevelocity": { var a = Ptr(I(1)); if (a != null) { double f = N(0); a.VX *= f; a.VY *= f; a.VZ *= f; } break; }
                case "a_setangle": { var a = Ptr(I(2)); if (a != null) a.Angle = N(0); break; }
                case "a_setpitch": { var a = Ptr(I(2)); if (a != null) a.Pitch = N(0); break; }
                case "a_setscale": { double x = N(0, 1), y = N(1, 0); var a = Ptr(I(2)); if (a != null) { a.ScaleX = x; a.ScaleY = y == 0 ? x : y; } break; }
                case "a_setspeed": { var a = Ptr(I(1)); if (a != null) a.Speed = N(0); break; }
                case "healthing": { var a = Ptr(I(1)); if (a != null && !a.IsPlayer && a.Health > 0) a.Health = Math.Min(a.SpawnHealth, a.Health + I(0)); break; }
                case "a_sethealth": { var a = Ptr(I(1)); if (a != null && !a.IsPlayer) a.Health = Math.Max(1, I(0)); break; }
                case "a_changeflag": { string f = StripFlag(S(0)); if (B(1)) Flags.Add(f); else Flags.Remove(f); break; }
                case "a_setshootable": Flags.Add("SHOOTABLE"); break;
                case "a_unsetshootable": Flags.Remove("SHOOTABLE"); break;
                case "a_setsolid": Flags.Add("SOLID"); break;
                case "a_unsetsolid": Flags.Remove("SOLID"); break;
                case "a_nogravity": Flags.Add("NOGRAVITY"); break;
                case "a_gravity": Flags.Remove("NOGRAVITY"); Gravity = 1; break;
                case "a_lowgravity": Flags.Remove("NOGRAVITY"); Gravity = 1.0 / 8; break;
                case "a_setgravity": Gravity = N(0); break;
                case "a_setfloat": Flags.Add("FLOAT"); break;
                case "a_unsetfloat": Flags.Remove("FLOAT"); break;
                case "a_setinvulnerable": Flags.Add("INVULNERABLE"); break;
                case "a_unsetinvulnerable": Flags.Remove("INVULNERABLE"); break;
                case "a_fadeout": Alpha -= HasArg(0) ? N(0) : 0.1; if (Alpha <= 0 && (!HasArg(1) || I(1) != 0)) Remove(); break;
                case "a_fadein": Alpha = Math.Min(1, Alpha + (HasArg(0) ? N(0) : 0.1)); break;
                case "a_fadeto":
                    {
                        double target = N(0, 0.5), amt = N(1, 0.1);
                        Alpha = Alpha < target ? Math.Min(target, Alpha + amt) : Math.Max(target, Alpha - amt);
                        if (Alpha <= 0 && (I(2) & 1) != 0) Remove();
                        break;
                    }
                case "a_settranslucent": Alpha = N(0, 1); if (HasArg(1)) RenderStyle = I(1) == 1 ? "Add" : I(1) == 2 ? "Fuzzy" : "Translucent"; break;
                case "a_setrenderstyle": Alpha = N(0, 1); break;
                case "a_killmaster": if (Master != null) Master.DamageMobj(Master.Health + 10000, this, this, S(0)); break;
                case "a_killchildren": foreach (var o in W.Actors.ToArray()) if (o.Master == this) o.DamageMobj(o.Health + 10000, this, this, S(0)); break;
                case "a_killsiblings": if (Master != null) foreach (var o in W.Actors.ToArray()) if (o.Master == Master && o != this) o.DamageMobj(o.Health + 10000, this, this, S(0)); break;
                case "a_removemaster": if (Master != null) Master.Remove(); break;
                case "a_removechildren": foreach (var o in W.Actors) if (o.Master == this) o.Remove(); break;
                case "a_remove": { var a = Ptr(I(0)); if (a != null && !a.IsPlayer) a.Remove(); break; }
                case "a_removetarget": if (Target != null && !Target.IsPlayer) Target.Remove(); break;
                case "a_damagemaster": if (Master != null) Master.DamageMobj(I(0), this, this, S(1)); break;
                case "a_damageself": DamageMobj(I(0), null, null, S(1)); break;
                case "a_damagetarget": if (Target != null) DamageOther(Target, I(0), S(1)); break;
                case "a_damagetracer": if (Tracer != null) DamageOther(Tracer, I(0), S(1)); break;
                case "a_damagechildren": foreach (var o in W.Actors.ToArray()) if (o.Master == this) o.DamageMobj(I(0), this, this, S(1)); break;
                case "a_alertmonsters":
                    {
                        double range = N(0) > 0 ? N(0) : 4096;
                        foreach (var o in W.Actors) if (o.IsMonster && o != this && DistTo(o) < range) { o.Heard = true; if (o.Target == null) o.Target = W.Player; }
                        break;
                    }
                case "a_warp": Warp(); break;
                case "a_seekermissile": Seek(N(0, 5), N(1, 10)); break;
                case "a_tracer": case "a_tracer2":
                    if ((W.Tic & 3) == 0) { W.Spawn("BulletPuff", X, Y, Z); Seek(16.875, 16.875); }
                    break;

                // ---- attacks and spawning
                case "a_spawnitem": SpawnItem(); break;
                case "a_spawnitemex": SpawnItemEx(); break;
                case "a_custommissile": case "a_spawnprojectile": CustomMissile(S(0), N(1, 32), N(2), N(3), I(4), N(5), I(6, 2)); break;
                case "a_custombulletattack": CustomBullets(); break;
                case "a_custommeleeattack": MeleeAttack(I(0), S(1), S(2), HasArg(3) ? S(3) : "Melee"); break;
                case "a_customcomboattack":
                    if (Target != null && InMelee(Target)) MeleeAttack(I(2), S(3), null, HasArg(4) ? S(4) : "Melee");
                    else CustomMissile(S(0), N(1, 32), 0, 0, 0, 0, 2);
                    break;
                case "a_meleeattack": MeleeAttack(DamageProp("meleedamage"), PropStr("meleesound"), null, "Melee"); break;
                case "a_missileattack": CustomMissile(PropStr("missiletype"), PropNum("missileheight", 32), 0, 0, 0, 0, 2); break;
                case "a_comboattack":
                    if (Target != null && InMelee(Target)) MeleeAttack(DamageProp("meleedamage"), PropStr("meleesound"), null, "Melee");
                    else CustomMissile(PropStr("missiletype"), PropNum("missileheight", 32), 0, 0, 0, 0, 2);
                    break;
                case "a_basicattack":
                    if (Target != null && InMelee(Target)) MeleeAttack(I(0), S(1), null, "Melee");
                    else CustomMissile(S(2), N(3, 32), 0, 0, 0, 0, 2);
                    break;
                case "a_monsterrefire": Refire(I(0), 1); break;
                case "a_cposrefire": Refire(40, 0); break;
                case "a_spidrefire": Refire(10, 0); break;
                case "a_explode": ExplodeAction(); break;
                case "a_radiusthrust": RadiusThrust(N(0, 128), N(1, -1), I(2)); break;
                case "a_skullattack": SkullAttack(HasArg(0) ? N(0) : 20); break;

                // ---- Doom's own attacks
                case "a_posattack": FaceTargetIf(); Sound("grunt/attack", 1, 1); Bullet(22.5, 0, (W.Rng.Next(5) + 1) * 3, "BulletPuff"); break;
                case "a_sposattack": case "a_sposattackuseatksound":
                    FaceTargetIf(); Sound(s.Action == "a_sposattack" ? "shotguy/attack" : (Class.AttackSound ?? "shotguy/attack"), 1, 1);
                    for (int i = 0; i < 3; i++) Bullet(22.5, 0, (W.Rng.Next(5) + 1) * 3, "BulletPuff");
                    break;
                case "a_cposattack": FaceTargetIf(); Sound(Class.AttackSound ?? "chainguy/attack", 1, 1); Bullet(22.5, 0, (W.Rng.Next(5) + 1) * 3, "BulletPuff"); break;
                case "a_trooattack": case "a_troopattack": MeleeOrMissile((W.Rng.Next(8) + 1) * 3, "imp/melee", "DoomImpBall"); break;
                case "a_sargattack": FaceTargetIf(); if (Target != null && InMelee(Target)) DamageOther(Target, (W.Rng.Next(10) + 1) * 4, "Melee"); break;
                case "a_headattack": MeleeOrMissile((W.Rng.Next(6) + 1) * 10, null, "CacodemonBall"); break;
                case "a_bruisattack": MeleeOrMissile((W.Rng.Next(8) + 1) * 10, "baron/melee", "BaronBall"); break;
                case "a_bspiattack": FaceTargetIf(); CustomMissile("ArachnotronPlasma", 32, 0, 0, 0, 0, 2); break;
                case "a_skelmissile": FaceTargetIf(); { var m = CustomMissile("RevenantTracer", 48, 0, 0, 0, 0, 2); if (m != null) { m.X += m.VX; m.Y += m.VY; m.Tracer = Target; } } break;
                case "a_skelwhoosh": FaceTargetIf(); Sound("skeleton/swing", 2, 1); break;
                case "a_skelfist": FaceTargetIf(); if (Target != null && InMelee(Target)) { Sound("skeleton/melee", 2, 1); DamageOther(Target, (W.Rng.Next(10) + 1) * 6, "Melee"); } break;
                case "a_fatraise": FaceTargetIf(); Sound("fatso/raiseguns", 2, 1); break;
                case "a_fatattack1": FaceTargetIf(); CustomMissile(S(0, "FatShot"), 32, 0, 0, 0, 0, 2); { var m = CustomMissile(S(0, "FatShot"), 32, 0, 0, 0, 0, 2); TurnMissile(m, 11.25); } break;
                case "a_fatattack2": FaceTargetIf(); CustomMissile(S(0, "FatShot"), 32, 0, 0, 0, 0, 2); { var m = CustomMissile(S(0, "FatShot"), 32, 0, 0, 0, 0, 2); TurnMissile(m, -22.5); } break;
                case "a_fatattack3":
                    FaceTargetIf();
                    { var m = CustomMissile(S(0, "FatShot"), 32, 0, 0, 0, 0, 2); TurnMissile(m, -5.625); }
                    { var m = CustomMissile(S(0, "FatShot"), 32, 0, 0, 0, 0, 2); TurnMissile(m, 5.625); }
                    break;
                case "a_cyberattack": FaceTargetIf(); CustomMissile("Rocket", 32, 0, 0, 0, 0, 2); break;
                case "a_painattack": FaceTargetIf(); PainShootSkull(Angle, S(0, "LostSoul")); break;
                case "a_paindie": Flags.Remove("SOLID"); for (int k = 1; k <= 3; k++) PainShootSkull(Angle + 90 * k, S(0, "LostSoul")); break;
                case "a_vilestart": Sound("vile/start", 2, 1); break;
                case "a_viletarget":
                    FaceTargetIf();
                    if (Target != null) { var f = W.Spawn(S(0, "ArchvileFire"), Target.X, Target.Y, Target.Z); if (f != null) { f.Target = this; f.Tracer = Target; Tracer = f; } }
                    break;
                case "a_vileattack":
                    FaceTargetIf();
                    if (Target != null && CanSee(Target))
                    {
                        Sound(S(0, "vile/stop"), 1, 1);
                        DamageOther(Target, I(1, 20), "Fire");
                        Target.VZ = I(4, 1000) * 1.0 / Math.Max(1, Target.IsPlayer ? 100 : Target.Class.Mass);
                        if (Tracer != null) { Tracer.X = Target.X; Tracer.Y = Target.Y; Tracer.RadiusDamage(this, I(2, 70), I(3, 70), true, "Fire"); }
                    }
                    break;
                case "a_startfire": Sound("vile/firestrt", 4, 1); goto case "a_fire";
                case "a_fire":
                    if (Tracer != null && Target != null && Target.CanSee(Tracer))
                    {
                        double a = Tracer.Angle * D2R;
                        X = Tracer.X + Math.Cos(a) * 24; Y = Tracer.Y + Math.Sin(a) * 24; Z = Tracer.Z;
                    }
                    break;
                case "a_firecrackle": Sound("vile/firecrkl", 4, 1); goto case "a_fire";
                case "a_babymetal": Sound("baby/walk", 4, 1); Chase(s); break;
                case "a_metal": Sound("spider/walk", 4, 1); Chase(s); break;
                case "a_hoof": Sound("cyber/hoof", 4, 1); Chase(s); break;
                case "a_freezedeathchunks": Remove(); break;

                // ---- sound
                case "a_playsound": case "a_startsound":
                    {
                        int ch = I(1, 4);
                        bool loop = s.Action == "a_playsound" ? B(3) : (I(2) & 1) != 0;
                        double vol = s.Action == "a_playsound" ? N(2, 1) : N(3, 1);
                        Sound(S(0, "weapons/pistol"), ch & 7, vol, loop, N(4, 1));
                        break;
                    }
                case "a_playsoundex": Sound(S(0), ChannelOf(S(1)), 1, B(2), N(3, 1)); break;
                case "a_playweaponsound": Sound(S(0), 1, 1); break;
                case "a_stopsound": W.Host.StopSound(this, I(0, 2) & 7); break;
                case "a_stopsoundex": W.Host.StopSound(this, ChannelOf(S(0))); break;

                // ---- nothing to do here
                case "a_queuecorpse": case "a_dequeuecorpse": case "a_bossdeath": case "a_keendie": case "a_brainspit": case "a_spawnfly": case "a_spawnsound": case "a_setfloorclip":
                case "a_unsetfloorclip": case "a_quake": case "a_quakeex": case "radius_quake": case "a_print": case "a_printbold": case "a_log":
                case "a_logint": case "a_logfloat": case "a_setcrosshair": case "a_zoomfactor": case "a_weaponready": case "a_setblend":
                case "acs_execute": case "acs_executealways": case "acs_namedexecute": case "acs_namedexecutealways": case "acs_namedexecutewithresult":
                case "acs_executewithresult": case "acs_suspend": case "acs_terminate": case "acs_namedterminate": case "callacs":
                case "setplayerproperty": case "thing_changetid": case "a_settid": case "a_setarg": case "a_setspecial": case "a_dropitem":
                case "a_setroll": { var a = Ptr(I(2)); if (a != null) a.Roll = N(0); break; }
                case "a_setfloorclip2": case "a_changecountflags": case "a_setmass": case "a_setdamagetype": case "a_setteleangle":
                case "a_clearsoundtarget": case "a_light": case "a_light0": case "a_light1": case "a_light2": case "a_lightinverse": case "a_setripperlevel":
                case "a_takefromsiblings": case "a_spawndebris": case "a_spawnparticle": case "a_overlay": case "a_overlayoffset": case "a_overlayflags":
                case "a_checkforreload": case "a_resetreloadcounter": case "a_gunflash": case "a_refire": case "a_lower": case "a_raise": case "a_firebullets":
                case "a_firecustommissile": case "a_custompunch": case "a_railattack": case "a_saw": case "a_selectweapon": case "a_setvisiblerotation":
                case "a_respawn": case "a_raisemaster": case "a_raisechildren": case "a_raisesiblings": case "a_raiseself": case "a_mushroom": case "a_bfgspray":
                case "a_throwgrenade": case "a_settics": case "a_changelinkflags": case "a_copyfriendliness": case "a_transferpointer": case "a_rearrangepointers":
                case "a_resetHealth": case "a_resethealth": case "a_setsize": case "a_fireprojectile": case "a_count": case "a_checkterrain": case "a_brainawake":
                case "a_braindie": case "a_brainpain": case "a_brainscream": case "a_brainexplode": case "a_setviewpitch": case "a_setviewangle":
                case "a_setchaseThreshold": case "a_setchasethreshold": case "a_clearlastheard": case "a_setmaxhealth":
                    break;
                default:
                    W.NoteUnknown(s.Action);
                    break;
            }
            _args = null;
        }

        private static string StripFlag(string f)
        {
            if (f == null) return "";
            int dot = f.LastIndexOf('.');
            return (dot >= 0 ? f.Substring(dot + 1) : f).ToUpperInvariant();
        }

        private static int ChannelOf(string s)
        {
            if (string.IsNullOrEmpty(s)) return 4;
            s = s.ToLowerInvariant();
            if (s.StartsWith("soundslot")) { int n; int.TryParse(s.Substring(9), out n); return n & 7; }
            if (s == "weapon") return 1;
            if (s == "voice") return 2;
            if (s == "item") return 3;
            return 4;
        }

        private static double DeltaAngle(double a, double b)
        {
            double d = (b - a) % 360;
            if (d > 180) d -= 360; if (d < -180) d += 360;
            return d;
        }

        private string PropStr(string key) { Expr[] v; return Class.Props.TryGetValue(key, out v) && v.Length > 0 ? v[0].Str(this) : null; }
        private double PropNum(string key, double def) { Expr[] v; return Class.Props.TryGetValue(key, out v) && v.Length > 0 ? v[0].Eval(this) : def; }
        private int DamageProp(string key) { Expr[] v; return Class.Props.TryGetValue(key, out v) && v.Length > 0 ? v[0].Int(this) : 0; }

        // ------------------------------------------------------------------ inventory

        private bool HasEnough(DActor a, string item, int amount)
        {
            int have = a.Count(item);
            if (amount <= 0)
            {
                var cls = W.Db.Get(item);
                int max = cls != null ? cls.MaxAmount : 1;
                return have > 0 && have >= Math.Max(1, max);
            }
            return have >= amount;
        }

        public int Count(string item)
        {
            if (string.IsNullOrEmpty(item)) return 0;
            int n;
            return Inv.TryGetValue(item, out n) ? n : 0;
        }

        public void Give(string item, int amount)
        {
            if (string.IsNullOrEmpty(item) || amount <= 0) return;
            var cls = W.Db.Get(item);
            if (cls != null && cls.Is("Health") && !IsPlayer) { Health += amount; return; }
            int max = cls != null ? cls.MaxAmount : 1;
            if (max <= 0) max = int.MaxValue;
            int have = Count(item);
            Inv[item] = (int)Math.Min((long)have + amount, max);
        }

        public void Take(string item, int amount)
        {
            if (string.IsNullOrEmpty(item)) return;
            int have = Count(item);
            if (have == 0) return;
            if (amount <= 0 || amount >= have) Inv.Remove(item); else Inv[item] = have - amount;
        }

        private void RadiusGive()
        {
            string item = S(0); double dist = N(1); int flags = I(2, 4); int amount = Math.Max(1, I(3, 1));
            if ((flags & 1) != 0) Give(item, amount);
            foreach (var o in W.Actors)
            {
                if (o == this || o.Removed) continue;
                bool ok = ((flags & 4) != 0 && o.IsMonster && o.Health > 0) || ((flags & 8) != 0 && !o.IsMonster && !o.IsMissile)
                          || ((flags & 32) != 0 && o.Has("CORPSE")) || ((flags & 2048) != 0 && o.IsMissile);
                if (!ok) continue;
                if (Dist3(o) <= dist) o.Give(item, amount);
            }
            if ((flags & 2) != 0 && Dist3(W.Player) <= dist) W.Player.Give(item, amount);
        }

        // ------------------------------------------------------------------ monster thinking

        private void Look()
        {
            var p = W.Player;
            bool see = false;
            if (p.Health > 0)
            {
                double dist = DistTo(p);
                bool behind = Math.Abs(DeltaAngle(Angle, AngleTo(p))) > 90 && !Has("LOOKALLAROUND");
                if (!(behind && dist > Class.MeleeRange) && CanSee(p)) see = true;
                if (Heard && !Ambush) see = true;
                if (Heard && Ambush && CanSee(p)) see = true;
            }
            if (!see) return;
            Target = p;
            Threshold = 0;
            if (Class.SeeSound != null) Sound(Class.SeeSound, 2, 1, false, Has("BOSS") ? 0 : 1);
            int st = Class.Label("See");
            if (st >= 0) Jump(st);
        }

        private bool InMelee(DActor t)
        {
            double range = Class.MeleeRange + t.Radius;
            if (DistTo(t) >= range) return false;
            if (t.Z > Z + Height || t.Z + t.Height < Z) return false;
            return CanSee(t);
        }

        private bool CheckMissileRange()
        {
            var t = Target;
            if (!CanSee(t)) return false;
            if (JustHit) { JustHit = false; return true; }
            if (ReactionTime > 0) return false;
            double dist = DistTo(t) - 64;
            if (Class.Label("Melee") < 0) dist -= 128;
            double maxRange = PropNum("maxtargetrange", 0);
            if (maxRange > 0 && DistTo(t) > maxRange) return false;
            if (Has("MISSILEMORE")) dist /= 2;
            if (Has("MISSILEEVENMORE")) dist /= 8;
            dist = Math.Min(dist, Class.MinMissileChance);
            return W.Rng.Next(256) >= dist;
        }

        /// <summary>A_Chase: Doom's chase step (attack when it can, else walk toward the target).</summary>
        private void Chase(DState s)
        {
            if (ReactionTime > 0) ReactionTime--;
            if (Threshold > 0) { if (Target == null || Target.Health <= 0) Threshold = 0; else Threshold--; }
            if (Target == null || Target.Health <= 0 || Target.Removed || (!Target.IsPlayer && !Target.Has("SHOOTABLE")))
            {
                Target = W.Player.Health > 0 ? W.Player : null;
                if (Target == null) { int sp = Class.Label("Spawn"); if (sp >= 0) Jump(sp); return; }
            }
            int flags = I(2);
            if (JustAttacked) { JustAttacked = false; NewChaseDir(); return; }

            string meleeName = S(0), missileName = S(1);
            int melee = HasArg(0) ? (string.IsNullOrEmpty(meleeName) || meleeName.StartsWith("_a_chase", StringComparison.OrdinalIgnoreCase) ? Class.Label("Melee") : FindLabelOrNone(meleeName)) : Class.Label("Melee");
            int missile = HasArg(1) ? (string.IsNullOrEmpty(missileName) || missileName.StartsWith("_a_chase", StringComparison.OrdinalIgnoreCase) ? Class.Label("Missile") : FindLabelOrNone(missileName)) : Class.Label("Missile");

            if (melee >= 0 && InMelee(Target))
            {
                if (Class.AttackSound != null) Sound(Class.AttackSound, 1, 1);
                Jump(melee);
                return;
            }
            if (missile >= 0 && MoveCount <= 0 && CheckMissileRange())
            {
                Jump(missile);
                JustAttacked = true;
                return;
            }
            if ((flags & 16) == 0) // CHF_DONTMOVE
            {
                if (--MoveCount < 0 || !StepToward(Target)) NewChaseDir();
            }
            if (Class.ActiveSound != null && (flags & 2) == 0 && W.Rng.Next(256) < 3) Sound(Class.ActiveSound, 2, 1);
        }

        private int FindLabelOrNone(string name) { int i = FindLabel(name); return i < 0 ? -1 : i; }

        private void NewChaseDir()
        {
            MoveCount = W.Rng.Next(16);
            double a = W.Rng.NextDouble() * Math.PI * 2, d = 64 + W.Rng.NextDouble() * 96;
            _wanderX = Math.Cos(a) * d; _wanderY = Math.Sin(a) * d;
        }

        private bool StepToward(DActor t)
        {
            double gx = t.X, gy = t.Y;
            if (DistTo(t) > 256) { gx += _wanderX; gy += _wanderY; }
            double speed = Speed;
            if (speed <= 0) return true;
            double nx, ny, nz;
            if (!W.Host.Walk(this, gx, gy, speed, out nx, out ny, out nz)) return false;
            double dx = nx - X, dy = ny - Y;
            if (dx * dx + dy * dy > 0.01)
            {
                double want = Math.Atan2(dy, dx) * 180 / Math.PI;
                double d = DeltaAngle(Angle, want);
                Angle += Math.Max(-45, Math.Min(45, d));
            }
            X = nx; Y = ny;
            if (Has("FLOAT"))
            {
                double want = t.Z + t.Height / 2 - Height / 2;
                if (Math.Abs(want - Z) > 4) Z += Math.Sign(want - Z) * 4;
                double f, c;
                W.Host.Sector(X, Y, out f, out c);
                if (!double.IsNaN(f)) Z = Math.Max(f, Math.Min(c - Height, Z));
            }
            else if (!Has("NOGRAVITY") && Math.Abs(nz - Z) < 32) Z = nz;
            return true;
        }

        private void Wander()
        {
            if (--MoveCount < 0) NewChaseDir();
            double nx, ny, nz;
            if (Speed > 0 && W.Host.Walk(this, X + _wanderX, Y + _wanderY, Speed, out nx, out ny, out nz))
            {
                double dx = nx - X, dy = ny - Y;
                if (dx * dx + dy * dy > 0.01) Angle = Math.Atan2(dy, dx) * 180 / Math.PI;
                X = nx; Y = ny;
                if (!Has("FLOAT") && !Has("NOGRAVITY") && Math.Abs(nz - Z) < 32) Z = nz;
            }
            else NewChaseDir();
        }

        private void FaceActor(DActor t)
        {
            Angle = AngleTo(t);
            double dz = (t.Z + t.Height / 2) - (Z + Height / 2);
            Pitch = -Math.Atan2(dz, Math.Max(1, DistTo(t))) * 180 / Math.PI;
        }

        private void FaceTargetIf() { if (Target != null) FaceActor(Target); }

        private void Refire(int chance, int labelArg)
        {
            FaceTargetIf();
            if (W.Rng.Next(256) < chance) return;
            if (Target == null || Target.Health <= 0 || !CanSee(Target))
            {
                int st = labelArg > 0 && HasArg(labelArg) ? StateArg(labelArg) : Class.Label("See");
                if (st >= 0) Jump(st);
            }
        }

        // ------------------------------------------------------------------ attacks

        private void DamageOther(DActor t, int dmg, string type)
        {
            if (t == null || dmg <= 0) return;
            if (t.IsPlayer) W.Host.HurtPlayer(dmg, this, type);
            else
            {
                if (!t.Has("NOBLOOD")) t.SpawnBlood(t.X, t.Y, t.Z + t.Height / 2, AngleTo(t) + 180, dmg);
                t.DamageMobj(dmg, this, this, type);
            }
        }

        private void MeleeAttack(int dmg, string hitSound, string missSound, string type)
        {
            if (Target == null) return;
            FaceActor(Target);
            if (InMelee(Target))
            {
                if (hitSound != null) Sound(hitSound, 1, 1);
                DamageOther(Target, dmg, type);
            }
            else if (missSound != null) Sound(missSound, 1, 1);
        }

        private void MeleeOrMissile(int dmg, string meleeSound, string missile)
        {
            if (Target == null) return;
            FaceActor(Target);
            if (InMelee(Target)) { if (meleeSound != null) Sound(meleeSound, 1, 1); DamageOther(Target, dmg, "Melee"); }
            else CustomMissile(missile, 32, 0, 0, 0, 0, 2);
        }

        /// <summary>A_CustomMissile / A_SpawnProjectile.</summary>
        private DActor CustomMissile(string type, double height, double ofs, double angle, int flags, double pitch, int ptr)
        {
            if (string.IsNullOrEmpty(type)) return null;
            var cls = W.Db.Spawnable(type);
            if (cls == null) { W.Spawn(type, X, Y, Z); return null; }
            double sa = (Angle - 90) * D2R;
            double x = X + Math.Cos(sa) * ofs, y = Y + Math.Sin(sa) * ofs, z = Z + height;
            var m = W.Spawn(cls, x, y, z);
            if (m == null) return null;
            double speed = m.Speed;
            double dirAngle, up; // up: degrees above horizontal
            var aimAt = (flags & 2) == 0 ? Ptr(ptr, Target) : null;
            if (aimAt != null && aimAt != this)
            {
                double ax = (flags & 1) != 0 ? x : X, ay = (flags & 1) != 0 ? y : Y;
                dirAngle = DWorld.AngleTo(ax, ay, aimAt.X, aimAt.Y) + angle;
                double dist = Math.Sqrt(DWorld.Dist2(aimAt.X - ax, aimAt.Y - ay));
                double tz = aimAt.Z + aimAt.Height * (aimAt.IsPlayer ? 0.6 : 0.5);
                up = Math.Atan2(tz - (z + m.Height / 2), Math.Max(1, dist)) * 180 / Math.PI;
                if ((flags & 32) != 0) up += pitch;
                if ((flags & 16) != 0) up = pitch;
                // A partly invisible target is harder to hit.
                if (aimAt.Has("SHADOW")) dirAngle += (W.Rng.Next(256) - W.Rng.Next(256)) * 45.0 / 256;
            }
            else
            {
                // CMF_AIMDIRECTION: along the shooter's facing; the pitch argument tilts it up.
                dirAngle = ((flags & 128) != 0 ? 0 : Angle) + angle;
                up = pitch + ((flags & 32) != 0 ? -Pitch : 0);
            }
            double cp = Math.Cos(up * D2R);
            m.Angle = dirAngle; m.Pitch = -up;
            m.VX = Math.Cos(dirAngle * D2R) * cp * speed;
            m.VY = Math.Sin(dirAngle * D2R) * cp * speed;
            m.VZ = Math.Sin(up * D2R) * speed;
            m.Target = this;
            if (m.Has("SEEKERMISSILE")) m.Tracer = Target;
            if (m.Class.SeeSound != null) m.Sound(m.Class.SeeSound, 4, 1);
            // P_CheckMissileSpawn: a half step, so it can't spawn inside the shooter, and dies at once in a wall.
            if (m.IsMissile && !m.Removed)
            {
                double frac, nx, ny, nz;
                if (W.Host.Trace(X, Y, z, m.X + m.VX / 2, m.Y + m.VY / 2, z + m.VZ / 2, out frac, out nx, out ny, out nz)) m.Explode(null, true);
                else { m.X += m.VX / 2; m.Y += m.VY / 2; m.Z += m.VZ / 2; }
            }
            return m;
        }

        private static void TurnMissile(DActor m, double deg)
        {
            if (m == null) return;
            double sp = Math.Sqrt(m.VX * m.VX + m.VY * m.VY);
            m.Angle += deg;
            m.VX = Math.Cos(m.Angle * D2R) * sp; m.VY = Math.Sin(m.Angle * D2R) * sp;
        }

        private void CustomBullets()
        {
            double spreadXY = N(0), spreadZ = N(1);
            int count = I(2, 1), dmg = I(3); string puff = S(4, "BulletPuff");
            double range = N(5, 0); int flags = I(6);
            if (range <= 0) range = 2048;
            var t = Ptr(I(7, 2), Target);
            if (t != null && (flags & 1) == 0) FaceActor(t);
            if (Class.AttackSound != null) Sound(Class.AttackSound, 1, 1);
            double spawnHeight = HasArg(9) ? N(9) : 32;
            for (int i = 0; i < Math.Max(1, count); i++)
            {
                int d = (flags & 2) != 0 ? dmg : dmg * (W.Rng.Next(3) + 1);
                double ax = (flags & 4) != 0 ? spreadXY : (W.Rng.NextDouble() * 2 - 1) * spreadXY;
                double az = (flags & 4) != 0 ? spreadZ : (W.Rng.NextDouble() * 2 - 1) * spreadZ;
                HitscanFrom(spawnHeight, Angle + ax, ((flags & 8) != 0 ? 0 : Pitch) + az, range, d, puff, "Hitscan");
            }
        }

        private void Bullet(double spread, double spreadZ, int dmg, string puff)
        {
            double ax = (W.Rng.Next(256) - W.Rng.Next(256)) * spread / 256;
            HitscanFrom(32, Angle + ax, Pitch, 2048, dmg, puff, null);
        }

        /// <summary>A bullet: the first of the player, a shootable actor or a wall along the line takes it.</summary>
        private void HitscanFrom(double height, double angle, double pitch, double range, int dmg, string puff, string type)
        {
            double cp = Math.Cos(pitch * D2R);
            double dx = Math.Cos(angle * D2R) * cp, dy = Math.Sin(angle * D2R) * cp, dz = -Math.Sin(pitch * D2R);
            double x0 = X, y0 = Y, z0 = Z + Math.Min(height, Height * 0.8);
            double x1 = x0 + dx * range, y1 = y0 + dy * range, z1 = z0 + dz * range;
            double best = 1; DActor hit = null;
            double frac, nx, ny, nz;
            if (W.Host.Trace(x0, y0, z0, x1, y1, z1, out frac, out nx, out ny, out nz)) best = frac;
            foreach (var o in Candidates())
            {
                if (o == this || o.Removed || (!o.IsPlayer && !o.Has("SHOOTABLE"))) continue;
                double t;
                if (RayCylinder(x0, y0, z0, x1 - x0, y1 - y0, z1 - z0, o, out t) && t < best) { best = t; hit = o; }
            }
            double hx = x0 + (x1 - x0) * best, hy = y0 + (y1 - y0) * best, hz = z0 + (z1 - z0) * best;
            if (hit != null)
            {
                if (hit.IsPlayer) W.Host.HurtPlayer(dmg, this, type);
                else
                {
                    if (!hit.Has("NOBLOOD")) hit.SpawnBlood(hx, hy, hz, angle + 180, dmg);
                    else if (puff != null) W.Spawn(puff, hx - dx * 4, hy - dy * 4, hz);
                    hit.DamageMobj(dmg, this, this, type);
                }
            }
            else if (best < 1 && puff != null)
            {
                var p = W.Spawn(puff, hx - dx * 4, hy - dy * 4, hz);
                if (p != null) { p.Angle = angle + 180; p.Target = this; p.VZ = p.Has("NOGRAVITY") ? 0 : 1; }
            }
        }

        private static bool RayCylinder(double x0, double y0, double z0, double dx, double dy, double dz, DActor o, out double t)
        {
            t = 1;
            double ox = x0 - o.X, oy = y0 - o.Y, r = o.Radius;
            double a = dx * dx + dy * dy, b = 2 * (ox * dx + oy * dy), c = ox * ox + oy * oy - r * r;
            if (a < 1e-9) return false;
            double disc = b * b - 4 * a * c;
            if (disc < 0) return false;
            double tt = (-b - Math.Sqrt(disc)) / (2 * a);
            if (tt < 0) { if (c > 0) return false; tt = 0; }
            if (tt > 1) return false;
            double z = z0 + dz * tt;
            if (z < o.Z || z > o.Z + o.Height) return false;
            t = tt;
            return true;
        }

        private void ExplodeAction()
        {
            int dmg = HasArg(0) && N(0) >= 0 ? I(0) : (int)PropNum("explosiondamage", 128);
            int dist = HasArg(1) && N(1) >= 0 ? I(1) : (int)PropNum("explosionradius", dmg);
            int flags = HasArg(2) ? I(2) : 1;
            string type = PropStr("damagetype");
            RadiusDamage(Target ?? this, dmg, dist, (flags & 1) != 0, type);
            if (B(3)) W.Alert(X, Y, Z, 2048);
        }

        /// <summary>P_RadiusAttack: full damage at the centre, falling off to nothing at the edge, through line of sight.</summary>
        public void RadiusDamage(DActor source, int damage, int distance, bool hurtSource, string type)
        {
            if (distance <= 0) distance = damage;
            if (damage <= 0) return;
            foreach (var o in Candidates())
            {
                if (o.Removed || (!o.IsPlayer && !o.Has("SHOOTABLE")) || o.Has("NORADIUSDMG")) continue;
                if (o == source && !hurtSource) continue;
                double dist = Math.Max(0, Dist3(o) - o.Radius);
                if (dist >= distance) continue;
                if (!W.Host.Sight(X, Y, Z + 4, o.X, o.Y, o.Z + o.Height / 2)) continue;
                int d = (int)(damage * (distance - dist) / distance);
                if (d <= 0) continue;
                if (o.IsPlayer) W.Host.HurtPlayer(d, source, type);
                else o.DamageMobj(d, this, source, type);
            }
        }

        private void RadiusThrust(double force, double distance, int flags)
        {
            if (distance <= 0) distance = force;
            foreach (var o in W.Actors)
            {
                if (o == this || o.Removed || o.IsMissile) continue;
                double d = Dist3(o);
                if (d >= distance || d < 1) continue;
                double f = force * (distance - d) / distance / Math.Max(1, o.Class.Mass) * 10;
                double a = AngleTo(o) * D2R;
                o.VX += Math.Cos(a) * f; o.VY += Math.Sin(a) * f;
            }
        }

        private void SkullAttack(double speed)
        {
            if (Target == null) return;
            Flags.Add("SKULLFLY");
            if (Class.AttackSound != null) Sound(Class.AttackSound, 2, 1);
            FaceActor(Target);
            double dist = Math.Max(1, DistTo(Target));
            VX = Math.Cos(Angle * D2R) * speed; VY = Math.Sin(Angle * D2R) * speed;
            VZ = ((Target.Z + Target.Height / 2) - Z) / (dist / speed);
        }

        private void PainShootSkull(double angle, string cls)
        {
            int souls = 0;
            foreach (var o in W.Actors) if (o.Class.Is("LostSoul") && o.Health > 0) souls++;
            if (souls > 20) return;
            var c = W.Db.Spawnable(cls);
            if (c == null) return;
            double prestep = 4 + 3 * (Radius + c.Radius) / 2;
            double a = angle * D2R;
            var s = W.Spawn(c, X + Math.Cos(a) * prestep, Y + Math.Sin(a) * prestep, Z + 8);
            if (s == null) return;
            if (!W.Host.Sight(X, Y, Z + 8, s.X, s.Y, s.Z)) { s.DamageMobj(10000, this, this, null); return; }
            s.Target = Target;
            s.Angle = angle;
            s.SkullAttack(s.Class.Speed > 0 ? 20 : 20);
        }

        private void Seek(double threshold, double maxTurn)
        {
            var t = Tracer;
            if (t == null || t.Health <= 0) return;
            double want = AngleTo(t);
            double d = DeltaAngle(Angle, want);
            double turn = Math.Abs(d) > threshold ? Math.Sign(d) * Math.Min(Math.Abs(d), maxTurn) : d / 2;
            Angle += turn;
            double sp = Math.Max(1, Speed);
            VX = Math.Cos(Angle * D2R) * sp; VY = Math.Sin(Angle * D2R) * sp;
            double dist = Math.Max(1, DistTo(t));
            double dz = (t.Z + t.Height / 2) - (Z + Height / 2);
            double wantVz = dz / (dist / sp);
            VZ += Math.Max(-1, Math.Min(1, wantVz - VZ));
        }

        private void Warp()
        {
            var to = Ptr(I(0, 0));
            if (to == null || to == this) return;
            double xo = N(1), yo = N(2), zo = N(3), ang = N(4); int flags = I(5);
            double baseAngle = (flags & 4) != 0 ? Angle : to.Angle;
            double nx, ny;
            if ((flags & 1) != 0) { nx = to.X + xo; ny = to.Y + yo; }
            else
            {
                double c = Math.Cos(baseAngle * D2R), s = Math.Sin(baseAngle * D2R);
                nx = to.X + xo * c + yo * s; ny = to.Y + xo * s - yo * c;
            }
            if ((flags & 0x200) != 0) { JumpArg(6); return; } // test only
            X = nx; Y = ny; Z = to.Z + zo;
            if ((flags & 0x100) != 0) Z = FloorZ + zo;
            Angle = (flags & 2) != 0 ? ang : baseAngle + ang;
            if ((flags & 0x80) != 0) { VX = VY = VZ = 0; }
            if ((flags & 0x4000) != 0) { VX = to.VX; VY = to.VY; VZ = to.VZ; }
            PrevX = X; PrevY = Y; PrevZ = Z;
            JumpArg(6);
        }

        private void SpawnItem()
        {
            string type = S(0, "Unknown");
            var cls = W.Db.Spawnable(type);
            if (cls == null) { W.Spawn(type, X, Y, Z); return; }
            double dist = N(1);
            if (dist == 0) dist = Radius + cls.Radius;
            double a = Angle * D2R;
            var m = W.Spawn(cls, X + Math.Cos(a) * dist, Y + Math.Sin(a) * dist, Z + N(2));
            if (m == null) return;
            m.Angle = Angle;
            if (m.IsMissile) m.Target = this;
            else { m.Master = this; }
            m.Ambush = Ambush;
        }

        private void SpawnItemEx()
        {
            int fail = I(9);
            if (fail > 0 && W.Rng.Next(256) < fail) return;
            string type = S(0, "Unknown");
            double xo = N(1), yo = N(2), zo = N(3), xv = N(4), yv = N(5), zv = N(6), ang = N(7);
            int flags = I(8);
            double c = Math.Cos(Angle * D2R), s = Math.Sin(Angle * D2R);
            double x, y;
            if ((flags & 2) != 0) { x = X + xo; y = Y + yo; }
            else { x = X + xo * c + yo * s; y = Y + xo * s - yo * c; }
            double na = (flags & 4) != 0 ? ang : Angle + ang;
            var m = W.Spawn(type, x, y, Z + zo);
            if (m == null) return;
            if ((flags & 8) == 0)
            {
                double c2 = Math.Cos(na * D2R), s2 = Math.Sin(na * D2R);
                m.VX = xv * c2 + yv * s2; m.VY = xv * s2 - yv * c2;
            }
            else { m.VX = xv; m.VY = yv; }
            m.VZ = zv;
            m.Angle = na;
            if ((flags & (1 << 10)) != 0) { m.Target = Target; m.Master = Master; m.Tracer = Tracer; }
            if (m.IsMissile && (flags & (1 << 23)) == 0) m.Target = this;
            if ((flags & 16) != 0) m.Master = this;
            if ((flags & (1 << 20)) != 0) m.Target = this;
            if ((flags & (1 << 21)) != 0) m.Tracer = this;
            if ((flags & (1 << 26)) != 0) Target = m;
            if ((flags & (1 << 27)) != 0) Master = m;
            if ((flags & (1 << 28)) != 0) Tracer = m;
            if ((flags & (1 << 14)) != 0) { m.ScaleX = ScaleX; m.ScaleY = ScaleY; }
            if ((flags & (1 << 18)) != 0) m.Alpha = Alpha;
            if ((flags & (1 << 24)) != 0) { m.Sprite = Sprite; m.Frame = Frame; }
            if ((flags & 512) != 0) m.Pitch = Pitch;
            if ((flags & 256) != 0) m.Ambush = Ambush;
        }

        // ------------------------------------------------------------------ expression context

        public Random Rng { get { return W.Rng; } }

        public bool TryVar(string name, out double v)
        {
            switch (name)
            {
                case "health": v = Health; return true;
                case "angle": v = Angle; return true;
                case "pitch": v = Pitch; return true;
                case "roll": v = Roll; return true;
                case "x": v = X; return true;
                case "y": v = Y; return true;
                case "z": v = Z; return true;
                case "velx": case "momx": v = VX; return true;
                case "vely": case "momy": v = VY; return true;
                case "velz": case "momz": v = VZ; return true;
                case "floorz": v = FloorZ; return true;
                case "ceilingz": v = CeilZ; return true;
                case "alpha": v = Alpha; return true;
                case "scalex": v = ScaleX; return true;
                case "scaley": v = ScaleY; return true;
                case "mass": v = Class.Mass; return true;
                case "radius": v = Radius; return true;
                case "height": v = Height; return true;
                case "speed": v = Speed; return true;
                case "waterlevel": v = 0; return true;
                case "threshold": v = Threshold; return true;
                case "reactiontime": v = ReactionTime; return true;
                case "meleerange": v = Class.MeleeRange; return true;
                case "special": case "tid": case "accuracy": case "stamina": case "score": v = 0; return true;
                case "gametic": case "level.time": v = W.Tic; return true;
                case "damage": v = Class.Damage != null ? Class.Damage.Eval(this) : 0; return true;
            }
            if (Vars.TryGetValue(name, out v)) return true;
            v = 0;
            return false;
        }

        public bool TryArrayVar(string name, int index, out double v)
        {
            double[] a;
            if (Arrays.TryGetValue(name, out a) && index >= 0 && index < a.Length) { v = a[index]; return true; }
            v = 0;
            return false;
        }

        public double Call(string fn, Expr[] args)
        {
            Func<int, string> s = i => i < args.Length ? args[i].Str(this) : null;
            Func<int, int> n = i => i < args.Length ? args[i].Int(this) : 0;
            switch (fn)
            {
                case "countinv": { var a = Ptr(n(1)); return a != null ? a.Count(s(0)) : 0; }
                case "getcvar": case "getcvarstring": { double v; return W.Db.CVars.TryGetValue(s(0) ?? "", out v) ? v : 0; }
                case "callacs": case "acs_namedexecutewithresult": case "acs_executewithresult": return 0;
                case "getdistance":
                    {
                        var a = Ptr(args.Length > 1 ? n(1) : 2, Target);
                        if (a == null || a == this) return 0;
                        return n(0) != 0 ? Dist3(a) : DistTo(a);
                    }
                case "getangle":
                    {
                        var a = Ptr(args.Length > 1 ? n(1) : 2, Target);
                        if (a == null) return 0;
                        double ang = AngleTo(a);
                        return (n(0) & 1) != 0 ? DeltaAngle(Angle, ang) : ang;
                    }
                case "checkclass":
                    {
                        var a = Ptr(args.Length > 1 ? n(1) : 0);
                        if (a == null) return 0;
                        return (args.Length > 2 && n(2) != 0) ? (a.Class.Is(s(0)) ? 1 : 0) : (string.Equals(a.Class.Name, s(0), StringComparison.OrdinalIgnoreCase) ? 1 : 0);
                    }
                case "ispointerequal": return Ptr(n(0)) == Ptr(n(1)) ? 1 : 0;
                case "getspawnhealth": return SpawnHealth;
                case "getgibhealth": return Class.GibHealth != int.MinValue ? Class.GibHealth : -SpawnHealth;
                case "getmissiledamage": return Class.Damage != null ? Class.Damage.Eval(this) : 0;
                case "getcrouchfactor": return 1;
                case "getzat": { double f, c; W.Host.Sector(X, Y, out f, out c); return double.IsNaN(f) ? 0 : f; }
                case "checksight": return W.Player.CanSee(this) ? 1 : 0;
                case "isactorplayingsound": return 0;
                case "playerclass": case "playernumber": case "playercount": return 0;
                case "getplayerinput": return 0;
                case "gameskill": return W.Skill;
                case "gametype": return 0;
                case "getactorpitch": return Pitch;
                case "getactorangle": return Angle;
                case "getactorz": return Z;
            }
            return 0;
        }
    }
}
