using System.Collections.Generic;
using System.Linq;

namespace MacVoice
{
    /// Spoken key names, using Mac vocabulary and mapped to what the same shortcut does on Windows.
    static class KeyNames
    {
        public static readonly Dictionary<string, ushort> Mods = new Dictionary<string, ushort> {
            {"command",Keys_.Ctrl},{"control",Keys_.Ctrl},{"shift",Keys_.Shift},{"option",Keys_.Alt},{"alt",Keys_.Alt},{"windows",Keys_.Win} };

        public static readonly string[] Nato = { "alfa","bravo","charlie","delta","echo","foxtrot","golf","hotel","india","juliett","kilo","lima","mike","november","oscar","papa","quebec","romeo","sierra","tango","uniform","victor","whiskey","x ray","yankee","zulu" };

        public static readonly Dictionary<string, ushort> Named = new Dictionary<string, ushort> {
            {"return",13},{"enter",13},{"escape",27},{"tab",9},{"space bar",32},{"space",32},{"delete",8},{"backspace",8},{"forward delete",0x2E},
            {"up arrow",0x26},{"down arrow",0x28},{"left arrow",0x25},{"right arrow",0x27},{"up",0x26},{"down",0x28},{"left",0x25},{"right",0x27},
            {"home",0x24},{"end",0x23},{"page up",0x21},{"page down",0x22},{"insert",0x2D},{"print screen",0x2C},{"menu key",0x5D},{"windows key",0x5B},
            {"comma",0xBC},{"period",0xBE},{"slash",0xBF},{"backslash",0xDC},{"semicolon",0xBA},{"apostrophe",0xDE},{"minus",0xBD},{"plus",0xBB},{"equals",0xBB},
            {"left bracket",0xDB},{"right bracket",0xDD},{"grave accent",0xC0} };

        static readonly Dictionary<string, ushort> all = Build();
        static Dictionary<string, ushort> Build()
        {
            var d = new Dictionary<string, ushort>(Named);
            for (int i = 0; i < 26; i++) { d[((char)('a' + i)).ToString()] = (ushort)('A' + i); d[Nato[i]] = (ushort)('A' + i); }
            for (int i = 0; i < 10; i++) d[i.ToString()] = (ushort)('0' + i);
            for (int i = 1; i <= 12; i++) d["f " + i] = d["f" + i] = (ushort)(0x6F + i);
            return d;
        }

        /// SRGS rule: up to four modifiers, then one key.
        public static string Rule()
        {
            string[] digits = { "zero","one","two","three","four","five","six","seven","eight","nine","ten","eleven","twelve" };
            var keys = Named.Keys.Concat(Nato).Concat(Enumerable.Range('a', 26).Select(c => ((char)c).ToString())).Concat(digits.Take(10)).Concat(digits.Skip(1).Select(n => "f " + n));
            return "<rule id='keys'><item repeat='0-4'><one-of>" + string.Concat(Mods.Keys.Select(m => "<item>" + m + "</item>")) + "</one-of></item><ruleref uri='#key'/></rule>" + Srgs.List("key", keys);
        }

        /// "command shift t" -> chord, or null if it is not a key combination.
        public static ushort[] Parse(string norm)
        {
            ushort m; ushort k; var w = norm.Split(' ').ToList(); var mods = new List<string>();
            string rest = norm;
            while (w.Count > 1 && Mods.TryGetValue(w[0], out m) && !all.ContainsKey(rest)) { mods.Add(w[0]); w.RemoveAt(0); rest = string.Join(" ", w); }
            if (rest.EndsWith(" key") && !all.ContainsKey(rest)) rest = rest.Substring(0, rest.Length - 4);
            if (!all.TryGetValue(rest, out k)) return null;

            bool cmd = mods.Contains("command"), opt = mods.Contains("option"), shift = mods.Contains("shift");
            if (cmd && !opt)
            {
                ushort[] r = null;
                if (k == 'Q') r = new ushort[] { Keys_.Alt, 0x73 };
                else if (k == 9) r = new ushort[] { Keys_.Alt, 9 };
                else if (k == 32) r = new ushort[] { Keys_.Win, 'S' };
                else if ((k == 'H' || k == 'M') && !shift) r = new ushort[] { Keys_.Win, Keys_.Down };
                else if (k == Keys_.Left) r = new ushort[] { Keys_.Home };
                else if (k == Keys_.Right) r = new ushort[] { Keys_.End };
                else if (k == Keys_.Up) r = new ushort[] { Keys_.Ctrl, Keys_.Home };
                else if (k == Keys_.Down) r = new ushort[] { Keys_.Ctrl, Keys_.End };
                else if (shift && (k == '4' || k == '5')) return new ushort[] { Keys_.Win, Keys_.Shift, 'S' };
                else if (shift && k == '3') return new ushort[] { Keys_.Win, 0x2C };
                if (r != null) return shift ? new ushort[] { Keys_.Shift }.Concat(r).ToArray() : r;
            }
            if (opt && !cmd && (k == Keys_.Left || k == Keys_.Right || k == 8 || k == 0x2E)) mods = mods.Select(x => x == "option" ? "control" : x).ToList();
            return mods.Select(x => Mods[x]).Distinct().Concat(new[] { k }).ToArray();
        }
    }
}
