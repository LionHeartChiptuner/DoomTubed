using System;
using System.Collections.Generic;
using System.Text;

namespace DoomLoader.Doom.Decorate
{
    /// <summary>
    /// SNDINFO: logical sound names ("imp/sight") to sound lumps, $random groups, and Doom's own names. A name that
    /// isn't defined anywhere is tried as a lump name, as GZDoom does.
    /// </summary>
    public sealed class SndInfo
    {
        private readonly Dictionary<string, string> _lumps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string[]> _random = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _alias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<string, bool> _lumpExists;
        private readonly Random _rng = new Random();

        public int Count { get { return _lumps.Count + _random.Count; } }

        public SndInfo(WadFile wad)
        {
            _lumpExists = n => n.Length <= 8 && wad.Find(n) != null;
            Parse(DoomDefaults);
            foreach (var l in wad.Lumps)
                if (l.Name == "SNDINFO" && l.Size > 0) Parse(Encoding.GetEncoding(28591).GetString(wad.Read(l)));
        }

        private void Parse(string text)
        {
            var ts = new TokenStream(Lexer.Lex(text, "SNDINFO"));
            while (!ts.AtEnd)
            {
                var t = ts.Next();
                if (t.Is("$"))
                {
                    var cmd = ts.Next().Text.ToLowerInvariant();
                    switch (cmd)
                    {
                        case "random":
                            {
                                var name = Name(ts);
                                ts.Expect("{");
                                var list = new List<string>();
                                while (!ts.AtEnd && !ts.Accept("}")) list.Add(Name(ts));
                                _random[name] = list.ToArray();
                                break;
                            }
                        case "alias": { var a = Name(ts); _alias[a] = Name(ts); break; }
                        case "limit": case "pitchshift": case "volume": case "attenuation": case "rolloff":
                        case "singular": case "pitchshiftrange": case "playersound": case "playersounddup": case "playeralias":
                        case "playercompat": case "ambient": case "map": case "registered": case "archivepath": case "musicvolume":
                        case "midideviceswitch": case "edfoverride": case "mididevice": case "musicalias": case "ifdoom":
                        case "ifheretic": case "ifhexen": case "ifstrife": case "endif":
                            SkipLine(ts, t.Line);
                            break;
                        default: SkipLine(ts, t.Line); break;
                    }
                    continue;
                }
                if (t.Kind == Tok.Ident || t.Kind == Tok.String)
                {
                    string logical = NameFrom(t, ts);
                    var l = ts.Peek;
                    if (l.Line != t.Line && l.Kind != Tok.String) continue;
                    _lumps[logical] = Name(ts);
                }
            }
        }

        private static void SkipLine(TokenStream ts, int line) { while (!ts.AtEnd && ts.Peek.Line == line) ts.Next(); }

        /// <summary>Sound names contain '/', '-' and so on: glue tokens that touch on one line.</summary>
        private static string Name(TokenStream ts) { return NameFrom(ts.Next(), ts); }

        private static string NameFrom(Token first, TokenStream ts)
        {
            if (first.Kind == Tok.String) return first.Text;
            var sb = new StringBuilder(first.Text);
            while (!ts.AtEnd && ts.Peek.Line == first.Line && ts.Peek.Kind == Tok.Punct && (ts.Peek.Text == "/" || ts.Peek.Text == "-" || ts.Peek.Text == "." || ts.Peek.Text == "--"))
            {
                sb.Append(ts.Next().Text);
                if (ts.Peek.Line == first.Line && (ts.Peek.Kind == Tok.Ident || ts.Peek.Kind == Tok.Number)) sb.Append(ts.Next().Text);
            }
            return sb.ToString();
        }

        /// <summary>The lump to play for a sound name (a random pick for $random sounds), or null.</summary>
        public string Resolve(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            for (int guard = 0; guard < 8; guard++)
            {
                string[] r;
                if (_random.TryGetValue(name, out r) && r.Length > 0) { name = r[_rng.Next(r.Length)]; continue; }
                string a;
                if (_alias.TryGetValue(name, out a)) { name = a; continue; }
                string lump;
                if (_lumps.TryGetValue(name, out lump)) return lump.ToUpperInvariant();
                break;
            }
            return _lumpExists(name) ? name.ToUpperInvariant() : null;
        }

        /// <summary>Every lump a name can play (all members of a $random group).</summary>
        public IEnumerable<string> AllLumps(string name)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>();
            stack.Push(name);
            while (stack.Count > 0 && seen.Count < 64)
            {
                var n = stack.Pop();
                if (n == null || !seen.Add(n)) continue;
                string[] r; string a, lump;
                if (_random.TryGetValue(n, out r)) { foreach (var x in r) stack.Push(x); continue; }
                if (_alias.TryGetValue(n, out a)) { stack.Push(a); continue; }
                if (_lumps.TryGetValue(n, out lump)) { yield return lump.ToUpperInvariant(); continue; }
                if (_lumpExists(n)) yield return n.ToUpperInvariant();
            }
        }

