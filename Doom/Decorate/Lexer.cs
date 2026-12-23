using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace DoomLoader.Doom.Decorate
{
    public enum Tok { Ident, Number, String, Punct, End }

    public struct Token
    {
        public Tok Kind;
        public string Text;    // identifier / punctuation / string contents
        public double Value;   // numbers
        public int Line;
        public string File;
        public override string ToString() { return Kind == Tok.Number ? Value.ToString(CultureInfo.InvariantCulture) : Text; }
        public bool Is(string p) { return (Kind == Tok.Punct || Kind == Tok.Ident) && string.Equals(Text, p, StringComparison.OrdinalIgnoreCase); }
    }

    /// <summary>DECORATE / SNDINFO tokens. Identifiers may contain dots (Inventory.Amount, Death.Shotgun) and may start
    /// with digits (sprite names like 2SAR); '#' runs ("####") are identifiers too.</summary>
    public static class Lexer
    {
        private static readonly string[] Multi = { ">>>", "::", "==", "!=", "<=", ">=", "&&", "||", "<<", ">>", "+=", "-=", "++", "--" };

        public static List<Token> Lex(string s, string file)
        {
            var list = new List<Token>();
            int i = 0, line = 1, n = s.Length;
            while (i < n)
            {
                char c = s[i];
                if (c == '\n') { line++; i++; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (c == '/' && i + 1 < n && s[i + 1] == '/') { while (i < n && s[i] != '\n') i++; continue; }
                if (c == '/' && i + 1 < n && s[i + 1] == '*')
                {
                    i += 2;
                    while (i + 1 < n && !(s[i] == '*' && s[i + 1] == '/')) { if (s[i] == '\n') line++; i++; }
                    i += 2; continue;
                }
                if (c == '"')
                {
                    var sb = new StringBuilder();
                    i++;
                    while (i < n && s[i] != '"')
                    {
                        if (s[i] == '\\' && i + 1 < n && (s[i + 1] == '"' || s[i + 1] == '\\')) { sb.Append(s[i + 1]); i += 2; continue; }
                        if (s[i] == '\n') line++;
                        sb.Append(s[i++]);
                    }
                    i++;
                    list.Add(new Token { Kind = Tok.String, Text = sb.ToString(), Line = line, File = file });
                    continue;
                }
                if (char.IsLetterOrDigit(c) || c == '_' || c == '#' || (c == '.' && i + 1 < n && char.IsDigit(s[i + 1])))
                {
                    int st = i;
                    // A number?  123  1.5  .5  0x1F  1e3
                    if (char.IsDigit(c) || c == '.')
                    {
                        int j = i;
                        if (c == '0' && j + 1 < n && (s[j + 1] == 'x' || s[j + 1] == 'X'))
                        {
                            j += 2;
                            while (j < n && Uri.IsHexDigit(s[j])) j++;
                            if (j >= n || !(char.IsLetter(s[j]) || s[j] == '_'))
                            {
                                list.Add(new Token { Kind = Tok.Number, Value = Convert.ToInt64(s.Substring(i + 2, j - i - 2), 16), Line = line, File = file, Text = s.Substring(i, j - i) });
                                i = j; continue;
                            }
                        }
                        j = i;
                        while (j < n && char.IsDigit(s[j])) j++;
                        if (j < n && s[j] == '.' && j + 1 < n && char.IsDigit(s[j + 1])) { j++; while (j < n && char.IsDigit(s[j])) j++; }
                        else if (j < n && s[j] == '.' && !(j + 1 < n && char.IsLetter(s[j + 1]))) j++; // "1." is a float
                        if (j < n && (s[j] == 'e' || s[j] == 'E') && j + 1 < n && (char.IsDigit(s[j + 1]) || ((s[j + 1] == '-' || s[j + 1] == '+') && j + 2 < n && char.IsDigit(s[j + 2]))))
                        { j += 2; while (j < n && char.IsDigit(s[j])) j++; }
                        if (j < n && (s[j] == 'f' || s[j] == 'F') && !(j + 1 < n && char.IsLetterOrDigit(s[j + 1]))) { j++; }
                        if (j >= n || !(char.IsLetter(s[j]) || s[j] == '_' || s[j] == '#'))
                        {
                            string num = s.Substring(i, j - i).TrimEnd('f', 'F');
                            double v;
                            double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
                            list.Add(new Token { Kind = Tok.Number, Value = v, Line = line, File = file, Text = s.Substring(i, j - i) });
                            i = j; continue;
                        }
                    }
                    i = st;
                    while (i < n && (char.IsLetterOrDigit(s[i]) || s[i] == '_' || s[i] == '#'
                                     || (s[i] == '.' && i + 1 < n && (char.IsLetter(s[i + 1]) || s[i + 1] == '_'))))
                        i++;
                    list.Add(new Token { Kind = Tok.Ident, Text = s.Substring(st, i - st), Line = line, File = file });
                    continue;
                }
                string p = null;
                foreach (var m in Multi) if (string.CompareOrdinal(s, i, m, 0, m.Length) == 0) { p = m; break; }
                if (p == null) p = c.ToString();
                list.Add(new Token { Kind = Tok.Punct, Text = p, Line = line, File = file });
                i += p.Length;
            }
            list.Add(new Token { Kind = Tok.End, Text = "", Line = line, File = file });
            return list;
        }
    }

    /// <summary>A cursor over tokens.</summary>
    public sealed class TokenStream
    {
        public readonly List<Token> T;
        public int P;
        public TokenStream(List<Token> t) { T = t; }
        public Token Peek { get { return T[Math.Min(P, T.Count - 1)]; } }
        public Token PeekAt(int k) { return T[Math.Min(P + k, T.Count - 1)]; }
        public Token Next() { var t = Peek; if (P < T.Count - 1) P++; return t; }
        public bool AtEnd { get { return Peek.Kind == Tok.End; } }
        public bool Accept(string p) { if (Peek.Is(p) && Peek.Kind != Tok.String) { P++; return true; } return false; }
        public void Expect(string p) { if (!Accept(p)) throw Error("expected '" + p + "' but found '" + Peek + "'"); }
        public Exception Error(string msg) { var t = Peek; return new FormatException(t.File + ":" + t.Line + ": " + msg); }
    }
}
