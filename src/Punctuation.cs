using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MacVoice
{
    /// Dictated words ready to type. Left/Right: no space wanted on that side. Mark: starts with spoken punctuation.
    /// Auto: ends with punctuation the speech model guessed, which spoken punctuation may replace. Cap: a sentence just ended.
    sealed class Typed { public string S; public bool Left, Right, Mark, Auto, Cap; }

    /// Turns "hello comma how are you question mark" into "hello, how are you?"
    static class Punctuation
    {
        sealed class Sym { public string S; public bool L, R, Cap; }
        static readonly Dictionary<string, Sym> syms = new Dictionary<string, Sym>();
        static void Add(string s, bool l, bool r, bool cap, params string[] names) { foreach (var n in names) syms[n] = new Sym { S = s, L = l, R = r, Cap = cap }; }

        static Punctuation()
        {
            Add(".", true, false, true, "full stop", "fullstop", "period");
            Add("?", true, false, true, "question mark"); Add("!", true, false, true, "exclamation mark", "exclamation point");
            Add("\n", true, true, true, "new line", "newline"); Add("\n\n", true, true, true, "new paragraph");
            Add(",", true, false, false, "comma", "kama", "coma"); /* the last two are how the model mishears it */ Add(":", true, false, false, "colon", "kolan"); Add(";", true, false, false, "semicolon", "semi colon");
            Add("...", true, false, false, "ellipsis", "dot dot dot"); Add("%", true, false, false, "percent sign"); Add("\u00B0", true, false, false, "degree sign");
            Add("\\", true, true, false, "backslash", "back slash", "backward slash"); Add("/", true, true, false, "slash", "forward slash");
            Add(".", true, true, false, "dot"); Add("-", true, true, false, "hyphen"); Add("_", true, true, false, "underscore"); Add("'", true, true, false, "apostrophe"); Add("@", true, true, false, "at sign", "at symbol"); Add("^", true, true, false, "caret");
            Add("-", false, false, false, "dash", "minus sign"); Add("\u2014", false, false, false, "em dash"); Add("&", false, false, false, "ampersand", "and sign"); Add("*", false, false, false, "asterisk"); Add("+", false, false, false, "plus sign");
            Add("=", false, false, false, "equals sign", "equal sign"); Add("<", false, false, false, "less than sign"); Add(">", false, false, false, "greater than sign"); Add("|", false, false, false, "vertical bar", "pipe sign");
            Add("#", false, true, false, "hash sign", "hash symbol", "hashtag", "pound sign", "number sign"); Add("$", false, true, false, "dollar sign"); Add("\u20B9", false, true, false, "rupee sign"); Add("\u20AC", false, true, false, "euro sign"); Add("\u00A3", false, true, false, "pound sterling sign"); Add("~", false, true, false, "tilde");
            Add("(", false, true, false, "open parenthesis", "open parentheses", "left parenthesis", "open round bracket"); Add(")", true, false, false, "close parenthesis", "close parentheses", "right parenthesis", "close round bracket");
            Add("[", false, true, false, "open bracket", "left bracket", "open square bracket"); Add("]", true, false, false, "close bracket", "right bracket", "close square bracket");
            Add("{", false, true, false, "open brace", "open curly bracket", "left brace"); Add("}", true, false, false, "close brace", "close curly bracket", "right brace");
            Add("\"", false, true, false, "open quote", "open quotes", "begin quote"); Add("\"", true, false, false, "close quote", "close quotes", "end quote", "end quotes");
        }

        /// "a comma", "the colon": talking about the mark, not asking for one.
        static readonly HashSet<string> article = new HashSet<string> { "a", "an", "the", "another", "every", "each", "word" };
        static bool Meant(string name, string before, string after)
        {
            if (article.Contains(before)) return false;
            if (name == "period") return after != "of" && !new[] { "this", "that", "time", "trial", "long", "short", "whole", "same", "per" }.Contains(before);
            return !(name == "colon" && after == "cancer") && !(name == "kama" && after == "sutra") && !(name == "coma" && before == "in");
        }

        static string Plain(string w) { return string.Join(" ", new string(w.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : c == '-' ? ' ' : '\0').Where(c => c != '\0').ToArray()).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)); }

        static Sym At(string[] w, string[] p, int i, out int len)
        {
            for (len = Math.Min(3, w.Length - i); len > 0; len--)
            {
                Sym s; string name = string.Join(" ", p.Skip(i).Take(len));
                if (syms.TryGetValue(name, out s) && Meant(name, i > 0 ? p[i - 1] : "", i + len < p.Length ? p[i + len] : "")) return s;
            }
            return null;
        }
        static string[] Split(string text) { return text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries); }

        /// Nothing but punctuation names: never a command, whatever it resembles.
        public static bool Only(string text)
        {
            var w = Split(text); var p = w.Select(Plain).ToArray(); int n;
            for (int i = 0; i < w.Length; i += n) if (At(w, p, i, out n) == null) return false;
            return w.Length > 0;
        }

        public static Typed Compose(string text)
        {
            if (text.StartsWith("\n")) return new Typed { S = text, Left = true, Right = true, Cap = true };
            var w = Split(text); var p = w.Select(Plain).ToArray(); var r = new StringBuilder(); var t = new Typed();
            Sym last = null; bool joined = false, wasEnd = false; int n;
            for (int i = 0; i < w.Length; i += n)
            {
                var s = At(w, p, i, out n);
                if (s != null)
                {
                    // The model puts its own commas and full stops around the spoken name. The spoken one wins.
                    if (i > 0 && last == null) { int len = r.Length; while (r.Length > 0 && ",.;?!".IndexOf(r[r.Length - 1]) >= 0) r.Length--; if (len > r.Length && w[i - 1].IndexOfAny(".?!".ToCharArray()) >= 0) wasEnd = true; }
                    if (w[i + n - 1].IndexOfAny(".?!".ToCharArray()) >= 0) wasEnd = true;
                    if (i == 0) { t.Mark = true; t.Left = s.L; }
                    else if (!s.L && !(last != null && last.R)) r.Append(' ');
                    r.Append(s.S); if (s.L && s.R && s.S[0] != '\n') joined = true; last = s; continue;
                }
                n = 1; string x = w[i];
                if (last != null && char.IsLetter(x[0]))
                {
                    if (last.Cap) x = char.ToUpper(x[0]) + x.Substring(1);
                    else if (wasEnd && p[i] != "i" && !x.StartsWith("I'") && !x.StartsWith("I\u2019") && !x.Skip(1).Any(char.IsUpper)) x = char.ToLower(x[0]) + x.Substring(1);
                }
                bool time = last != null && last.S == ":" && r.Length > 1 && char.IsDigit(r[r.Length - 2]) && char.IsDigit(x[0]);    // 5:30
                if (i > 0 && !(last != null && last.R) && !time) r.Append(' ');
                r.Append(x); last = null; wasEnd = false;
            }
            if (last == null && joined && r.Length > 0 && r[r.Length - 1] == '.') r.Length--;     // no full stop after a path or address
            // "C colon backslash" comes back as "See colon backslash"
            t.S = System.Text.RegularExpressions.Regex.Replace(r.ToString(), @"\b(see|sea|c)(?=:\\)", "C", System.Text.RegularExpressions.RegexOptions.IgnoreCase); t.Right = last != null && last.R;
            char e = t.S == "" ? ' ' : t.S[t.S.Length - 1]; t.Auto = last == null && ",.?!".IndexOf(e) >= 0; t.Cap = last != null ? last.Cap : ".?!".IndexOf(e) >= 0;
            return t;
        }
    }
}
