using System;
using System.Collections.Generic;
using System.Globalization;

namespace DoomLoader.Doom.Decorate
{
    /// <summary>What an expression reads: the actor running it (variables, functions like CountInv) and constants.</summary>
    public interface IExprContext
    {
        bool TryVar(string name, out double v);
        bool TryArrayVar(string name, int index, out double v);
        double Call(string fn, Expr[] args);
        Random Rng { get; }
    }

    public abstract class Expr
    {
        public abstract double Eval(IExprContext c);
        /// <summary>The text value (strings, and identifiers used as class / state names).</summary>
        public virtual string Str(IExprContext c) { return Eval(c).ToString(CultureInfo.InvariantCulture); }
        public virtual bool IsConst { get { return false; } }
        public int Int(IExprContext c) { double v = Eval(c); return double.IsNaN(v) ? 0 : (int)v; }
        public bool Bool(IExprContext c) { return Eval(c) != 0; }

        // ------------------------------------------------------------------ parsing

        public static Expr Parse(TokenStream ts) { return Ternary(ts); }

        /// <summary>How many parentheses / brackets deep the parser is. At the top level (a property's value) a '+' or
        /// '-' before a name that isn't a constant is the actor's next flag ("Mass 1" then "+NOBLOCKMAP"), not a sum.</summary>
        [ThreadStatic] private static int _nest;

        /// <summary>An expression in a delimited place (an action argument, a constant's value): '+' is always a sum.</summary>
        public static Expr ParseNested(TokenStream ts)
        {
            _nest++;
            try { return Parse(ts); }
            finally { _nest--; }
        }

        private static bool FlagFollows(TokenStream ts, Token op)
        {
            if (_nest > 0 || (op.Text != "+" && op.Text != "-")) return false;
            var next = ts.PeekAt(1);
            if (next.Kind != Tok.Ident) return false;
            if (ts.PeekAt(2).Is("(")) return false; // a function call
            double v;
            return !Constants.TryGet(next.Text.ToLowerInvariant(), out v);
        }

        private static Expr Ternary(TokenStream ts)
        {
            var c = Binary(ts, 0);
            if (ts.Accept("?"))
            {
                var a = Ternary(ts);
                ts.Expect(":");
                var b = Ternary(ts);
                return new Cond(c, a, b);
            }
            return c;
        }

        private static readonly string[][] Levels =
        {
            new[] { "||" }, new[] { "&&" }, new[] { "|" }, new[] { "^" }, new[] { "&" },
            new[] { "==", "!=" }, new[] { "<", ">", "<=", ">=" }, new[] { "<<", ">>", ">>>" },
            new[] { "+", "-" }, new[] { "*", "/", "%" },
        };

        private static Expr Binary(TokenStream ts, int level)
        {
            if (level >= Levels.Length) return Unary(ts);
            var left = Binary(ts, level + 1);
            while (true)
            {
                var t = ts.Peek;
                if (t.Kind != Tok.Punct || Array.IndexOf(Levels[level], t.Text) < 0) return left;
                if (FlagFollows(ts, t)) return left;
                ts.Next();
                left = new Bin(t.Text, left, Binary(ts, level + 1));
            }
        }

        private static Expr Unary(TokenStream ts)
        {
            if (ts.Accept("-")) return new Un("-", Unary(ts));
            if (ts.Accept("+")) return Unary(ts);
            if (ts.Accept("!")) return new Un("!", Unary(ts));
            if (ts.Accept("~")) return new Un("~", Unary(ts));
            return Primary(ts);
        }

