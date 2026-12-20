using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace MacVoice
{
    static class Text
    {
        static readonly Dictionary<string, int> nums = new Dictionary<string, int> {
            {"zero",0},{"one",1},{"two",2},{"three",3},{"four",4},{"five",5},{"six",6},{"seven",7},{"eight",8},{"nine",9},{"ten",10},{"eleven",11},{"twelve",12},
            {"thirteen",13},{"fourteen",14},{"fifteen",15},{"sixteen",16},{"seventeen",17},{"eighteen",18},{"nineteen",19},
            {"twenty",20},{"thirty",30},{"forty",40},{"fifty",50},{"sixty",60},{"seventy",70},{"eighty",80},{"ninety",90} };

        /// Lower-case, strip punctuation, and turn spoken numbers into digits: "Click forty-two." -> "click 42"
        public static string Norm(string s)
        {
            var w = Regex.Replace(s.ToLowerInvariant().Replace('\u2019', '\''), "[^a-z0-9' ]+", " ").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var o = new List<string>();
            for (int i = 0; i < w.Length; )
            {
                int v; if (!nums.TryGetValue(w[i], out v)) { o.Add(w[i++]); continue; }
                i++;
                int d;
                if (v >= 20 && i < w.Length && nums.TryGetValue(w[i], out d) && d > 0 && d < 10) { v += d; i++; }
                else if (v > 0 && v < 10 && i < w.Length && w[i] == "hundred")
                {
                    v *= 100; i++; int j = i; if (j < w.Length && w[j] == "and") j++;
                    if (j < w.Length && nums.TryGetValue(w[j], out d) && d > 0)
                    {
                        v += d; i = j + 1; int e;
                        if (d >= 20 && i < w.Length && nums.TryGetValue(w[i], out e) && e > 0 && e < 10) { v += e; i++; }
                    }
                }
                o.Add(v.ToString());
            }
            return string.Join(" ", o);
        }

        /// The sayable part of an on-screen label: no shortcut hints, at most six words.
        public static string Label(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "";
            s = Regex.Replace(s, @"\(.*?\)|\t.*$|[\r\n].*$", " ");
            return string.Join(" ", Norm(s).Split(' ').Take(6));
        }
        static readonly Regex lead = new Regex(@"^(um+|i'm|uh+|er|ah|hmm|okay|ok|hey|so|and|now|then|just|please|alright|yeah|can you|could you) "), tail = new Regex(@" (please|now|thanks|thank you|okay|ok)$");
        /// Drop the small words people put around a command: "okay, show numbers please"
        public static string Trim(string norm) { string s; do { s = norm; norm = tail.Replace(lead.Replace(norm, ""), ""); } while (s != norm); return norm; }
        public static double Alike(string a, string b)
        {
            var d = new int[b.Length + 1]; for (int j = 0; j <= b.Length; j++) d[j] = j;
            for (int i = 1; i <= a.Length; i++) { int prev = d[0]; d[0] = i; for (int j = 1; j <= b.Length; j++) { int t = d[j]; d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1)); prev = t; } }
            return 1 - d[b.Length] / (double)Math.Max(1, Math.Max(a.Length, b.Length));
        }
        public static int Int(string s, int dflt) { int v; return int.TryParse(s, out v) ? v : dflt; }
    }

    /// One voice command. The phrase pattern yields both the speech grammar and the matcher.
    ///   word   (a|b) = one of, captured   [x|y] = optional   <num> <keys> <app> <name> <text> = captured slots
    sealed class Cmd
    {
        public string Cat, Phrase, Help, Srgs, Slot = ""; public Regex Rx; public Action<string[]> Run;
        int p;
        public Cmd(string cat, string phrase, Action<string[]> run, string help)
        {
            Cat = cat; Phrase = phrase; Run = run; Help = help;
            foreach (var s in new[] { "text", "name", "app" }) if (phrase.Contains("<" + s + ">")) Slot = s;
            string rx; Seq(out rx, out Srgs); Rx = new Regex("^" + rx + "$", RegexOptions.CultureInvariant);
        }
        void Seq(out string rx, out string gr)
        {
            var r = new StringBuilder(); var g = new StringBuilder();
            while (p < Phrase.Length)
            {
                char c = Phrase[p];
                if (c == ' ') { p++; continue; }
                if (c == ']' || c == '|') break;
                if (c == '(')
                {
                    int e = Phrase.IndexOf(')', p); var alts = Phrase.Substring(p + 1, e - p - 1).Split('|'); p = e + 1;
                    r.Append(" (" + string.Join("|", alts.OrderByDescending(a => a.Length)) + ")");
                    g.Append("<one-of>" + string.Concat(alts.Select(a => "<item>" + a + "</item>")) + "</one-of>");
                }
                else if (c == '<')
                {
                    int e = Phrase.IndexOf('>', p); string slot = Phrase.Substring(p + 1, e - p - 1); p = e + 1;
                    r.Append(slot == "num" ? @" (\d+)" : " (.+?)");
                    g.Append(slot == "text" ? "<item repeat=\"1-12\"><ruleref uri=\"grammar:dictation\" type=\"application/srgs+xml\"/></item>" : "<ruleref uri=\"#" + slot + "\"/>");
                }
                else if (c == '[')
                {
                    p++; var rs = new List<string>(); var gs = new List<string>();
                    while (true) { string a, b; Seq(out a, out b); rs.Add(a); gs.Add(b); if (Phrase[p++] == ']') break; }
                    r.Append("(?:" + string.Join("|", rs) + ")?");
                    g.Append("<item repeat=\"0-1\"><one-of>" + string.Concat(gs.Select(x => "<item>" + x + "</item>")) + "</one-of></item>");
                }
                else
                {
                    int s = p; while (p < Phrase.Length && " ()[]|<".IndexOf(Phrase[p]) < 0) p++;
                    string w = Phrase.Substring(s, p - s); r.Append(" " + w); g.Append(" " + w + " ");
                }
            }
            rx = r.ToString(); gr = g.ToString();
        }
        /// Every wording of a command that has no slots, for near-miss matching.
        public List<string> Wordings()
        {
            if (Phrase.Contains("<")) return new List<string>(); var l = new List<string> { "" };
            foreach (Match m in Regex.Matches(Phrase, @"\(([^)]*)\)|\[([^\[\]]*)\]|[^\s()\[\]]+"))
            {
                var opts = m.Groups[1].Success ? m.Groups[1].Value.Split((char)124) : m.Groups[2].Success ? new[] { "", m.Groups[2].Value } : new[] { m.Value };
                l = l.SelectMany(a => opts.Select(o => (a + " " + o).Trim())).Take(300).ToList();
            }
            return l.Select(x => Regex.Replace(x, @"\s+", " ")).Where(x => x.IndexOfAny("([|".ToCharArray()) < 0).ToList();
        }
        public string[] Match(string norm)
        {
            var m = Rx.Match(" " + norm); if (!m.Success) return null;
            return m.Groups.Cast<Group>().Skip(1).Select(x => x.Value).ToArray();
        }
    }

    static class Srgs
    {
        public const string Numbers = @"
<rule id='digit'><one-of><item>one</item><item>two</item><item>three</item><item>four</item><item>five</item><item>six</item><item>seven</item><item>eight</item><item>nine</item></one-of></rule>
<rule id='sub'><one-of><item><ruleref uri='#digit'/></item><item>ten</item><item>eleven</item><item>twelve</item><item>thirteen</item><item>fourteen</item><item>fifteen</item><item>sixteen</item><item>seventeen</item><item>eighteen</item><item>nineteen</item>
<item><one-of><item>twenty</item><item>thirty</item><item>forty</item><item>fifty</item><item>sixty</item><item>seventy</item><item>eighty</item><item>ninety</item></one-of><item repeat='0-1'><ruleref uri='#digit'/></item></item></one-of></rule>
<rule id='num'><one-of><item><ruleref uri='#sub'/></item><item><ruleref uri='#digit'/> hundred <item repeat='0-1'><item repeat='0-1'>and</item><ruleref uri='#sub'/></item></item></one-of></rule>";

        public static string List(string id, IEnumerable<string> items)
        {
            return "<rule id='" + id + "'><one-of>" + string.Concat(items.Select(i => "<item>" + SecurityElement.Escape(i) + "</item>")) + "</one-of></rule>";
        }
        public static string Doc(IEnumerable<string> bodies, params string[] rules)
        {
            return "<?xml version='1.0' encoding='utf-8'?><grammar version='1.0' xml:lang='en-US' root='top' mode='voice' xmlns='http://www.w3.org/2001/06/grammar'>"
                + "<rule id='top' scope='public'><one-of>" + string.Concat(bodies.Select(b => "<item>" + b + "</item>")) + "</one-of></rule>" + string.Concat(rules) + "</grammar>";
        }
    }
}