        /// <summary>Doom's sounds by their GZDoom names.</summary>
        private const string DoomDefaults = @"
grunt/sight1 dsposit1
grunt/sight2 dsposit2
grunt/sight3 dsposit3
$random grunt/sight { grunt/sight1 grunt/sight2 grunt/sight3 }
grunt/active dsposact
grunt/pain dspopain
grunt/death1 dspodth1
grunt/death2 dspodth2
grunt/death3 dspodth3
$random grunt/death { grunt/death1 grunt/death2 grunt/death3 }
grunt/attack dspistol
shotguy/sight1 dsposit1
shotguy/sight2 dsposit2
shotguy/sight3 dsposit3
$random shotguy/sight { shotguy/sight1 shotguy/sight2 shotguy/sight3 }
shotguy/active dsposact
shotguy/pain dspopain
shotguy/death1 dspodth1
shotguy/death2 dspodth2
shotguy/death3 dspodth3
$random shotguy/death { shotguy/death1 shotguy/death2 shotguy/death3 }
shotguy/attack dsshotgn
chainguy/sight1 dsposit1
chainguy/sight2 dsposit2
chainguy/sight3 dsposit3
$random chainguy/sight { chainguy/sight1 chainguy/sight2 chainguy/sight3 }
chainguy/active dsposact
chainguy/pain dspopain
chainguy/death1 dspodth1
chainguy/death2 dspodth2
chainguy/death3 dspodth3
$random chainguy/death { chainguy/death1 chainguy/death2 chainguy/death3 }
chainguy/attack dsshotgn
imp/sight1 dsbgsit1
imp/sight2 dsbgsit2
$random imp/sight { imp/sight1 imp/sight2 }
imp/active dsbgact
imp/pain dspopain
imp/melee dsclaw
imp/death1 dsbgdth1
imp/death2 dsbgdth2
$random imp/death { imp/death1 imp/death2 }
imp/attack dsfirsht
imp/shotx dsfirxpl
demon/sight dssgtsit
demon/active dsdmact
demon/pain dsdmpain
demon/melee dssgtatk
demon/death dssgtdth
spectre/sight dssgtsit
spectre/active dsdmact
spectre/pain dsdmpain
spectre/melee dssgtatk
spectre/death dssgtdth
caco/sight dscacsit
caco/active dsdmact
caco/pain dsdmpain
caco/death dscacdth
caco/attack dsfirsht
caco/shotx dsfirxpl
baron/sight dsbrssit
baron/active dsdmact
baron/pain dsdmpain
baron/melee dsclaw
baron/death dsbrsdth
baron/attack dsfirsht
baron/shotx dsfirxpl
knight/sight dskntsit
knight/active dsdmact
knight/pain dsdmpain
knight/death dskntdth
skull/active dsdmact
skull/pain dsdmpain
skull/melee dssklatk
skull/death dsfirxpl
skeleton/sight dsskesit
skeleton/active dsskeact
skeleton/pain dspopain
skeleton/melee dsskepch
skeleton/swing dsskeswg
skeleton/death dsskedth
skeleton/attack dsskeatk
skeleton/tracex dsbarexp
fatso/sight dsmansit
fatso/active dsposact
fatso/pain dsmnpain
fatso/raiseguns dsmanatk
fatso/death dsmandth
fatso/attack dsfirsht
fatso/shotx dsfirxpl
baby/sight dsbspsit
baby/active dsbspact
baby/pain dsdmpain
baby/death dsbspdth
baby/walk dsbspwlk
baby/attack dsplasma
baby/shotx dsfirxpl
pain/sight dspesit
pain/active dsdmact
pain/pain dspepain
pain/death dspedth
vile/sight dsvilsit
vile/active dsvilact
vile/pain dsvipain
vile/death dsvildth
vile/raise dsslop
vile/start dsvilatk
vile/stop dsbarexp
vile/firestrt dsflamst
vile/firecrkl dsflame
spider/sight dsspisit
spider/active dsdmact
spider/pain dsdmpain
spider/attack dsshotgn
spider/death dsspidth
spider/walk dsmetal
cyber/sight dscybsit
cyber/active dsdmact
cyber/pain dsdmpain
cyber/death dscybdth
cyber/hoof dshoof
wolfss/sight dssssit
wolfss/active dsposact
wolfss/pain dspopain
wolfss/death dsssdth
wolfss/attack dsshotgn
keen/pain dskeenpn
keen/death dskeendt
brain/spit dsbospit
brain/cube dsboscub
brain/sight dsbossit
brain/pain dsbospn
brain/death dsbosdth
misc/gibbed dsslop
misc/i_pkup dsitemup
misc/k_pkup dsitemup
misc/w_pkup dswpnup
misc/p_pkup dsgetpow
misc/spawn dsitmbk
misc/teleport dstelept
world/barrelx dsbarexp
world/drip dsempty
weapons/pistol dspistol
weapons/shotgf dsshotgn
weapons/sshotf dsdshtgn
weapons/chngun dspistol
weapons/rocklf dsrlaunc
weapons/rocklx dsbarexp
weapons/plasmaf dsplasma
weapons/plasmax dsfirxpl
weapons/bfgf dsbfg
weapons/bfgx dsrxplod
weapons/sawup dssawup
weapons/sawidle dssawidl
weapons/sawfull dssawful
weapons/sawhit dssawhit
*pain100 dsplpain
*death dspldeth
*xdeath dspdiehi
*gibbed dsslop
";
    }
}