        private static Expr Primary(TokenStream ts)
        {
            var t = ts.Next();
            switch (t.Kind)
            {
                case Tok.Number: return new Num(t.Value);
                case Tok.String: return new Str_(t.Text);
                case Tok.Punct:
                    if (t.Text == "(")
                    {
                        _nest++;
                        try { var e = Parse(ts); ts.Expect(")"); return e; }
                        finally { _nest--; }
                    }
                    throw ts.Error("unexpected '" + t.Text + "' in expression");
                case Tok.Ident:
                    {
                        string name = t.Text;
                        string lower = name.ToLowerInvariant();
                        if (lower == "true") return new Num(1);
                        if (lower == "false") return new Num(0);
                        // random[seedname](a, b): the [name] picks an RNG; any will do.
                        if (ts.Peek.Is("[") && (lower == "random" || lower == "frandom" || lower == "random2" || lower == "randompick" || lower == "frandompick"))
                        {
                            ts.Next(); while (!ts.AtEnd && !ts.Peek.Is("]")) ts.Next(); ts.Expect("]");
                        }
                        if (ts.Peek.Is("("))
                        {
                            ts.Next();
                            var args = new List<Expr>();
                            _nest++;
                            try
                            {
                                if (!ts.Peek.Is(")"))
                                {
                                    do { args.Add(Parse(ts)); } while (ts.Accept(","));
                                }
                                ts.Expect(")");
                            }
                            finally { _nest--; }
                            return new Call(lower, args.ToArray());
                        }
                        if (ts.Peek.Is("["))
                        {
                            ts.Next();
                            _nest++;
                            Expr idx;
                            try { idx = Parse(ts); ts.Expect("]"); }
                            finally { _nest--; }
                            return new Index(lower, idx);
                        }
                        return new Var(name);
                    }
            }
            throw ts.Error("unexpected end of expression");
        }

        // ------------------------------------------------------------------ nodes

        public sealed class Num : Expr
        {
            public readonly double V;
            public Num(double v) { V = v; }
            public override double Eval(IExprContext c) { return V; }
            public override bool IsConst { get { return true; } }
        }

        public sealed class Str_ : Expr
        {
            public readonly string S;
            public Str_(string s) { S = s; }
            public override double Eval(IExprContext c)
            {
                double v;
                return double.TryParse(S, NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
            }
            public override string Str(IExprContext c) { return S; }
            public override bool IsConst { get { return true; } }
        }

        public sealed class Var : Expr
        {
            public readonly string Name, Lower;
            public Var(string n) { Name = n; Lower = n.ToLowerInvariant(); }
            public override double Eval(IExprContext c)
            {
                double v;
                if (Constants.TryGet(Lower, out v)) return v;
                if (c != null && c.TryVar(Lower, out v)) return v;
                return 0;
            }
            /// <summary>Unquoted names are class / state names when used that way.</summary>
            public override string Str(IExprContext c) { return Name; }
        }

        public sealed class Index : Expr
        {
            public readonly string Name; public readonly Expr I;
            public Index(string n, Expr i) { Name = n; I = i; }
            public override double Eval(IExprContext c)
            {
                double v;
                return c != null && c.TryArrayVar(Name, I.Int(c), out v) ? v : 0;
            }
        }

        public sealed class Un : Expr
        {
            public readonly string Op; public readonly Expr A;
            public Un(string op, Expr a) { Op = op; A = a; }
            public override double Eval(IExprContext c)
            {
                double a = A.Eval(c);
                switch (Op)
                {
                    case "-": return -a;
                    case "!": return a == 0 ? 1 : 0;
                    default: return ~(long)a;
                }
            }
            public override bool IsConst { get { return A.IsConst; } }
        }

        public sealed class Bin : Expr
        {
            public readonly string Op; public readonly Expr A, B;
            public Bin(string op, Expr a, Expr b) { Op = op; A = a; B = b; }
            public override double Eval(IExprContext c)
            {
                if (Op == "&&") return A.Eval(c) != 0 && B.Eval(c) != 0 ? 1 : 0;
                if (Op == "||") return A.Eval(c) != 0 || B.Eval(c) != 0 ? 1 : 0;
                double a = A.Eval(c), b = B.Eval(c);
                switch (Op)
                {
                    case "+": return a + b;
                    case "-": return a - b;
                    case "*": return a * b;
                    case "/": return b == 0 ? 0 : (IsInt(a) && IsInt(b) ? Math.Truncate(a / b) : a / b);
                    case "%": return b == 0 ? 0 : a % b;
                    case "<": return a < b ? 1 : 0;
                    case ">": return a > b ? 1 : 0;
                    case "<=": return a <= b ? 1 : 0;
                    case ">=": return a >= b ? 1 : 0;
                    case "==": return a == b ? 1 : 0;
                    case "!=": return a != b ? 1 : 0;
                    case "&": return (long)a & (long)b;
                    case "|": return (long)a | (long)b;
                    case "^": return (long)a ^ (long)b;
                    case "<<": return (long)a << (int)b;
                    case ">>": return (long)a >> (int)b;
                    case ">>>": return (long)((ulong)(long)a >> (int)b);
                }
                return 0;
            }
            private static bool IsInt(double v) { return v == Math.Floor(v) && Math.Abs(v) < 1e15; }
            public override bool IsConst { get { return A.IsConst && B.IsConst; } }
        }

