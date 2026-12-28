using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MacVoice
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            if (args.Length > 1 && args[0] == "--do") return Send(string.Join(" ", args.Skip(1)));
            if (args.Length > 1 && args[0] == "--neuraltest") { SelfTest.Neural_(args[1], args.Length > 2 ? args[2] : null); return 0; }
            if (args.Length > 1 && args[0] == "--selftest") { SelfTest.Run(args[1]); return 0; }
            bool first; using (new Mutex(true, "MacVoice.Single", out first))
            {
                if (!first && !args.Contains("--replace")) return Send("show bar only");
                Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new App()); return 0;
            }
        }

        /// Hand a phrase to the running copy, as if it had been spoken. 1 = command, 2 = not a command, 0 = not running.
        static int Send(string text)
        {
            var h = Native.FindWindow(null, "MacVoiceBar"); if (h == IntPtr.Zero) return 0;
            var d = new Native.COPYDATA { cb = text.Length * 2, lpData = Marshal.StringToHGlobalUni(text) }; IntPtr r;
            Native.SendMessageTimeout(h, 0x4A, IntPtr.Zero, ref d, 2, 5000, out r); return (int)r;
        }
    }

    sealed class App : ApplicationContext
    {
        static readonly string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MacVoice");
        static readonly string cfg = Path.Combine(dir, "settings.txt"), custom = Path.Combine(dir, "commands.txt");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        readonly Dictionary<string, string> set = new Dictionary<string, string>();
        readonly Commands cmds = new Commands(); readonly Scanner scan = new Scanner(); readonly IEngine speech; readonly Bar bar; readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip(); readonly Icon on = MakeIcon(true), off = MakeIcon(false);
        Help help; bool mic = true, speaking; int speakTick; List<Target> pending; string error; DateTime customTime;
        readonly System.Windows.Forms.Timer later = new System.Windows.Forms.Timer { Interval = 300 };

        public App()
        {
            try { foreach (var l in File.ReadAllLines(cfg)) { int i = l.IndexOf('='); if (i > 0) set[l.Substring(0, i)] = l.Substring(i + 1); } } catch { }
            var xy = Get("bar").Split(','); Point? at = null; int px, py; if (xy.Length == 2 && int.TryParse(xy[0], out px) && int.TryParse(xy[1], out py)) at = new Point(px, py);
            bar = new Bar(at); bar.ToggleRequested += Toggle; bar.Moved += p => Put("bar", p.X + "," + p.Y);
            bar.RemoteTest = cmds.Matches; bar.RemoteCommand = t => { if (t == "show bar only") bar.Show(); else if (!cmds.Try(t)) bar.Heard(t, false); speech.Modes(); };
            var force = bar.Handle; scan.BarHandle = force; var f2 = cmds.Over.Handle;

            cmds.Say = t => bar.Heard(t, true); cmds.Alert = t => { if (!bar.Visible) bar.Show(); bar.Heard(t, true); }; cmds.StateChanged = State; cmds.Rescan = () => { scan.Live = Live; scan.Kick(); later.Stop(); later.Start(); };
            later.Tick += delegate { later.Stop(); bar.ClickThrough(false); scan.Kick(); };
            cmds.BeforeClick = p => { if (bar.Visible && bar.Area.Contains(p)) bar.ClickThrough(true); };
            cmds.ShowHelp = ToggleHelp; cmds.ToggleBar = () => { bar.Visible = !bar.Visible; Put("hidden", bar.Visible ? "" : "1"); }; cmds.EditCustom = EditCustom;

            menu.Opening += delegate { BuildMenu(); }; BuildMenu(); bar.MenuRequested += delegate { menu.Show(Cursor.Position); };
            tray.ContextMenuStrip = menu; tray.Visible = true; tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) Toggle(); };

            cmds.LoadCustom(custom); customTime = Stamp();
            speech = Neural.Present(Neural.Dir) ? (IEngine)new Neural(bar) { IsCommand = cmds.IsCommand } : new Speech(cmds);
            speech.Heard += Heard; speech.Level += v => bar.Level(v);
            speech.Speaking += b => { speaking = b; speakTick = Environment.TickCount; if (!b && pending != null) { var p = pending; pending = null; bar.BeginInvoke((Action)delegate { cmds.Update(p); }); } };
            speech.MicChanged += b => { mic = b; State(); };
            scan.Scanned += t => { try { bar.BeginInvoke((Action)delegate { OnScan(t); }); } catch { } };
            if (Get("hidden") != "1") bar.Show(); State();
            try { speech.Load(); speech.Listen(); } catch (Exception e) { error = e.Message; State(); }
            scan.Start(); FindApps();
        }

        string Get(string k) { string v; return set.TryGetValue(k, out v) ? v : ""; }
        void Put(string k, string v) { set[k] = v; try { Directory.CreateDirectory(dir); File.WriteAllLines(cfg, set.Select(p => p.Key + "=" + p.Value)); } catch { } }
        bool Live { get { return cmds.Awake && (cmds.Over.Mode == View.Numbers || cmds.Over.Mode == View.Names); } }

        void State()
        {
            scan.Paused = !cmds.Awake; if (speech != null && error == null) speech.Modes();
            string s = error ?? (!mic ? "No microphone found" : !cmds.Awake ? "Say \u201CStart listening\u201D" : cmds.Mode == Mode.Dictation ? "Listening" : cmds.Mode == Mode.Command ? "Listening \u2013 commands only" : "Spelling");
            bar.Set(cmds.Awake, mic && error == null, s); tray.Icon = cmds.Awake && mic ? on : off; tray.Text = ("MacVoice \u2013 " + s).Substring(0, Math.Min(63, s.Length + 11));
        }
        void Toggle() { if (cmds.PowerPending) { cmds.CancelPower(); return; } cmds.Wake(!cmds.Awake); scan.Kick(); }

        void OnScan(List<Target> t)
        {
            if (customTime != Stamp()) { customTime = Stamp(); cmds.LoadCustom(custom); if (error == null) speech.LoadStatic(); }
            if (error == null) speech.SetNames(t);
            // Hold the labels still while someone is mid-sentence, so the number they read is the number they get.
            if (speaking && Environment.TickCount - speakTick < 3000) { pending = t; return; }
            pending = null; cmds.Update(t); scan.Live = Live; if (Live && bar.Visible) bar.Raise();
        }
        static DateTime Stamp() { try { return File.GetLastWriteTimeUtc(custom); } catch { return DateTime.MinValue; } }

        void Heard(string text, string from, float conf)
        {
            if (from == "error") { error = text; State(); return; }
            if (from == "neural") { HeardFree(text); return; }
            if (!cmds.Awake) { if (from == "wake" && conf > 0.45f) { cmds.Wake(true); scan.Kick(); } return; }
            if (from == "dictation" || from == "text")
            {
                if (!Punctuation.Only(text) && conf > 0.6f && cmds.Try(text, from == "text")) { speech.Modes(); return; }
                if (from == "dictation" && cmds.Mode == Mode.Dictation && conf > 0.08f && Scanner.FocusIsEditable()) { cmds.Dictate(text); bar.Heard(text, true); }
                else bar.Heard(text, false);
                return;
            }
            string n = Text.Norm(text);
            if (conf < Speech.Need(from, n)) { bar.Heard(text + "?", false); return; }
            if (from == "spell") { cmds.Spell(n); bar.Heard(Commands.SpellOut(n), true); return; }
            if (!cmds.Try(text)) bar.Heard(text, false);
            speech.Modes();
        }

        /// Like the Mac: a command if it is one, otherwise typed when the cursor is in a text field.
        void HeardFree(string text)
        {
            string n = Text.Trim(Text.Norm(text)); if (n == "") return;
            // While a shut down is counting down, err on the side of stopping it.
            if (cmds.PowerPending && System.Text.RegularExpressions.Regex.IsMatch(n, @"\b(cancel|stop|wait|no|don't|never mind)\b")) { cmds.CancelPower(); return; }
            if (!cmds.Awake) { if (n.Contains("wake up") || n.Contains("start listening")) { cmds.Wake(true); scan.Kick(); } return; }
            if (cmds.Mode == Mode.Spelling && n.Split((char)32).All(w => w.Length == 1 || w == "ray" || w == "cap" || w == "capital" || w == "space" || KeyNames.Nato.Contains(w))) { cmds.Spell(n); bar.Heard(Commands.SpellOut(n), true); return; }
            bool field = cmds.Mode == Mode.Dictation && Scanner.FocusIsEditable();
            if (!(field && Punctuation.Only(text)) && cmds.TryLoose(text, field)) return;
            if (field) { cmds.Dictate(text); bar.Heard(text, true); } else bar.Heard(text, false);
        }

        /// List installed apps in the background; "Open ..." works as soon as this finishes.
        void FindApps()
        {
            var t = new Thread(delegate ()
            {
                var d = AppList(); try { bar.BeginInvoke((Action)delegate { cmds.Apps = d; if (error == null) speech.LoadStatic(); }); } catch { }
            }) { IsBackground = true }; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        public static Dictionary<string, string> AppList()
        {
            var d = new Dictionary<string, string>();
            try
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                foreach (dynamic i in sh.NameSpace("shell:AppsFolder").Items()) { string n = Text.Label((string)i.Name); if (n.Length > 1 && !n.StartsWith("uninstall") && !d.ContainsKey(n)) d[n] = (string)i.Path; }
            }
            catch { }
            return d;
        }

        void ToggleHelp() { if (help != null && !help.IsDisposed && help.Visible) { help.Close(); return; } help = new Help(cmds); help.Show(); help.Activate(); }
        void EditCustom()
        {
            if (!File.Exists(custom)) { Directory.CreateDirectory(dir); File.WriteAllText(custom, "# Your own voice commands, one per line:  what you say = what happens\r\n# Saved changes are picked up straight away. Use ; to chain steps. Examples:\r\n#\r\n# sign off = type Kind regards,\\n\r\n# open my notes = open C:\\Users\\Public\\Documents\r\n# save and close = press command s; press command w\r\n"); }
            Process.Start("notepad.exe", "\"" + custom + "\"");
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            Item(cmds.Awake ? "Stop Listening" : "Start Listening", false, Toggle); menu.Items.Add("-");
            foreach (Mode m in Enum.GetValues(typeof(Mode))) { var mm = m; Item(m == Mode.Dictation ? "Commands and Typing" : m == Mode.Command ? "Commands Only" : "Spelling", cmds.Mode == m, delegate { cmds.Mode = mm; State(); }); }
            menu.Items.Add("-");
            Item("Show Numbers", cmds.Over.Mode == View.Numbers, delegate { cmds.Try(cmds.Over.Mode == View.Numbers ? "hide numbers" : "show numbers"); speech.Modes(); });
            Item("Show Commands\u2026", false, ToggleHelp); Item("Edit Custom Commands\u2026", false, EditCustom); Item("Status Bar", bar.Visible, cmds.ToggleBar);
            menu.Items.Add("-");
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) Item("Open at Login", k != null && k.GetValue("MacVoice") != null, delegate
            {
                using (var w = Registry.CurrentUser.CreateSubKey(RunKey)) if (w.GetValue("MacVoice") != null) w.DeleteValue("MacVoice"); else w.SetValue("MacVoice", "\"" + Application.ExecutablePath + "\"");
            });
            Item("Restart as Administrator", false, delegate { try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--replace") { Verb = "runas", UseShellExecute = true }); Quit(); } catch { } });
            Item("Quit MacVoice", false, Quit);
        }
        void Item(string t, bool check, Action a) { menu.Items.Add(new ToolStripMenuItem(t, null, delegate { a(); }) { Checked = check }); }
        void Quit() { cmds.Wake(false); tray.Visible = false; speech.Dispose(); ExitThread(); }

        static Icon MakeIcon(bool live)
        {
            using (var b = new Bitmap(32, 32))
            {
                using (var g = Graphics.FromImage(b)) { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; using (var c = new SolidBrush(live ? Color.FromArgb(10, 132, 255) : Color.FromArgb(110, 110, 115))) g.FillEllipse(c, 0, 0, 31, 31); Bar.Mic(g, 15.5f, 15.5f, 1.5f, live); }
                return Icon.FromHandle(b.GetHicon());
            }
        }
    }

    /// "Show commands": a searchable list.
    sealed class Help : Form
    {
        public Help(Commands c)
        {
            Text = "Voice Control Commands"; Font = new Font("Segoe UI", 10); AutoScaleMode = AutoScaleMode.None; float s = Native.GetDpiForSystem() / 96f; var wa = Screen.PrimaryScreen.WorkingArea; ClientSize = new Size(Math.Min((int)(820 * s), wa.Width * 8 / 10), Math.Min((int)(600 * s), wa.Height * 8 / 10)); StartPosition = FormStartPosition.CenterScreen; BackColor = Color.FromArgb(30, 30, 32); ShowIcon = false;
            var list = new ListView { Dock = DockStyle.Fill, View = System.Windows.Forms.View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.None, BorderStyle = BorderStyle.None, BackColor = BackColor, ForeColor = Color.White, ShowGroups = false, AccessibleName = "Commands" };
            list.Columns.Add("Say", ClientSize.Width * 45 / 100); list.Columns.Add("What it does", ClientSize.Width / 2);
            var find = new TextBox { Dock = DockStyle.Top, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.FromArgb(50, 50, 54), ForeColor = Color.White, AccessibleName = "Search commands" };
            Action fill = delegate
            {
                list.BeginUpdate(); list.Items.Clear(); string q = find.Text.Trim().ToLower();
                foreach (var grp in c.All.GroupBy(x => x.Cat))
                {
                    var hits = grp.Where(x => q == "" || (x.Phrase + " " + x.Help + " " + x.Cat).ToLower().Contains(q)).ToList(); if (hits.Count == 0) continue;
                    list.Items.Add(new ListViewItem(grp.Key) { Font = new Font(Font, FontStyle.Bold), ForeColor = Color.FromArgb(100, 180, 255) });
                    foreach (var x in hits) list.Items.Add(new ListViewItem(new[] { "   " + Pretty(x.Phrase), x.Help }));
                }
                list.EndUpdate();
            };
            find.TextChanged += delegate { fill(); }; Controls.Add(list); Controls.Add(find); fill();
            list.Resize += delegate { list.Columns[1].Width = Math.Max(200, list.ClientSize.Width - list.Columns[0].Width - 4); };
            KeyPreview = true; KeyDown += (o, e) => { if (e.KeyCode == System.Windows.Forms.Keys.Escape) Close(); };
        }
        static string Pretty(string p)
        {
            p = p.Replace("(", "").Replace(")", "").Replace("|", " / ").Replace("<num>", "\u2039number\u203A").Replace("<name>", "\u2039name\u203A").Replace("<app>", "\u2039app\u203A").Replace("<text>", "\u2039words\u203A").Replace("<keys>", "\u2039keys\u203A");
            return char.ToUpper(p[0]) + p.Substring(1);
        }
    }

    /// Speaks phrases with Windows' text-to-speech and checks that the recogniser hears the right command.
    static class SelfTest
    {
        /// Synthetic voices say commands and ordinary sentences; every result goes through the real decision, with actions switched off.
        public static void Neural_(string file, string wavs)
        {
            var log = new List<string>(); int ok = 0, bad = 0; var ms = new List<long>();
            try
            {
                var c = new Commands { Apps = App.AppList() }; string did = ""; c.StateChanged = c.Rescan = delegate { }; c.Say = delegate { };
                c.Dry = (cmd, a) => did = cmd.Phrase + " {" + string.Join(",", a) + "}"; c.Over.Mode = View.Numbers;
                var load = Stopwatch.StartNew(); var n = Neural.ForTest(Neural.Dir); n.IsCommand = c.IsCommand; int stuck = 0; log.Add("model loaded in " + load.ElapsedMilliseconds + "ms");
                string[] say = { "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "twenty", "show numbers", "hide numbers", "click twelve", "forty seven", "one hundred and five", "double click nine", "right click thirty three", "click save", "click cancel", "show grid", "show window grid", "scroll down", "scroll up three times", "go to sleep", "stop listening", "command mode", "press command shift t", "press return", "press escape", "open system settings", "open finder", "open notepad", "switch to file explorer", "close window", "new tab", "select all", "copy that", "paste that", "delete previous two words", "move to end of line", "drag five to nine", "show commands", "undo that", "select previous word", "minimize window", "replace cat with dog", "search for weather tomorrow" };
                string[] marks = { "comma", "full stop", "colon", "semicolon", "backslash", "forward slash", "question mark", "exclamation mark", "period", "open bracket", "hello comma how are you question mark", "c colon backslash users backslash public", "thank you comma see you tomorrow full stop", "john at sign example dot com" };
                foreach (var x in new[] { "shut down", "shut down the computer", "restart the computer", "put the computer to sleep" }) say = say.Concat(new[] { x }).ToArray();
                string[] casual = { "okay can you show numbers please|show numbers", "just scroll down|scroll down", "um open notepad|open notepad" };
                string[] talk = { "I will meet you at the station tomorrow morning", "what do you think about the weather", "thanks for sending that over", "can you hear me", "we can close the window later", "I have two brothers", "select the best option for our customers and let me know", "she closed the door and left", "that sounds good to me", "please open the document I sent you yesterday" };
                using (var tts = new System.Speech.Synthesis.SpeechSynthesizer())
                foreach (var v in tts.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith("en")).Take(4))
                foreach (var item in say.Select(x => x + "|" + x).Concat(casual).Concat(talk.Select(x => x + "|")).Concat(marks.Select(x => x + "|#")))
                {
                    var q = item.Split((char)124); tts.SelectVoice(v.VoiceInfo.Name); var m = new MemoryStream();
                    tts.SetOutputToAudioStream(m, new System.Speech.AudioFormat.SpeechAudioFormatInfo(16000, System.Speech.AudioFormat.AudioBitsPerSample.Sixteen, System.Speech.AudioFormat.AudioChannel.Mono)); tts.Speak(q[0]); tts.SetOutputToNull();
                    var pcm = new short[m.Length / 2]; Buffer.BlockCopy(m.ToArray(), 0, pcm, 0, pcm.Length * 2);
                    did = ""; if (q[1] == "#") { var hm = n.Hear(pcm); string g1 = string.Join(" / ", hm.Select(x => Punctuation.Compose(x).S)), w1 = Punctuation.Compose(q[0]).S; bool k = Text.Norm(g1) == Text.Norm(w1) && new string(g1.Where(char.IsPunctuation).ToArray()).TrimEnd('.') == new string(w1.Where(char.IsPunctuation).ToArray()).TrimEnd('.') && (hm.Count > 0 && !(Punctuation.Only(q[0]) && g1 != w1)); if (k) ok++; else bad++; log.Add((k ? "ok   " : "MISS ") + v.VoiceInfo.Name.Replace("Microsoft ", "") + " | " + q[0] + " => " + string.Join(" / ", hm) + " => " + g1); continue; }
                    if (q[1] != "") c.TryLoose(q[1], true); string want = did == "" ? "typed" : did;
                    var heard = n.Hear(pcm); ms.Add(n.LastDecodeMs); did = ""; string all = string.Join(" / ", heard); bool cmd = heard.Count > 0 && c.TryLoose(heard[0], true);
                    string got = heard.Count == 0 ? "nothing heard" : cmd ? did : "typed"; bool good = got == want && (q[1] != "" || heard.Count == 1); if (good) ok++; else bad++;
                    log.Add((good ? "ok   " : "MISS ") + v.VoiceInfo.Name.Replace("Microsoft ", "") + " | " + q[0] + " => " + all + " => " + got + "  " + n.LastDecodeMs + "ms");
                }
                log.Add("decode ms: median " + ms.OrderBy(x => x).ElementAt(ms.Count / 2) + ", slowest " + ms.Max());
                if (wavs != null) foreach (var f in Directory.GetFiles(wavs, "*.wav").OrderBy(x => x))
                {
                    var b = File.ReadAllBytes(f); int rate = BitConverter.ToInt32(b, 24), at = 12; while (at + 8 < b.Length && System.Text.Encoding.ASCII.GetString(b, at, 4) != "data") at += 8 + BitConverter.ToInt32(b, at + 4);
                    if (rate != 16000 || BitConverter.ToInt16(b, 22) != 1 || BitConverter.ToInt16(b, 34) != 16) { log.Add("SKIP " + Path.GetFileName(f) + " " + rate); continue; }
                    int len = Math.Min(BitConverter.ToInt32(b, at + 4), b.Length - at - 8); var pcm = new short[len / 2]; Buffer.BlockCopy(b, at + 8, pcm, 0, pcm.Length * 2);
                    log.Add("WAV\t" + Path.GetFileNameWithoutExtension(f) + "\t" + string.Join(" ", n.Hear(pcm)) + "\t" + n.LastDecodeMs + "\t" + n.Stuck); if (n.Stuck) stuck++;
                }
                log.Add("phrases that never ended: " + stuck); log.Add("memory " + Process.GetCurrentProcess().PrivateMemorySize64 / 1048576 + "MB"); log.Add(ok + " passed, " + bad + " failed");
            }
            catch (Exception e) { log.Add("ERROR " + e); }
            File.WriteAllLines(file, log);
        }
        public static void Run(string file)
        {
            var log = new List<string>(); int ok = 0, bad = 0;
            var c = new Commands { Apps = App.AppList() }; c.StateChanged = c.Rescan = delegate { }; c.Say = delegate { };
            Action<string, string> Is = (a, b) => { if (a == b) ok++; else { bad++; log.Add("FAIL expected [" + b + "] got [" + a + "]"); } };
            Is(Text.Norm("Click forty-two."), "click 42"); Is(Text.Norm("one hundred and five"), "105"); Is(Text.Norm("drag twelve to three hundred twenty one"), "drag 12 to 321"); Is(Text.Label("Save As... (Ctrl+Shift+S)"), "save as");
            Is(string.Join(",", KeyNames.Parse("command shift t")), "17,16,84"); Is(string.Join(",", KeyNames.Parse("command q")), "18,115"); Is(string.Join(",", KeyNames.Parse("option left arrow")), "17,37"); Is(string.Join(",", KeyNames.Parse("shift tab")), "16,9"); Is(KeyNames.Parse("ok") == null ? "null" : "", "null");
            Is(Commands.SpellOut("alfa cap bravo x ray"), "aBx");
            Func<string, string> which = s => { string n = Text.Norm(s); var h = c.All.FirstOrDefault(x => x.Match(n) != null && !(x.Slot == "app" && !c.AppNames.Contains(x.Match(n).Last()))); return h == null ? "none" : h.Phrase + " {" + string.Join(",", h.Match(n)) + "}"; };
            Is(which("move right five pixels"), "none"); Is(which("move cursor right five pixels"), "move [the] (mouse|pointer|cursor) (up|down|left|right) [<num> [pixels]] {cursor,right,5}");
            Is(which("replace cat with dog"), "replace <text> with <text> {cat,dog}"); Is(which("go to the end of the document"), "(move to|go to) [the] (beginning|start|end) [of [the] (line|paragraph|document|text)] {go to,end,document}");

            foreach (var q in new[] {
                "Hello, comma, how are you? Question mark.|Hello, how are you?", "Hello comma world full stop|Hello, world.", "Hello. Comma. How are you|Hello, how are you", "Comma.|,", "Full stop.|.", "Back slash|\\", "C colon backslash users backslash public.|C:\\users\\public",
                "Semi-colon|;", "meet at 5 colon 30 exclamation mark|meet at 5:30!", "First full stop second full stop.|First. Second.", "open bracket one close bracket two|[one] two", "He said comma open quote hello close quote full stop|He said, \"hello\".",
                "john at sign example dot com.|john@example.com", "Add a comma here.|Add a comma here.", "It was a long period of time.|It was a long period of time.", "came to a full stop.|came to a full stop.", "one new line two|one\nTwo", "Hello, comma, I agree|Hello, I agree", "https colon slash slash example dot org|https://example.org", "wait dash what|wait - what", "An ordinary sentence, as usual.|An ordinary sentence, as usual." })
            { var h = q.Split('|'); Is(Punctuation.Compose(h[0]).S, h[1]); }
            Is(Punctuation.Only("Full stop.") && Punctuation.Only("colon backslash comma") && !Punctuation.Only("hello comma") ? "y" : "n", "y");
            { string did = ""; c.Dry = (cmd, a) => did = cmd.Cat; Func<string, string> run = s => { did = ""; return c.TryLoose(s, true) ? did : "typed"; };
              foreach (var s in new[] { "Shut down.", "Shutdown the computer.", "shut down my PC please", "Restart the computer.", "Turn off the computer.", "Put the computer to sleep.", "Sleep computer", "Sign out of Windows" }) Is(s + run(s), s + "Power");
              foreach (var s in new[] { "Cancel.", "Restart.", "They shut down the factory last year.", "I will restart the computer later.", "The computer shut down" }) Is(s + run(s), s + "typed");
              Is(run("go to sleep"), "Voice Control"); c.Dry = null; }

            Is(Text.Trim("okay show numbers please"), "show numbers"); Is(c.All.First(x => x.Phrase.StartsWith("stop listening") || x.Phrase.StartsWith("(stop")).Wordings().Contains("go to sleep") ? "y" : "n", "y");
            { string did = ""; c.Say = x => did = x; c.ShowHelp = delegate { did = "help"; };
              Is(c.TryLoose("Show command.", true) ? did : "typed", "help"); did = ""; Is(c.TryLoose("I will show the commands to him tomorrow", true) ? did : "typed", "typed"); Is(c.TryLoose("we can close the window later", true) ? did : "typed", "typed"); c.Say = delegate { }; }

            string[] say = { "show numbers", "hide numbers", "click twelve", "forty seven", "one hundred and five", "double click nine", "right click thirty three", "click save", "click cancel", "show grid", "show window grid", "scroll down", "scroll up three times", "go to sleep", "stop listening", "command mode", "press command shift t", "press return", "press escape", "open system settings", "open finder", "open notepad", "switch to file explorer", "close window", "new tab", "select all", "copy that", "delete previous two words", "move to end of line", "drag five to nine", "show commands", "undo that", "select previous word", "minimize window", "replace cat with dog", "search for weather tomorrow" };
            string[] chatter = { "I will meet you at the station tomorrow morning", "what do you think about the weather", "we should have dinner with them next week", "thanks for sending that over", "I think so too", "yeah okay", "the meeting is at five", "can you hear me", "let me have a look at it", "one of my friends told me about this", "she closed the door and left", "maybe we could go there on the weekend", "that sounds good to me", "hello how are you", "I have two brothers", "no not really", "well that was fun" };
            using (var tts = new System.Speech.Synthesis.SpeechSynthesizer())
            foreach (var v in tts.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith("en")).Take(3).Reverse())
            using (var sp = new Speech(c)) // a fresh engine each, since it adapts to whoever is speaking
            {
                sp.Load(); c.Over.Mode = View.Numbers; sp.SetNamesNow(new[] { "save", "cancel", "back", "new folder", "bookmarks", "reload" }); sp.Modes();
                foreach (var s in say.Concat(chatter))
                {
                    tts.SelectVoice(v.VoiceInfo.Name); var ms = new MemoryStream(); tts.SetOutputToWaveStream(ms);
                    var pb = new System.Speech.Synthesis.PromptBuilder(); pb.AppendBreak(TimeSpan.FromMilliseconds(400)); pb.AppendText(s); pb.AppendBreak(TimeSpan.FromMilliseconds(400)); tts.Speak(pb); tts.SetOutputToNull(); ms.Position = 0;
                    var sw = Stopwatch.StartNew(); var r = sp.FromWav(ms); string got = r == null ? "(nothing)" : r.Text; bool talk = chatter.Contains(s);
                    bool good = talk ? r == null || r.Grammar.Name == "dictation" || r.Confidence < Speech.Need(r.Grammar.Name, Text.Norm(got)) : r != null && Text.Norm(got) == Text.Norm(s) && (r.Grammar.Name == "dictation" || r.Confidence >= Speech.Need(r.Grammar.Name, Text.Norm(got)));
                    if (good) ok++; else bad++;
                    log.Add((good ? "ok   " : "MISS ") + v.VoiceInfo.Name.Split(' ').ElementAtOrDefault(1) + " | " + s + " => " + got + (r == null ? "" : " [" + r.Grammar.Name + " " + r.Confidence.ToString("0.00") + "]") + " " + sw.ElapsedMilliseconds + "ms");
                }
            }
            log.Add(ok + " passed, " + bad + " failed"); File.WriteAllLines(file, log);
        }
    }
}
