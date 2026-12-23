using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DoomLoader.Doom.Decorate
{
    /// <summary>One frame of an actor's state list.</summary>
    public sealed class DState
    {
        public string Sprite;          // "TNT1" = invisible; "####" = keep the current one
        public char Frame;             // '#' = keep the current one
        public int Tics, TicsMax;      // TicsMax > Tics: random(Tics, TicsMax)
        public bool Bright, Fast, NoDelay, CanRaise;
        public string Action;          // lower-case function name, or null
        public Expr[] Args;
        public int Next = -2;          // index of the next state; -1 = stop (remove the actor)
        public DClass Owner;           // where it was written (gotos resolve there)
        // Unresolved flow, filled in by the parser:
        internal string GotoLabel; internal int GotoOffset; internal bool IsGotoSuper; internal bool LoopFlag, StopFlag, WaitFlag;
        internal int LoopStart = -1;
        public override string ToString() { return Sprite + " " + Frame + " " + Tics + (Action != null ? " " + Action : ""); }
    }

    /// <summary>A DECORATE actor class after inheritance: its flags, properties and the whole state table.</summary>
    public sealed class DClass
    {
        public string Name, ParentName, ReplacesName;
        public DClass Parent, ReplacedBy;
        public int DoomEdNum = -1;
        public readonly Dictionary<string, Expr[]> Props = new Dictionary<string, Expr[]>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, bool> FlagChanges = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, double> DamageFactors = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, int> PainChances = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public readonly List<KeyValuePair<string, int>> UserVars = new List<KeyValuePair<string, int>>(); // name, array size (0 = scalar)
        public readonly List<DState> OwnStates = new List<DState>();
        public readonly Dictionary<string, int> OwnLabels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // into OwnStates
        public bool IsNative;

        // Resolved (Finish()):
        public DState[] States = new DState[0];
        public Dictionary<string, int> Labels = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int OwnBase; // index of OwnStates[0] in States
        internal bool Finished, Finishing;

        // Commonly read properties (with inheritance), filled by Finish().
        public int Health = 1000, Mass = 100, PainChance, GibHealth = int.MinValue, ReactionTime = 8, MinMissileChance = 200, MaxAmount = 1;
        public double Radius = 20, Height = 16, Speed, FastSpeed = -1, Gravity = 1, ScaleX = 1, ScaleY = 1, Alpha = 1, MeleeRange = 64, BounceFactor = 0.7, WallBounceFactor = 0.75;
        public int BounceCount = -1;
        public string BounceType;
        /// <summary>The palette remap from Translation (built on first use; null = none).</summary>
        public byte[] TranslationMap;
        public bool TranslationBuilt;
        public byte[] Stencil;
        public Expr Damage; public bool DamageIsExact;
        public string SeeSound, AttackSound, PainSound, DeathSound, ActiveSound, BounceSound, MeleeSound;
        public string RenderStyle = "Normal";
        public string Species;
        public string[] BloodTypes;
        public int ExplosionDamage = 128, ExplosionRadius = -1;
        public List<string> DropItems = new List<string>();

        public bool Is(string ancestor)
        {
            for (var c = this; c != null; c = c.Parent) if (string.Equals(c.Name, ancestor, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public bool Has(string flag) { return Flags.Contains(flag); }

        /// <summary>A label like "Death.Shotgun" (exact), or -1.</summary>
        /// <summary>The label a state index falls under (for diagnostics).</summary>
        public string LabelOf(int idx)
        {
            string best = "?"; int bi = -1;
            foreach (var kv in Labels) if (kv.Value <= idx && kv.Value > bi) { bi = kv.Value; best = kv.Key; }
            return bi < 0 ? "?" : best + (idx > bi ? "+" + (idx - bi) : "");
        }

        public int Label(string name)
        {
            int i;
            return name != null && Labels.TryGetValue(name, out i) ? i : -1;
        }

        /// <summary>GZDoom's FindState(Death, type): "Death.Type", else plain "Death" (unless exact).</summary>
        public int Label(string main, string sub, bool exact)
        {
            if (!string.IsNullOrEmpty(sub))
            {
                int i = Label(main + "." + sub);
                if (i >= 0 || exact) return i;
            }
            return Label(main);
        }

        public override string ToString() { return Name; }
    }

    /// <summary>
    /// The DECORATE classes of a mod (plus the stock Doom actors they inherit from and replace). Covers the language
    /// as gameplay mods like Brutal Doom write it: #include, actor headers, properties, flags, user variables, consts,
    /// and state lists with labels, goto / loop / wait / stop and action calls. ZScript isn't read.
    /// </summary>
    public sealed class DecorateDb
    {
        public readonly Dictionary<string, DClass> Classes = new Dictionary<string, DClass>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Errors = new List<string>();
        public readonly Dictionary<string, double> CVars = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        public int Files;
        private Func<string, string> _readFile;

        /// <summary>Vanilla Doom monsters by editor number (the classes a mod's actors replace).</summary>
        public static readonly Dictionary<int, string> DoomEdNums = new Dictionary<int, string>
        {
            { 3004, "ZombieMan" }, { 9, "ShotgunGuy" }, { 65, "ChaingunGuy" }, { 3001, "DoomImp" }, { 3002, "Demon" }, { 58, "Spectre" },
            { 3005, "Cacodemon" }, { 3003, "BaronOfHell" }, { 69, "HellKnight" }, { 3006, "LostSoul" }, { 68, "Arachnotron" },
            { 71, "PainElemental" }, { 66, "Revenant" }, { 67, "Fatso" }, { 64, "Archvile" }, { 16, "Cyberdemon" }, { 7, "SpiderMastermind" },
            { 84, "WolfensteinSS" }, { 72, "CommanderKeen" },
        };

        /// <summary>Loads every DECORATE lump of the WAD stack (and what they #include). Null if there is none.</summary>
        public static DecorateDb Load(WadFile wad)
        {
            var roots = new List<Lump>();
            foreach (var l in wad.Lumps) if (l.Name == "DECORATE" && l.Size > 0) roots.Add(l);
            if (roots.Count == 0) return null;
            var db = new DecorateDb();
            db._readFile = p => { var b = wad.ReadPath(p); return b == null ? null : Encoding.UTF8.GetString(b); };
            foreach (var l in wad.Lumps)
                if (l.Name == "CVARINFO" && l.Size > 0) db.ParseCVarInfo(Encoding.GetEncoding(28591).GetString(wad.Read(l)));
            db.ParseText(Builtins.Source, "(builtin)");
            foreach (var l in roots)
                db.ParseText(Encoding.UTF8.GetString(wad.Read(l)), l.FullPath != "" ? l.FullPath : "DECORATE");
            db.FinishAll();
            return db;
        }

        /// <summary>For tests: parse text directly (includes resolved through <paramref name="read"/>).</summary>
        public static DecorateDb FromText(string text, Func<string, string> read)
        {
            var db = new DecorateDb { _readFile = read };
            db.ParseText(Builtins.Source, "(builtin)");
            db.ParseText(text, "DECORATE");
            db.FinishAll();
            return db;
        }

        public DClass Get(string name)
        {
            DClass c;
            return name != null && Classes.TryGetValue(name, out c) ? c : null;
        }

        /// <summary>The class that actually spawns for <paramref name="name"/> (following "replaces").</summary>
        public DClass Spawnable(string name)
        {
            var c = Get(name);
            int guard = 0;
            while (c != null && c.ReplacedBy != null && guard++ < 16) c = c.ReplacedBy;
            return c;
        }

        // ------------------------------------------------------------------ CVARINFO (defaults for GetCVar)

        private void ParseCVarInfo(string text)
        {
            var ts = new TokenStream(Lexer.Lex(text, "CVARINFO"));
            while (!ts.AtEnd)
            {
                // [server|user] [noarchive|cheat|...] type name [= value];
                var t = ts.Next();
                if (t.Kind != Tok.Ident) continue;
                string ty = t.Text.ToLowerInvariant();
                if (ty != "int" && ty != "float" && ty != "bool" && ty != "string" && ty != "color") continue;
                var name = ts.Next();
                if (name.Kind != Tok.Ident) continue;
                double v = 0;
                if (ts.Accept("="))
                {
                    var val = ts.Next();
                    bool neg = false;
                    if (val.Is("-")) { neg = true; val = ts.Next(); }
                    if (val.Kind == Tok.Number) v = neg ? -val.Value : val.Value;
                    else if (val.Is("true")) v = 1;
                }
                CVars[name.Text] = v;
            }
        }

        // ------------------------------------------------------------------ parsing

        private readonly HashSet<string> _included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private void ParseText(string text, string file)
        {
            Files++;
            TokenStream ts;
            try { ts = new TokenStream(Lexer.Lex(text, file)); }
            catch (Exception ex) { Errors.Add(file + ": " + ex.Message); return; }
            while (!ts.AtEnd)
            {
                int start = ts.P;
                try { TopLevel(ts); }
                catch (Exception ex)
                {
                    Errors.Add(ex.Message);
                    // Skip to the next top-level actor.
                    if (ts.P == start) ts.Next();
                    while (!ts.AtEnd && !(ts.Peek.Is("actor") && ts.Peek.Kind == Tok.Ident) && !ts.Peek.Is("#include")) ts.Next();
                }
            }
        }

        private void TopLevel(TokenStream ts)
        {
            var t = ts.Peek;
            if (t.Is("#include") || t.Is("#"))
            {
                ts.Next();
                var dir = t.Is("#") ? ts.Next() : t;
                if (dir.Is("include") || dir.Is("#include"))
                {
                    var path = ts.Next().Text;
                    if (_included.Add(path))
                    {
                        string body = _readFile != null ? _readFile(path) : null;
                        if (body == null) Errors.Add("#include not found: " + path);
                        else ParseText(body, path);
                    }
                }
                return;
            }
            if (t.Kind == Tok.Ident)
            {
                string w = t.Text.ToLowerInvariant();
                if (w == "actor") { ParseActor(ts); return; }
                if (w == "const") { ParseConst(ts); return; }
                if (w == "enum") { ParseEnum(ts); return; }
                if (w == "damagetype" && ts.PeekAt(2).Is("{")) { ts.Next(); ts.Next(); SkipBlock(ts); return; }
            }
            ts.Next(); // anything else at top level is ignored
        }

        private static void SkipBlock(TokenStream ts)
        {
            ts.Expect("{");
            int depth = 1;
            while (!ts.AtEnd && depth > 0)
            {
                var t = ts.Next();
                if (t.Kind == Tok.Punct && t.Text == "{") depth++;
                else if (t.Kind == Tok.Punct && t.Text == "}") depth--;
            }
        }

        private void ParseConst(TokenStream ts)
        {
            ts.Next(); // const
            if (ts.Peek.Is("int") || ts.Peek.Is("float") || ts.Peek.Is("fixed")) ts.Next();
            var name = ts.Next().Text;
            ts.Expect("=");
            var e = Expr.ParseNested(ts);
            ts.Accept(";");
            Constants.User[name.ToLowerInvariant()] = e.Eval(null);
        }

        private void ParseEnum(TokenStream ts)
        {
            ts.Next();
            ts.Expect("{");
            double v = 0;
            while (!ts.AtEnd && !ts.Accept("}"))
            {
                var name = ts.Next().Text;
                if (ts.Accept("=")) v = Expr.ParseNested(ts).Eval(null);
                Constants.User[name.ToLowerInvariant()] = v++;
                ts.Accept(",");
            }
            ts.Accept(";");
        }

        private void ParseActor(TokenStream ts)
        {
            ts.Next(); // actor
            var c = new DClass { Name = ts.Next().Text };
            if (ts.Accept(":")) c.ParentName = ts.Next().Text;
            while (!ts.AtEnd && !ts.Peek.Is("{"))
            {
                var t = ts.Next();
                if (t.Is("replaces")) c.ReplacesName = ts.Next().Text;
                else if (t.Kind == Tok.Number) c.DoomEdNum = (int)t.Value;
                else if (t.Is("native")) c.IsNative = true;
            }
            ts.Expect("{");
            while (!ts.AtEnd && !ts.Accept("}"))
            {
                var t = ts.Peek;
                if (t.Is("states") && t.Kind == Tok.Ident) { ts.Next(); ParseStates(ts, c); continue; }
                if (t.Is("+") || t.Is("-"))
                {
                    ts.Next();
                    var f = ts.Next();
                    c.FlagChanges[StripFlagPrefix(f.Text)] = t.Text == "+";
                    continue;
                }
                if (t.Is("var") && t.Kind == Tok.Ident)
                {
                    ts.Next(); ts.Next(); // var int
                    var vn = ts.Next().Text;
                    int size = 0;
                    if (ts.Accept("[")) { size = (int)ts.Next().Value; ts.Expect("]"); }
                    ts.Accept(";");
                    c.UserVars.Add(new KeyValuePair<string, int>(vn.ToLowerInvariant(), size));
                    continue;
                }
                if (t.Is("const") && t.Kind == Tok.Ident) { ParseConst(ts); continue; }
                if (t.Is("action") && t.Kind == Tok.Ident) { while (!ts.AtEnd && !ts.Accept(";")) ts.Next(); continue; } // native action declarations
                if (t.Kind == Tok.Ident) { ParseProperty(ts, c); continue; }
                ts.Next();
            }
            if (Classes.ContainsKey(c.Name) && !Classes[c.Name].IsNative && c.Name != null)
                Errors.Add("duplicate actor " + c.Name + " (" + t0(ts) + "); the later one wins");
            Classes[c.Name] = c;
        }

        private static string t0(TokenStream ts) { return ts.Peek.File + ":" + ts.Peek.Line; }

        private static string StripFlagPrefix(string f)
        {
            // +INVENTORY.AUTOACTIVATE -> AUTOACTIVATE
            int dot = f.LastIndexOf('.');
            return dot >= 0 ? f.Substring(dot + 1) : f;
        }

        // Properties whose values can be bare words.
        private static readonly HashSet<string> WordProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "renderstyle", "bouncetype", "species", "game", "damagetype", "translation", "bloodcolor", "decal", "poisondamagetype", "defthreshold", "activation", "monster", "projectile" };
        private static readonly HashSet<string> NoValueProps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "monster", "projectile", "clearflags", "skip_super", "nodelay" };

        private void ParseProperty(TokenStream ts, DClass c)
        {
            var nameTok = ts.Next();
            string name = nameTok.Text;
            if (NoValueProps.Contains(name)) { c.Props[name] = new Expr[0]; return; }
            var vals = new List<Expr>();
            int line = nameTok.Line;
            Func<bool> valueAhead = () =>
            {
                var p = ts.Peek;
                if (p.Line != line && !(vals.Count > 0)) { /* value on the next line is still a value */ }
                if (p.Kind == Tok.Number || p.Kind == Tok.String) return true;
                if (p.Is("-") || p.Is("(")) return true;
                if (p.Kind == Tok.Ident && p.Line == line && (WordProps.Contains(name) || name.IndexOf('.') > 0) && !ts.PeekAt(1).Is("(")) return true;
                return false;
            };
            bool paren = ts.Peek.Is("(");
            if (valueAhead())
            {
                vals.Add(Value(ts));
                while (true)
                {
                    if (ts.Accept(",")) { vals.Add(Value(ts)); continue; }
                    // DropItem "class" probability amount: no commas.
                    if (name.Equals("dropitem", StringComparison.OrdinalIgnoreCase) && ts.Peek.Line == line && (ts.Peek.Kind == Tok.Number || ts.Peek.Is("-"))) { vals.Add(Value(ts)); continue; }
                    break;
                }
            }
            string key = name.ToLowerInvariant();
            if (key == "damagefactor" && vals.Count >= 1)
            {
                if (vals.Count >= 2) c.DamageFactors[vals[0].Str(null)] = vals[1].Eval(null);
                else c.DamageFactors["Normal"] = vals[0].Eval(null);
                return;
            }
            if (key == "painchance" && vals.Count >= 2) { c.PainChances[vals[0].Str(null)] = vals[1].Int(null); return; }
            if (key == "dropitem" && vals.Count >= 1) { c.DropItems.Add(vals[0].Str(null)); return; }
            c.Props[key] = vals.ToArray();
            if (key == "damage") { if (paren) c.Props["damage.exact"] = new Expr[0]; else c.Props.Remove("damage.exact"); }
        }

        private static Expr Value(TokenStream ts)
        {
            var p = ts.Peek;
            if (p.Kind == Tok.Ident && !ts.PeekAt(1).Is("(")) { ts.Next(); return new Expr.Str_(p.Text); }
            return Expr.Parse(ts);
        }

        private static readonly HashSet<string> StateKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "bright", "fast", "slow", "nodelay", "canraise", "light", "offset" };

        private void ParseStates(TokenStream ts, DClass c)
        {
            ts.Expect("{");
            int loopStart = c.OwnStates.Count;
            var pending = new List<string>();
            while (!ts.AtEnd && !ts.Accept("}"))
            {
                var t = ts.Peek;
                // Label:
                if ((t.Kind == Tok.Ident || t.Kind == Tok.String) && ts.PeekAt(1).Kind == Tok.Punct && ts.PeekAt(1).Text == ":")
                {
                    ts.Next(); ts.Next();
                    c.OwnLabels[t.Text] = c.OwnStates.Count;
                    loopStart = c.OwnStates.Count;
                    continue;
                }
                if (t.Kind == Tok.Ident)
                {
                    string w = t.Text.ToLowerInvariant();
                    if (w == "goto")
                    {
                        ts.Next();
                        var last = LastOwn(c);
                        string label = ts.Next().Text;
                        bool super = false;
                        if (label.Equals("super", StringComparison.OrdinalIgnoreCase) && ts.Accept("::")) { super = true; label = ts.Next().Text; }
                        else if (ts.Accept("::")) { label = ts.Next().Text; super = true; } // Class::Label: treat like Super
                        int off = 0;
                        if (ts.Accept("+")) off = (int)ts.Next().Value;
                        if (last != null && last.Next == -2 && !last.LoopFlag && !last.StopFlag && !last.WaitFlag && last.GotoLabel == null)
                        { last.GotoLabel = label; last.GotoOffset = off; last.IsGotoSuper = super; }
                        continue;
                    }
                    if (w == "loop") { ts.Next(); var last = LastOwn(c); if (last != null && last.GotoLabel == null && !last.StopFlag) { last.LoopFlag = true; last.LoopStart = loopStart; } continue; }
                    if (w == "stop" || w == "fail") { ts.Next(); var last = LastOwn(c); if (last != null && last.GotoLabel == null && !last.LoopFlag) last.StopFlag = true; continue; }
                    if (w == "wait") { ts.Next(); var last = LastOwn(c); if (last != null && last.GotoLabel == null) last.WaitFlag = true; continue; }
                }
                ParseFrameLine(ts, c);
            }
        }

        private static DState LastOwn(DClass c) { return c.OwnStates.Count > 0 ? c.OwnStates[c.OwnStates.Count - 1] : null; }

        private void ParseFrameLine(TokenStream ts, DClass c)
        {
            var spr = ts.Next();
            if (spr.Kind != Tok.Ident && spr.Kind != Tok.String && spr.Kind != Tok.Number) throw ts.Error("expected a sprite name, found '" + spr + "'");
            string sprite = spr.Text.ToUpperInvariant();
            if (sprite == "\"####\"") sprite = "####";
            var fr = ts.Next();
            string frames = fr.Text;
            // Unquoted punctuation frames ([ \ ]) and frames glued from several tokens ("A[").
            while (fr.Kind != Tok.String && ts.Peek.Line == fr.Line && ts.Peek.Kind == Tok.Punct && (ts.Peek.Text == "[" || ts.Peek.Text == "]" || ts.Peek.Text == "\\"))
                frames += ts.Next().Text;
            frames = frames.ToUpperInvariant();
            // Duration: a number, -1, or random(a, b).
            int tics = 0, ticsMax = 0;
            int line = ts.Peek.Line;
            if (ts.Peek.Is("-")) { ts.Next(); tics = ticsMax = -(int)ts.Next().Value; }
            else if (ts.Peek.Kind == Tok.Number) { tics = ticsMax = (int)Math.Round(ts.Next().Value); }
            else if (ts.Peek.Is("random"))
            {
                ts.Next(); ts.Expect("(");
                var a = Expr.ParseNested(ts); ts.Expect(","); var b = Expr.ParseNested(ts); ts.Expect(")");
                tics = a.Int(null); ticsMax = b.Int(null);
            }
            else if (ts.Peek.Kind == Tok.Ident) { var e = Expr.Parse(ts); tics = ticsMax = e.Int(null); }
            bool bright = false, fast = false, nodelay = false, canraise = false;
            while (ts.Peek.Kind == Tok.Ident && StateKeywords.Contains(ts.Peek.Text) && ts.Peek.Line == line)
            {
                string k = ts.Next().Text.ToLowerInvariant();
                if (k == "bright") bright = true;
                else if (k == "fast") fast = true;
                else if (k == "nodelay") nodelay = true;
                else if (k == "canraise") canraise = true;
                else if ((k == "light" || k == "offset") && ts.Peek.Is("("))
                {
                    int depth = 0;
                    do { var x = ts.Next(); if (x.Is("(")) depth++; else if (x.Is(")")) depth--; } while (!ts.AtEnd && depth > 0);
                }
            }
            string action = null; Expr[] args = null;
            if (ts.Peek.Kind == Tok.Ident && ts.Peek.Line == line && !IsFlowWord(ts.Peek.Text))
            {
                action = ts.Next().Text.ToLowerInvariant();
                var list = new List<Expr>();
                if (ts.Accept("("))
                {
                    if (!ts.Peek.Is(")"))
                        do { list.Add(ArgValue(ts)); } while (ts.Accept(","));
                    ts.Expect(")");
                }
                args = list.ToArray();
                ts.Accept(";");
            }
            if (frames.Length == 0) frames = "A";
            foreach (char f in frames)
            {
                c.OwnStates.Add(new DState
                {
                    Sprite = sprite, Frame = f, Tics = tics, TicsMax = Math.Max(tics, ticsMax), Bright = bright, Fast = fast,
                    NoDelay = nodelay, CanRaise = canraise, Action = action, Args = args, Owner = c,
                });
            }
        }

        private static bool IsFlowWord(string w)
        {
            w = w.ToLowerInvariant();
            return w == "goto" || w == "loop" || w == "stop" || w == "wait" || w == "fail";
        }

        private static Expr ArgValue(TokenStream ts)
        {
            // Bare words are class / state names (or constants, resolved when evaluated).
            return Expr.ParseNested(ts);
        }

        // ------------------------------------------------------------------ inheritance

        private void FinishAll()
        {
            foreach (var c in Classes.Values)
            {
                if (c.ParentName != null) c.Parent = Get(c.ParentName);
                if (c.Parent == null && !c.Name.Equals("Actor", StringComparison.OrdinalIgnoreCase)) c.Parent = Get("Actor");
            }
            foreach (var c in Classes.Values)
                if (c.ReplacesName != null)
                {
                    var r = Get(c.ReplacesName);
                    if (r != null && r != c) r.ReplacedBy = c;
                }
            foreach (var c in new List<DClass>(Classes.Values)) Finish(c);
        }

        private void Finish(DClass c)
        {
            if (c.Finished) return;
            if (c.Finishing) { Errors.Add("inheritance loop at " + c.Name); c.Parent = null; }
            c.Finishing = true;
            var p = c.Parent;
            if (p != null) Finish(p);

            // States: the parent's, then our own.
            var states = new List<DState>();
            if (p != null) states.AddRange(p.States);
            c.OwnBase = states.Count;
            states.AddRange(c.OwnStates);
            c.States = states.ToArray();
            c.Labels = p != null ? new Dictionary<string, int>(p.Labels, StringComparer.OrdinalIgnoreCase) : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in c.OwnLabels) c.Labels[kv.Key] = c.OwnBase + kv.Value;
            // Doom's synonyms.
            if (c.OwnLabels.ContainsKey("XDeath")) c.Labels["Death.Extreme"] = c.OwnBase + c.OwnLabels["XDeath"];
            if (c.OwnLabels.ContainsKey("Death.Extreme") && !c.OwnLabels.ContainsKey("XDeath")) c.Labels["XDeath"] = c.OwnBase + c.OwnLabels["Death.Extreme"];
            for (int i = 0; i < c.OwnStates.Count; i++) ResolveFlow(c, i);

            // Flags.
            c.Flags = p != null ? new HashSet<string>(p.Flags, StringComparer.OrdinalIgnoreCase) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (c.Props.ContainsKey("clearflags")) c.Flags.Clear();
            if (c.Props.ContainsKey("monster")) foreach (var f in new[] { "SHOOTABLE", "COUNTKILL", "SOLID", "CANPUSHWALLS", "CANUSEWALLS", "ACTIVATEMCROSS", "CANPASS", "ISMONSTER" }) c.Flags.Add(f);
            if (c.Props.ContainsKey("projectile")) foreach (var f in new[] { "NOBLOCKMAP", "NOGRAVITY", "DROPOFF", "MISSILE", "ACTIVATEIMPACT", "ACTIVATEPCROSS", "NOTELEPORT" }) c.Flags.Add(f);
            foreach (var kv in c.FlagChanges)
            {
                string f = kv.Key.ToUpperInvariant();
                if (f == "DOOMBOUNCE" || f == "BOUNCEONWALLS" || f == "BOUNCEONFLOORS" || f == "BOUNCEONCEILINGS" || f == "HEXENBOUNCE" || f == "GRENADETRAIL") { }
                if (kv.Value) c.Flags.Add(f); else c.Flags.Remove(f);
            }

            // Properties (inherit, then override).
            if (p != null)
            {
                // Named properties a child doesn't set come from its parent (MissileType, Translation, StencilColor...).
                // The flag combos and damage are handled on their own.
                foreach (var kv in p.Props)
                    if (!c.Props.ContainsKey(kv.Key) && kv.Key != "monster" && kv.Key != "projectile" && kv.Key != "clearflags" && kv.Key != "damage" && kv.Key != "damage.exact")
                        c.Props[kv.Key] = kv.Value;
                c.Health = p.Health; c.Mass = p.Mass; c.PainChance = p.PainChance; c.GibHealth = p.GibHealth; c.ReactionTime = p.ReactionTime;
                c.MinMissileChance = p.MinMissileChance; c.MaxAmount = p.MaxAmount;
                c.Radius = p.Radius; c.Height = p.Height; c.Speed = p.Speed; c.FastSpeed = p.FastSpeed; c.Gravity = p.Gravity;
                c.ScaleX = p.ScaleX; c.ScaleY = p.ScaleY; c.Alpha = p.Alpha; c.MeleeRange = p.MeleeRange;
                c.BounceFactor = p.BounceFactor; c.WallBounceFactor = p.WallBounceFactor; c.BounceCount = p.BounceCount; c.BounceType = p.BounceType;
                c.Damage = p.Damage; c.DamageIsExact = p.DamageIsExact;
                c.SeeSound = p.SeeSound; c.AttackSound = p.AttackSound; c.PainSound = p.PainSound; c.DeathSound = p.DeathSound;
                c.ActiveSound = p.ActiveSound; c.BounceSound = p.BounceSound; c.MeleeSound = p.MeleeSound;
                c.RenderStyle = p.RenderStyle; c.Species = p.Species; c.BloodTypes = p.BloodTypes;
                c.ExplosionDamage = p.ExplosionDamage; c.ExplosionRadius = p.ExplosionRadius;
                foreach (var kv in p.DamageFactors) if (!c.DamageFactors.ContainsKey(kv.Key)) c.DamageFactors[kv.Key] = kv.Value;
                foreach (var kv in p.PainChances) if (!c.PainChances.ContainsKey(kv.Key)) c.PainChances[kv.Key] = kv.Value;
                if (c.DropItems.Count == 0) c.DropItems.AddRange(p.DropItems);
                var uv = new List<KeyValuePair<string, int>>(p.UserVars);
                uv.AddRange(c.UserVars);
                c.UserVars.Clear(); c.UserVars.AddRange(uv);
            }
            foreach (var kv in c.Props)
            {
                var v = kv.Value;
                Func<int, double> num = i => i < v.Length ? v[i].Eval(null) : 0;
                Func<int, string> str = i => i < v.Length ? v[i].Str(null) : null;
                switch (kv.Key)
                {
                    case "health": c.Health = (int)num(0); break;
                    case "mass": c.Mass = (int)num(0); break;
                    case "painchance": c.PainChance = (int)num(0); break;
                    case "gibhealth": c.GibHealth = -(int)Math.Abs(num(0)); break;
                    case "reactiontime": c.ReactionTime = (int)num(0); break;
                    case "minmissilechance": c.MinMissileChance = (int)num(0); break;
                    case "inventory.maxamount": c.MaxAmount = (int)num(0); break;
                    case "radius": c.Radius = num(0); break;
                    case "height": c.Height = num(0); break;
                    case "speed": c.Speed = num(0); break;
                    case "fastspeed": c.FastSpeed = num(0); break;
                    case "gravity": c.Gravity = num(0); break;
                    case "scale": c.ScaleX = c.ScaleY = num(0); break;
                    case "xscale": c.ScaleX = num(0); break;
                    case "yscale": c.ScaleY = num(0); break;
                    case "alpha": c.Alpha = num(0); break;
                    case "meleerange": c.MeleeRange = num(0); break;
                    case "bouncefactor": c.BounceFactor = num(0); break;
                    case "wallbouncefactor": c.WallBounceFactor = num(0); break;
                    case "bouncecount": c.BounceCount = (int)num(0); break;
                    case "bouncetype": c.BounceType = str(0); break;
                    case "damage":
                        if (v.Length > 0) { c.Damage = v[0]; c.DamageIsExact = c.Props.ContainsKey("damage.exact") || !(v[0] is Expr.Num); }
                        break;
                    case "seesound": c.SeeSound = str(0); break;
                    case "attacksound": c.AttackSound = str(0); break;
                    case "painsound": c.PainSound = str(0); break;
                    case "deathsound": c.DeathSound = str(0); break;
                    case "activesound": c.ActiveSound = str(0); break;
                    case "bouncesound": c.BounceSound = str(0); break;
                    case "meleesound": c.MeleeSound = str(0); break;
                    case "renderstyle": c.RenderStyle = str(0); break;
                    case "species": c.Species = str(0); break;
                    case "bloodtype":
                        c.BloodTypes = new string[v.Length];
                        for (int i = 0; i < v.Length; i++) c.BloodTypes[i] = str(i);
                        break;
                    case "explosiondamage": c.ExplosionDamage = (int)num(0); break;
                    case "explosionradius": c.ExplosionRadius = (int)num(0); break;
                }
            }
            if (c.Props.ContainsKey("monster") && c.ReactionTime == 0) c.ReactionTime = 8;
            if (c.BounceType != null)
            {
                string b = c.BounceType.ToLowerInvariant();
                if (b != "none") c.Flags.Add("BOUNCES");
                if (b == "none") c.Flags.Remove("BOUNCES");
            }
            foreach (var f in new[] { "DOOMBOUNCE", "HEXENBOUNCE", "BOUNCEONWALLS", "BOUNCEONFLOORS", "GRENADETRAIL" })
                if (c.Flags.Contains(f)) c.Flags.Add("BOUNCES");
            c.Finished = true; c.Finishing = false;
        }

        private void ResolveFlow(DClass c, int i)
        {
            var s = c.OwnStates[i];
            int self = c.OwnBase + i;
            if (s.StopFlag) { s.Next = -1; return; }
            if (s.WaitFlag) { s.Next = self; return; }
            if (s.LoopFlag) { s.Next = c.OwnBase + s.LoopStart; return; }
            if (s.GotoLabel != null)
            {
                int target = -1;
                if (s.IsGotoSuper && c.Parent != null) target = c.Parent.Label(s.GotoLabel);
                else if (!s.IsGotoSuper) target = c.Label(s.GotoLabel);
                if (target < 0 && c.Parent != null && !s.IsGotoSuper) target = c.Parent.Label(s.GotoLabel);
                if (target < 0) { Errors.Add(c.Name + ": goto " + s.GotoLabel + " not found"); s.Next = -1; return; }
                s.Next = target + s.GotoOffset;
                if (s.Next >= c.States.Length) s.Next = -1;
                return;
            }
            // Falls through to the next state, or stops at the end of the list.
            s.Next = i + 1 < c.OwnStates.Count ? self + 1 : -1;
        }
    }
}