        public sealed class Cond : Expr
        {
            public readonly Expr C, A, B;
            public Cond(Expr c, Expr a, Expr b) { C = c; A = a; B = b; }
            public override double Eval(IExprContext c) { return C.Eval(c) != 0 ? A.Eval(c) : B.Eval(c); }
            public override string Str(IExprContext c) { return C.Eval(c) != 0 ? A.Str(c) : B.Str(c); }
        }

        public sealed class Call : Expr
        {
            public readonly string Fn; public readonly Expr[] Args;
            public Call(string fn, Expr[] a) { Fn = fn; Args = a; }
            public override double Eval(IExprContext c)
            {
                var r = c != null ? c.Rng : Shared;
                switch (Fn)
                {
                    case "random":
                        {
                            if (Args.Length < 2) return r.Next(256);
                            int a = Args[0].Int(c), b = Args[1].Int(c);
                            if (a > b) { int t = a; a = b; b = t; }
                            return a + r.Next(b - a + 1);
                        }
                    case "frandom":
                        {
                            if (Args.Length < 2) return r.NextDouble();
                            double a = Args[0].Eval(c), b = Args[1].Eval(c);
                            return a + r.NextDouble() * (b - a);
                        }
                    case "random2":
                        {
                            int mask = Args.Length > 0 ? Args[0].Int(c) : 255;
                            return (r.Next(256) & mask) - (r.Next(256) & mask);
                        }
                    case "randompick": case "frandompick":
                        return Args.Length == 0 ? 0 : Args[r.Next(Args.Length)].Eval(c);
                    case "abs": return Math.Abs(Arg(c, 0));
                    case "sin": return Math.Sin(Arg(c, 0) * Math.PI / 180);
                    case "cos": return Math.Cos(Arg(c, 0) * Math.PI / 180);
                    case "tan": return Math.Tan(Arg(c, 0) * Math.PI / 180);
                    case "sqrt": return Math.Sqrt(Math.Max(0, Arg(c, 0)));
                    case "min": return Math.Min(Arg(c, 0), Arg(c, 1));
                    case "max": return Math.Max(Arg(c, 0), Arg(c, 1));
                    case "clamp": return Math.Max(Arg(c, 1), Math.Min(Arg(c, 2), Arg(c, 0)));
                    case "atan2": case "vectorangle": return Math.Atan2(Arg(c, 0), Arg(c, 1)) * 180 / Math.PI;
                }
                return c != null ? c.Call(Fn, Args) : 0;
            }
            private double Arg(IExprContext c, int i) { return i < Args.Length ? Args[i].Eval(c) : 0; }
            private static readonly Random Shared = new Random();
        }
    }

    /// <summary>GZDoom's named constants that DECORATE passes as flags (SXF_, CMF_, ...) and a few others.</summary>
    public static class Constants
    {
        private static readonly Dictionary<string, double> Map = new Dictionary<string, double>();
        public static readonly Dictionary<string, double> User = new Dictionary<string, double>(); // const int ... in DECORATE

        public static bool TryGet(string lower, out double v)
        {
            return Map.TryGetValue(lower, out v) || User.TryGetValue(lower, out v);
        }

        private static void Add(string name, double v) { Map[name.ToLowerInvariant()] = v; }

        static Constants()
        {
            string[] sxf = { "TRANSFERTRANSLATION", "ABSOLUTEPOSITION", "ABSOLUTEANGLE", "ABSOLUTEVELOCITY", "SETMASTER", "NOCHECKPOSITION",
                             "TELEFRAG", "CLIENTSIDE", "TRANSFERAMBUSHFLAG", "TRANSFERPITCH", "TRANSFERPOINTERS", "USEBLOODCOLOR",
                             "CLEARCALLERTID", "MULTIPLYSPEED", "TRANSFERSCALE", "TRANSFERSPECIAL", "CLEARCALLERSPECIAL", "TRANSFERSTENCILCOL",
                             "TRANSFERALPHA", "TRANSFERRENDERSTYLE", "SETTARGET", "SETTRACER", "NOPOINTERS", "ORIGINATOR", "TRANSFERSPRITEFRAME",
                             "TRANSFERROLL", "ISTARGET", "ISMASTER", "ISTRACER" };
            for (int i = 0; i < sxf.Length; i++) Add("SXF_" + sxf[i], 1L << i);
            Add("SXF_ABSOLUTEMOMENTUM", 8);
            Add("SXF_TRANSFERPOINTERS", 1 << 10);
            string[] cmf = { "AIMOFFSET", "AIMDIRECTION", "TRACKOWNER", "CHECKTARGETDEAD", "ABSOLUTEPITCH", "OFFSETPITCH", "SAVEPITCH", "ABSOLUTEANGLE", "BADPITCH" };
            for (int i = 0; i < cmf.Length; i++) Add("CMF_" + cmf[i], 1L << i);
            string[] chf = { "FASTCHASE", "NOPLAYACTIVE", "NIGHTMAREFAST", "RESURRECT", "DONTMOVE", "NORANDOMTURN", "NODIRECTIONTURN", "NOPOSTATTACKTURN", "STOPIFBLOCKED", "DONTIDLE", "DONTLOOKALLAROUND" };
            for (int i = 0; i < chf.Length; i++) Add("CHF_" + chf[i], 1L << i);
            string[] cbaf = { "AIMFACING", "NORANDOM", "EXPLICITANGLE", "NOPITCH", "NORANDOMPUFFZ", "PUFFTARGET", "PUFFMASTER", "PUFFTRACER" };
            for (int i = 0; i < cbaf.Length; i++) Add("CBAF_" + cbaf[i], 1L << i);
            string[] rgf = { "GIVESELF", "PLAYERS", "MONSTERS", "OBJECTS", "VOODOO", "CORPSES", "NOTARGET", "NOTRACER", "NOMASTER", "CUBE", "NOSIGHT", "MISSILES", "INCLUSIVE", "ITEMS", "KILLED", "EXFILTER", "EXSPECIES", "EITHER" };
            for (int i = 0; i < rgf.Length; i++) Add("RGF_" + rgf[i], 1L << i);
            Add("XF_HURTSOURCE", 1); Add("XF_NOTMISSILE", 4); Add("XF_EXPLICITDAMAGETYPE", 8); Add("XF_NOSPLASH", 16); Add("XF_THRUSTZ", 32);
            string[] warpf = { "ABSOLUTEOFFSET", "ABSOLUTEANGLE", "USECALLERANGLE", "NOCHECKPOSITION", "INTERPOLATE", "WARPINTERPOLATION", "COPYINTERPOLATION",
                               "STOP", "TOFLOOR", "TESTONLY", "ABSOLUTEPOSITION", "BOB", "MOVEPTR", "USETID", "COPYVELOCITY", "COPYPITCH" };
            for (int i = 0; i < warpf.Length; i++) Add("WARPF_" + warpf[i], 1L << i);
            Add("CVF_RELATIVE", 1); Add("CVF_REPLACE", 2);
            Add("TIF_NOTAKEINFINITE", 1);
            string[] aaptr = { "DEFAULT", "NULL", "TARGET", "MASTER", "TRACER", "PLAYER_GETTARGET", "PLAYER_GETCONVERSATION" };
            Add("AAPTR_DEFAULT", 0); Add("AAPTR_NULL", 1); Add("AAPTR_TARGET", 2); Add("AAPTR_MASTER", 4); Add("AAPTR_TRACER", 8);
            Add("AAPTR_PLAYER_GETTARGET", 16); Add("AAPTR_PLAYER_GETCONVERSATION", 32);
            for (int i = 1; i <= 8; i++) Add("AAPTR_PLAYER" + i, 64 << (i - 1));
            Add("AAPTR_FRIENDPLAYER", 1 << 14); Add("AAPTR_GET_LINETARGET", 1 << 15);
            Add("CHAN_AUTO", 0); Add("CHAN_WEAPON", 1); Add("CHAN_VOICE", 2); Add("CHAN_ITEM", 3); Add("CHAN_BODY", 4);
            Add("CHAN_5", 5); Add("CHAN_6", 6); Add("CHAN_7", 7);
            Add("CHAN_LISTENERZ", 8); Add("CHAN_MAYBE_LOCAL", 16); Add("CHAN_UI", 32); Add("CHAN_NOPAUSE", 64);
            Add("ATTN_NONE", 0); Add("ATTN_NORM", 1); Add("ATTN_IDLE", 1.001); Add("ATTN_STATIC", 3);
            Add("PTROP_UNSAFETARGET", 1); Add("PTROP_UNSAFEMASTER", 2); Add("PTROP_NOSAFEGUARDS", 3);
            Add("FBF_USEAMMO", 1); Add("FBF_NORANDOM", 2); Add("FBF_EXPLICITANGLE", 4); Add("FBF_NOPITCH", 8); Add("FBF_NOFLASH", 16); Add("FBF_NORANDOMPUFFZ", 32);
            Add("LOF_NOSIGHTCHECK", 1); Add("LOF_NOSOUNDCHECK", 2); Add("LOF_DONTCHASEGOAL", 4); Add("LOF_NOSEESOUND", 8); Add("LOF_FULLVOLSEESOUND", 16); Add("LOF_NOJUMP", 32);
            Add("JLOSF_PROJECTILE", 1); Add("JLOSF_NOSIGHT", 2); Add("JLOSF_CLOSENOFOV", 4); Add("JLOSF_CLOSENOSIGHT", 8); Add("JLOSF_CLOSENOJUMP", 16);
            Add("JLOSF_DEADNOJUMP", 32); Add("JLOSF_CHECKMASTER", 64); Add("JLOSF_TARGETLOS", 128); Add("JLOSF_FLIPFOV", 256); Add("JLOSF_ALLYNOJUMP", 512);
            Add("JLOSF_COMBATANTONLY", 1024); Add("JLOSF_NOAUTOAIM", 2048); Add("JLOSF_CHECKTRACER", 4096);
            Add("STYLE_None", 0); Add("STYLE_Normal", 1); Add("STYLE_Fuzzy", 2); Add("STYLE_SoulTrans", 3); Add("STYLE_OptFuzzy", 4);
            Add("STYLE_Stencil", 5); Add("STYLE_Translucent", 64); Add("STYLE_Add", 65); Add("STYLE_Shaded", 66); Add("STYLE_TranslucentStencil", 67);
            Add("STYLE_Shadow", 68); Add("STYLE_Subtract", 69); Add("STYLE_AddStencil", 70); Add("STYLE_AddShaded", 71);
            Add("DMSS_FOILINVUL", 1); Add("DMSS_AFFECTARMOR", 2); Add("DMSS_KILL", 4); Add("DMSS_NOFACTOR", 8);
            Add("KILS_FOILINVUL", 1); Add("KILS_KILLMISSILES", 2); Add("KILS_NOMONSTERS", 4);
            Add("SPF_FORCECLAMP", 1); Add("SPF_INTERPOLATE", 2);
            Add("GAMESTATE_LEVEL", 1);
            Add("BLOCK_NONE", 0); Add("BLOCK_CREATURES", 1); Add("BLOCK_MONSTERS", 2); Add("BLOCK_PLAYERS", 4);
            Add("SMF_LOOK", 1); Add("SMF_PRECISE", 2); Add("SMF_CURSPEED", 4);
            Add("PICKAF_NOSIGHT", 1); Add("PICKAF_RETURNTID", 2);
            Add("QF_RELATIVE", 1); Add("QF_SCALEDOWN", 2); Add("QF_SCALEUP", 4);
            Add("FTF_REMOVE", 1); Add("FTF_CLAMP", 2);
        }
    }
}
