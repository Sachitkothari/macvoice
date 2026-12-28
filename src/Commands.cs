using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MacVoice
{
    enum Mode { Dictation, Command, Spelling }

    /// Every command, and what it does. All of this runs on the UI thread.
    sealed class Commands
    {
        public readonly List<Cmd> All = new List<Cmd>();
        public readonly Overlay Over = new Overlay();
        public List<Target> Latest = new List<Target>();          // most recent scan, whether or not it is on display
        public Dictionary<string, string> Apps = new Dictionary<string, string>(); // spoken name -> AppsFolder id
        public Mode Mode = Mode.Dictation; public bool Awake = true;
        public Action<string> PowerDo = PowerNow, Alert;
        public Action StateChanged, ShowHelp, Rescan, ToggleBar, EditCustom; public Action<string> Say; public Action<Point> BeforeClick;

        public Action<Cmd, string[]> Dry; public bool Missed; string raw = ""; string last = ""; List<Target> pick; Action<Point> pickAction; readonly HashSet<ushort> held = new HashSet<ushort>(); bool mouseHeld; System.Windows.Forms.Timer opening;
        string lastDictated = ""; Typed lastTyped = new Typed(); int typedAt; IntPtr dictWindow; int depth;

        const string Units = "(character|characters|word|words|line|lines|paragraph|paragraphs)";
        const string Clicks = "(click|double click|triple click|right click|control click|command click|shift click|option click|tap|double tap|press)";
        static readonly Dictionary<string, string> alias = new Dictionary<string, string> {
            {"finder","explorer.exe"},{"file explorer","explorer.exe"},{"safari","https://www.google.com"},{"browser","https://www.google.com"},{"system settings","ms-settings:"},{"system preferences","ms-settings:"},
            {"settings","ms-settings:"},{"activity monitor","taskmgr.exe"},{"task manager","taskmgr.exe"},{"text edit","notepad.exe"},{"trash","shell:RecycleBinFolder"},{"downloads","shell:Downloads"},
            {"documents","shell:Personal"},{"desktop folder","shell:Desktop"},{"applications","shell:AppsFolder"},{"app store","ms-windows-store:"} };
        public IEnumerable<string> AppNames { get { return Apps.Keys.Concat(alias.Keys).Distinct(); } }

        void Add(string cat, string phrase, Action<string[]> run, string help = "") { All.Add(new Cmd(cat, phrase, run, help)); }
        void Key(string cat, string phrase, string help, params ushort[] k) { Add(cat, phrase, a => Keys_.Tap(k), help); }

        public Commands()
        {
            ushort C = Keys_.Ctrl, S = Keys_.Shift, A = Keys_.Alt, W = Keys_.Win;

            // ---- overlays
            string o = "Overlays";
            Add(o, "show numbers [continuously]", a => Labels(View.Numbers), "Number every item you can click. Stays up, and keeps itself current, until you hide it");
            Add(o, "show names [continuously]", a => Labels(View.Names), "Label items with their names");
            Add(o, "show grid [continuously]", a => Grid(false), "Grid over the whole screen. Say a number to zoom in");
            Add(o, "show window grid [continuously]", a => Grid(true), "Grid over the front window only");
            Add(o, "hide (numbers|names|grid|window grid)", a => HideOverlay(), "Remove the overlay");
            Add(o, "<num>", a => Number(int.Parse(a[0])), "With an overlay up: click that item, or zoom into that grid cell");

            // ---- voice control itself
            string v = "Voice Control";
            Add(v, "(stop listening|go to sleep)", a => Wake(false), "Pause. Only \u201CStart listening\u201D or \u201CWake up\u201D is heard");
            Add(v, "(start listening|wake up)", a => Wake(true), "Resume");
            Add(v, "(dictation|command|spelling) mode", a => { Mode = (Mode)Enum.Parse(typeof(Mode), a[0], true); StateChanged(); }, "Dictation types what isn\u2019t a command; Command ignores it; Spelling takes letters");
            Add(v, "(show|hide) commands", a => ShowHelp(), "Open or close this list");
            Add(v, "(show|hide) (bar|status bar)", a => ToggleBar(), "Show or hide the bar at the top");
            Add(v, "edit custom commands", a => EditCustom(), "Open your own commands file");
            Add(v, "repeat that [<num> times]", a => { string l = last; if (l != "") for (int i = 0; i < Math.Min(Text.Int(a[0], 1), 50); i++) { Try(l); last = l; } }, "Run the last command again");

            // ---- mouse
            string m = "Mouse";
            Add(m, Clicks + " [<num>]", a => Click(a[0], a[1]), "Click a numbered item, a grid cell, or wherever the pointer is");
            Add(m, Clicks + " <name>", a => ClickName(a[0], a[1]), "Click something by its name, such as \u201CClick Save\u201D");
            Add(m, "(move to|hover|move mouse to|move pointer to) <num>", a => With(a[1], p => MoveTo(p)), "Move the pointer without clicking");
            Add(m, "move [the] (mouse|pointer|cursor) (up|down|left|right) [<num> [pixels]]", a => Nudge(a[1], Text.Int(a[2], 50)), "Nudge the pointer");
            Add(m, "drag <num> to <num>", a => With(a[0], p => With(a[1], q => { Over.Hide(); BeforeClick(p); Mouse.Drag(p, q); After(); })), "Drag one numbered item onto another");
            Add(m, "click and hold [<num>]", a => With(a[0], p => { MoveTo(p); Mouse.Press(false); mouseHeld = true; }), "Hold the button down");
            Add(m, "(release mouse|release|drop|drop here)", a => { Mouse.Release(false); mouseHeld = false; After(); }, "Let go of the button");
            Add(m, "scroll (up|down|left|right) [<num> [times|pages]]", a => Scroll(a[0], Text.Int(a[1], 1)), "Scroll what is under the pointer");
            Add(m, "scroll to [the] (top|bottom)", a => Keys_.Tap(C, a[0] == "top" ? Keys_.Home : Keys_.End), "Jump to either end");
            Add(m, "zoom (in|out)", a => Keys_.Tap(C, (ushort)(a[0] == "in" ? 0xBB : 0xBD)), "Make the page larger or smaller");

            // ---- navigation
            string n = "Basic Navigation";
            Add(n, "open <app>", a => Open(a[0]), "Start an app. Finder, Safari and System Settings open the Windows equivalents");
            Add(n, "(switch to|show) <app>", a => SwitchTo(a[1]), "Bring an app to the front");
            Add(n, "quit <app>", a => Quit(a[0]), "Close an app");
            Key(n, "(quit|quit app|close window)", "Close the front window", A, 0x73);
            Key(n, "minimize window", "", W, Keys_.Down);
            Add(n, "(hide window|hide app)", a => Native.ShowWindow(Native.GetForegroundWindow(), 6), "Minimise the front window");
            Add(n, "(zoom window|maximize window|enter full screen|exit full screen)", a => { if (a[0].Contains("full")) Keys_.Tap(0x7A); else { var h = Native.GetForegroundWindow(); Native.ShowWindow(h, Native.IsZoomed(h) ? 9 : 3); } }, "Fill the screen, or go back");
            Add(n, "move window (left|right)", a => Keys_.Tap(W, a[0] == "left" ? Keys_.Left : Keys_.Right), "Snap to half of the screen");
            Key(n, "(open spotlight|show spotlight|open launchpad|show launchpad|open start menu)", "Windows Search, or Start", W);
            Key(n, "(show mission control|open mission control|show all windows)", "Task View", W, 9);
            Key(n, "show desktop", "", W, 'D');
            Key(n, "(show notification center|open notification center)", "", W, 'N');
            Key(n, "(show control center|open control center)", "Quick Settings", W, 'A');
            Key(n, "(switch window|next window|switch apps)", "Back to the previous app", A, 9);
            Key(n, "new window", "", C, 'N'); Key(n, "new tab", "", C, 'T'); Key(n, "close tab", "", C, 'W'); Key(n, "reopen tab", "", C, S, 'T');
            Key(n, "next tab", "", C, 9); Key(n, "previous tab", "", C, S, 9);
            Key(n, "go back", "", A, Keys_.Left); Key(n, "go forward", "", A, Keys_.Right);
            Key(n, "(refresh|reload) page", "", 0x74); Key(n, "(open location|address bar)", "", C, 'L');
            Key(n, "save document", "", C, 'S'); Key(n, "print document", "", C, 'P'); Key(n, "find in page", "", C, 'F');
            Key(n, "take screenshot", "", W, S, 'S');
            Add(n, "lock screen", a => Native.LockWorkStation(), "");
            Add(n, "(search for|search the web for) <text>", a => Process.Start("https://www.google.com/search?q=" + Uri.EscapeDataString(a[1])), "Search in your browser");
            Add(n, "turn (volume|the volume) (up|down)", a => Keys_.Times(4, (ushort)(a[1] == "up" ? 0xAF : 0xAE)), "");
            Key(n, "(mute sound|unmute sound)", "", 0xAD); Key(n, "(play|pause) (music|video)", "", 0xB3); Key(n, "next track", "", 0xB0); Key(n, "previous track", "", 0xB1);

            // ---- power. Anything that would lose work counts down first and can be cancelled.
            string pw = "Power"; const string pc = "(computer|pc|laptop|mac)";
            Add(pw, "(shut down|shutdown) [the|my] [computer|pc|laptop|mac]", a => Countdown("Shut down", "/s /t 0"), "Shuts down after 10 seconds. Say \u201CCancel\u201D to stop it");
            Add(pw, "(turn off|power off) [the|my] " + pc, a => Countdown("Shut down", "/s /t 0"), "The same");
            Add(pw, "(restart|reboot) [the|my] " + pc, a => Countdown("Restart", "/r /t 0"), "Restarts after 10 seconds");
            Add(pw, "(log out|sign out) of [the|my] (computer|pc|laptop|mac|windows)", a => Countdown("Sign out", "/l"), "Signs out after 10 seconds");
            Add(pw, "(sleep|suspend) [the|my] " + pc, a => PowerDo("sleep"), "Puts the computer to sleep straight away");
            Add(pw, "put [the|my] " + pc + " to sleep", a => PowerDo("sleep"), "The same");
            Add(pw, CancelPhrase, a => CancelPower(), "Stops a shut down, restart or sign out that is counting down");

            // ---- keyboard
            string k = "Keyboard";
            Add(k, "press <keys> [<num> times]", a => PressKeys(a[0], Text.Int(a[1], 1)), "Such as \u201CPress Command Shift T\u201D. Command means Ctrl, Option means Alt");
            Add(k, "hold (command|shift|option|control) key", a => { var x = KeyNames.Mods[a[0]]; Keys_.Down_(x); held.Add(x); }, "Keep a modifier down");
            Add(k, "release (command|shift|option|control|all) (key|keys)", a => ReleaseKeys(a[0] == "all" ? (ushort)0 : KeyNames.Mods[a[0]]), "Let it go");

            // ---- text
            string t = "Text Editing";
            Key(t, "select all", "", C, 'A'); Key(t, "copy that", "", C, 'C'); Key(t, "cut that", "", C, 'X'); Key(t, "paste that", "", C, 'V');
            Key(t, "undo that", "", C, 'Z'); Key(t, "redo that", "", C, 'Y');
            Key(t, "bold that", "", C, 'B'); Key(t, "italicize that", "", C, 'I'); Key(t, "underline that", "", C, 'U');
            Add(t, "delete that", a => DeleteThat(), "Delete the selection, or what you just dictated");
            Add(t, "select that", a => { if (lastDictated != "") Keys_.Times(lastDictated.Length, S, Keys_.Left); }, "Select what you just dictated");
            Add(t, "delete all", a => { Keys_.Tap(C, 'A'); Keys_.Tap(8); }, "");
            Add(t, "(capitalize|uppercase|lowercase) that", a => Recase(a[0]), "Change the selection, or what you just dictated");
            Add(t, "new line", a => Dictate("\n"), ""); Add(t, "new paragraph", a => Dictate("\n\n"), "");
            Add(t, "type <text>", a => Dictate(raw.Trim().Length > 5 ? raw.Trim().Substring(5) : a[0]), "Type this, even in Command mode");
            string sn = "Text Selection and Navigation";
            Add(sn, "(select|delete) (previous|next) [<num>] " + Units, a => { Span(a[3], a[1] == "next", Text.Int(a[2], 1), true); if (a[0] == "delete") Keys_.Tap(8); }, "");
            Add(sn, "(select|delete) (word|line|paragraph)", a => Whole(a[1], a[0] == "delete"), "The one the caret is in");
            Add(sn, "move (left|right|back|forward) [<num>] " + Units, a => Span(a[2], a[0] == "right" || a[0] == "forward", Text.Int(a[1], 1), false), "Move the caret");
            Add(sn, "move (up|down) [<num>] (line|lines|paragraph|paragraphs)", a => Span(a[2], a[0] == "down", Text.Int(a[1], 1), false), "");
            Add(sn, "(move to|go to) [the] (beginning|start|end) [of [the] (line|paragraph|document|text)]", a => Edge(a[1] == "end", a[2], false), "");
            Add(sn, "select to [the] (beginning|start|end) [of [the] (line|document|text)]", a => Edge(a[0] == "end", a[1], true), "");
            Add(sn, "select <text>", a => Phrase(a[0], null, false), "Select words already in the text");
            Add(sn, "delete <text>", a => Phrase(a[0], "", true), "");
            Add(sn, "replace <text> with <text>", a => Phrase(a[0], a[1], true), "Such as \u201CReplace cat with dog\u201D");
        }

        // ---------------------------------------------------------------- dispatch
        public bool Matches(string spoken) { string s = Text.Norm(spoken); return All.Any(c => c.Match(s) != null); }

        /// Run a spoken phrase. False when it is not a command, or not one that makes sense right now.
        public bool Try(string spoken, bool freeText = true)
        {
            string s = Text.Norm(spoken); if (s == "" || depth > 6) return false;
            depth++; raw = spoken; Missed = false;
            try
            {
                foreach (var c in All)
                {
                    if (!freeText && c.Slot == "text") continue;
                    var a = c.Match(s); if (a == null) continue;
                    if (c.Phrase == "<num>" && Over.Mode == View.None) return false;
                    if (c.Phrase == CancelPhrase && !PowerPending) continue;
                    if (c.Slot == "app" && FindApp(a[a.Length - 1]) == null) continue;
                    if (!Awake && !s.StartsWith("start listening") && !s.StartsWith("wake up")) return false;
                    if (Dry != null) { Dry(c, a); return true; }   // tests: say what would run, do nothing
                    if (!s.StartsWith("repeat that")) last = s;
                    if (opening != null) { opening.Dispose(); opening = null; }
                    lastTyped.Auto = false;
                    if (c.Cat != "Text Editing" && c.Cat != "Overlays") { if (!s.StartsWith("type")) lastDictated = ""; }
                    Say(char.ToUpper(s[0]) + s.Substring(1)); c.Run(a); Rescan();
                    return true;
                }
            }
            catch (Exception e) { Say(e.Message); return true; }
            finally { depth--; }
            return false;
        }

        static readonly Dictionary<string, string> soundsLike = new Dictionary<string, string> { {"to","2"},{"too","2"},{"for","4"},{"fore","4"},{"ate","8"},{"won","1"},{"tree","3"},{"free","3"},{"sex","6"},{"first","1"},{"second","2"},{"third","3"},{"fourth","4"},{"fifth","5"},{"sixth","6"},{"seventh","7"},{"eighth","8"},{"ninth","9"},{"tenth","10"},{"eleventh","11"},{"twelfth","12"},{"tan","10"} };
        static readonly string[] careful = { "quit", "close", "delete", "lock", "cut", "shut", "turn off", "power off", "restart", "reboot", "log", "sign", "sleep", "suspend", "put", "cancel" };

        /// A quick, harmless check that some words already form a whole command. Safe to call from another thread.
        public bool IsCommand(string spoken)
        {
            try
            {
                string t = Text.Trim(Text.Norm(spoken)); bool over = Over.Mode != View.None; if (over && soundsLike.ContainsKey(t)) return true;
                foreach (var c in All.ToArray())
                {
                    if (c.Slot == "text" || (c.Phrase == "<num>" && !over) || (c.Phrase == CancelPhrase && !PowerPending)) continue;
                    var a = c.Match(t); if (a == null) continue;
                    if (c.Slot == "app" && !AppNames.Contains(a[a.Length - 1])) continue;
                    if (c.Slot == "name" && !Latest.Any(x => x.Norm == a[a.Length - 1])) continue;
                    return true;
                }
            }
            catch (InvalidOperationException) { }
            return false;
        }

        /// Free speech from the neural engine: a command if it reads like one, allowing for small mishearings. False = ordinary words.
        public bool TryLoose(string spoken, bool inField)
        {
            string s = Text.Norm(spoken), t = Text.Trim(s); int words = s.Split((char)32).Length; string n;
            if (Over.Mode != View.None && soundsLike.TryGetValue(t, out n)) t = n;
            if (Over.Mode != View.None) t = System.Text.RegularExpressions.Regex.Replace(t, "^(number|item) (\\d+)$", "$2");
            // A near-perfect match for a fixed command beats a loose match on an app or item name.
            string best = null; double score = 0;
            if (words <= 6) foreach (var w in All.SelectMany(c => c.Wordings()).Where(w => w.Length > 6 && !careful.Any(w.StartsWith))) { double a = Text.Alike(t, w); if (a > score) { score = a; best = w; } }
            if (score >= 0.92 && Try(best)) return true;
            foreach (var c in new[] { spoken, t })
                if (Try(c)) return !(Missed && inField && words > 3);       // "select the best option for us" is a sentence, not a command
            return score > (inField ? 0.87 : 0.8) && Try(best);
        }
        public void Wake(bool on) { if (!on) { ReleaseKeys(0); if (mouseHeld) { Mouse.Release(false); mouseHeld = false; } HideOverlay(); } Awake = on; StateChanged(); }

        // ---------------------------------------------------------------- overlays
        public void Labels(View mode) { pick = null; Over.ShowTargets(mode, Latest); }
        /// Windows draws Start and Search above every ordinary app, so a grid would be hidden under them. Number their items instead.
        void Grid(bool window) { pick = null; if (Native.AboveApps(Native.GetForegroundWindow())) Labels(View.Numbers); else Over.ShowGrid(window); }
        void HideOverlay() { pick = null; Over.Clear(); }

        /// New scan results. The overlay stays up and follows the screen.
        public void Update(List<Target> t)
        {
            Latest = t;
            if (Over.Mode == View.Numbers || Over.Mode == View.Names) Over.ShowTargets(Over.Mode, t);
        }

        Point? Find(string num)
        {
            if (string.IsNullOrEmpty(num)) return Mouse.Pos;
            var list = pick ?? Over.Shown; int n = int.Parse(num); var t = list.FirstOrDefault(x => x.Num == n);
            return t == null ? (Point?)null : t.Center;
        }
        void With(string num, Action<Point> f) { var p = Find(num); if (p == null) Say("No item " + num); else f(p.Value); }

        void Number(int n)
        {
            if (Over.Mode == View.Pick)
            {
                var t = pick.FirstOrDefault(x => x.Num == n); if (t == null) { Say("No item " + n); return; }
                var act = pickAction; var back = resume; HideOverlay(); act(t.Center); if (back != View.None) Labels(back); return;
            }
            if (Over.Mode == View.Grid && !Over.GridIsFinal) { if (n >= 1 && n <= Over.Shown.Count) Over.Drill(n); else Say("No item " + n); return; }
            With(n.ToString(), p => DoClick("click", p));
        }

        void Click(string kind, string num)
        {
            if (num != "" && Over.Mode == View.None) { ClickName(kind, num); return; } // "Click five" on a calculator
            if (Over.Mode == View.Pick && num != "") { pickAction = p => DoClick(kind, p); Number(int.Parse(num)); return; }
            With(num, p => DoClick(kind, p));
        }

        View resume;
        void ClickName(string kind, string name)
        {
            if (kind == "press") { var k = KeyNames.Parse(name); if (k != null) { Keys_.Tap(k); return; } }
            var hits = Latest.Where(t => t.Norm == name).ToList();
            if (hits.Count == 0) hits = Latest.Where(t => (t.Norm + " ").StartsWith(name + " ")).ToList();
            if (hits.Count == 0) hits = Latest.Where(t => (" " + t.Norm + " ").Contains(" " + name + " ")).ToList();
            if (hits.Count == 0) { Missed = true; Say("Can\u2019t find \u201C" + name + "\u201D"); return; }
            if (hits.Count == 1) { DoClick(kind, hits[0].Center); return; }
            // Several share the name: number just those, as the Mac does.
            resume = Over.Mode == View.Numbers || Over.Mode == View.Names ? Over.Mode : View.None;
            pick = hits.Select((t, i) => new Target { Num = i + 1, R = t.R, Name = t.Name, Norm = t.Norm, Buried = t.Buried }).ToList();
            pickAction = p => DoClick(kind, p); Over.ShowTargets(View.Pick, pick); Say("Which one?");
        }

        void MoveTo(Point p) { BeforeClick(p); Mouse.Move(p); }
        void DoClick(string kind, Point p)
        {
            MoveTo(p); ushort mod = 0;
            if (kind == "command click") mod = Keys_.Ctrl; else if (kind == "shift click") mod = Keys_.Shift; else if (kind == "option click") mod = Keys_.Alt;
            if (mod != 0) Keys_.Down_(mod);
            Mouse.Click(kind.StartsWith("double") ? 2 : kind.StartsWith("triple") ? 3 : 1, kind == "right click" || kind == "control click");
            if (mod != 0) Keys_.Up_(mod);
            After();
        }
        void After() { if (Over.Mode == View.Grid) Over.ResetGrid(); Rescan(); }

        void Nudge(string d, int n) { var p = Mouse.Pos; Mouse.Move(new Point(p.X + (d == "right" ? n : d == "left" ? -n : 0), p.Y + (d == "down" ? n : d == "up" ? -n : 0))); }

        void Scroll(string d, int n)
        {
            // Aim at the front window when the pointer is parked somewhere else.
            Native.RECT r; var fg = Native.GetForegroundWindow(); var p = Mouse.Pos;
            if (Native.GetWindowRect(fg, out r) && !r.ToRect().Contains(p)) { var c = r.ToRect(); Mouse.Move(new Point(c.X + c.Width / 2, c.Y + c.Height / 2)); }
            n = Math.Min(n, 30) * 5;
            if (d == "up" || d == "down") Mouse.Wheel(d == "up" ? n : -n); else Mouse.HWheel(d == "right" ? n : -n);
        }

        // ---------------------------------------------------------------- apps
        string FindApp(string name)
        {
            string r; if (Apps.TryGetValue(name, out r)) return "shell:AppsFolder\\" + r;
            if (alias.TryGetValue(name, out r)) return r;
            var k = Apps.Keys.Where(x => x.StartsWith(name + " ")).OrderBy(x => x.Length).FirstOrDefault();
            return k == null ? null : "shell:AppsFolder\\" + Apps[k];
        }
        void Open(string name)
        {
            string f = FindApp(name);
            var before = new HashSet<IntPtr>(Native.AppWindows());
            if (f.StartsWith("shell:")) Process.Start("explorer.exe", "\"" + f + "\""); else Process.Start(f);
            BringForward(name, before);
        }
        /// Windows often opens things behind the current app when a background program asks. Wait for the window and raise it.
        void BringForward(string name, HashSet<IntPtr> before)
        {
            if (opening != null) opening.Dispose();
            int tries = 0; var t = opening = new System.Windows.Forms.Timer { Interval = 120 };
            t.Tick += delegate
            {
                var w = Native.AppWindows().FirstOrDefault(h => !before.Contains(h));
                if (w == IntPtr.Zero && ++tries < 25) return;
                t.Dispose(); if (opening == t) opening = null;
                if (w == IntPtr.Zero) w = WindowsOf(name).FirstOrDefault();   // it was already running
                if (w != IntPtr.Zero && Native.GetForegroundWindow() != w) Native.Activate(w);
                Rescan();
            };
            t.Start();
        }
        static List<IntPtr> WindowsOf(string name)
        {
            if (name == "finder") name = "file explorer";
            return Native.AppWindows().Where(h =>
            {
                string s = " " + Text.Norm(Native.Title(h)) + " "; if (s.EndsWith(" " + name + " ")) return true;
                try { using (var p = Process.GetProcessById((int)Native.Pid(h))) { if (Text.Norm(p.ProcessName) == name.Replace(" ", "") || Text.Norm(p.ProcessName) == name) return true; return Text.Norm(p.MainModule.FileVersionInfo.FileDescription ?? "") == name; } } catch { return false; }
            }).ToList();
        }
        void SwitchTo(string name) { var w = WindowsOf(name); if (w.Count > 0) Native.Activate(w[0]); else Open(name); }
        void Quit(string name) { var w = WindowsOf(name); if (w.Count == 0) Say(name + " isn\u2019t open"); foreach (var h in w) Native.PostMessage(h, 0x10, IntPtr.Zero, IntPtr.Zero); }

        // ---------------------------------------------------------------- power
        const string CancelPhrase = "(cancel|cancel that|cancel shut down|cancel shutdown|cancel restart|cancel sign out|never mind)";
        System.Windows.Forms.Timer power;
        public bool PowerPending { get { return power != null; } }
        void Countdown(string what, string args)
        {
            if (power != null) power.Dispose();
            int left = 10; var t = power = new System.Windows.Forms.Timer { Interval = 1000 };
            Action show = () => (Alert ?? Say)(what + " in " + left + " \u2013 say \u201CCancel\u201D"); show();
            t.Tick += delegate { if (--left > 0) { show(); return; } t.Dispose(); power = null; Say(what); PowerDo(args); };
            t.Start();
        }
        public void CancelPower() { if (power == null) return; power.Dispose(); power = null; Say("Cancelled"); }
        /// No force flag: an app with unsaved work can still hold things up and ask.
        static void PowerNow(string args)
        {
            if (args != "sleep") { Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args) { CreateNoWindow = true, UseShellExecute = false }); return; }
            // PCs with Modern Standby refuse the classic call; they sleep when the screen is turned off.
            if (!Application.SetSuspendState(PowerState.Suspend, false, false)) Native.PostMessage(Native.FindWindow("Shell_TrayWnd", null), 0x112, (IntPtr)0xF170, (IntPtr)2);
        }

        // ---------------------------------------------------------------- keyboard and text
        void PressKeys(string s, int n)
        {
            var k = KeyNames.Parse(s); if (k != null) Keys_.Times(n, k); else ClickName("click", s); // "Press OK" means the button
        }
        void ReleaseKeys(ushort one) { foreach (var x in held.Where(h => one == 0 || h == one).ToList()) { Keys_.Up_(x); held.Remove(x); } }

        static void Span(string unit, bool fwd, int n, bool select)
        {
            var k = new List<ushort>(); bool vertical = unit.StartsWith("line") || unit.StartsWith("para");
            if (unit.StartsWith("word") || unit.StartsWith("para")) k.Add(Keys_.Ctrl);
            if (select) k.Add(Keys_.Shift);
            k.Add(vertical ? (fwd ? Keys_.Down : Keys_.Up) : (fwd ? Keys_.Right : Keys_.Left)); Keys_.Times(n, k.ToArray());
        }
        static void Whole(string unit, bool del)
        {
            if (unit == "word") { Keys_.Tap(Keys_.Right); Keys_.Tap(Keys_.Ctrl, Keys_.Left); Keys_.Tap(Keys_.Ctrl, Keys_.Shift, Keys_.Right); }
            else if (unit == "line") { Keys_.Tap(Keys_.Home); Keys_.Tap(Keys_.Shift, Keys_.End); }
            else { Keys_.Tap(Keys_.Right); Keys_.Tap(Keys_.Ctrl, Keys_.Up); Keys_.Tap(Keys_.Ctrl, Keys_.Shift, Keys_.Down); }
            if (del) Keys_.Tap(8);
        }
        static void Edge(bool end, string of, bool select)
        {
            var k = new List<ushort>(); bool para = of == "paragraph";
            if (of != "line") k.Add(Keys_.Ctrl); if (select) k.Add(Keys_.Shift);
            k.Add(para ? (end ? Keys_.Down : Keys_.Up) : end ? Keys_.End : Keys_.Home); Keys_.Tap(k.ToArray());
        }
        void Phrase(string what, string with, bool replace)
        {
            if (!Scanner.SelectPhrase(what)) { Missed = true; Say("Can\u2019t find \u201C" + what + "\u201D"); return; }
            if (!replace) return;
            if (with == "") Keys_.Tap(8); else Keys_.Type(with);
        }
        void DeleteThat()
        {
            if (lastDictated != "" && Native.GetForegroundWindow() == dictWindow) { Keys_.Times(lastDictated.Length, 8); lastDictated = ""; }
            else Keys_.Tap(8);
        }
        void Recase(string how)
        {
            if (lastDictated != "") Keys_.Times(lastDictated.Length, Keys_.Shift, Keys_.Left);
            IDataObject old = null; try { old = Clipboard.GetDataObject(); } catch { }
            string keep = null; try { keep = Clipboard.ContainsText() ? Clipboard.GetText() : null; Clipboard.Clear(); } catch { }
            Keys_.Tap(Keys_.Ctrl, 'C'); string s = "";
            for (int i = 0; i < 15 && s == ""; i++) { Thread.Sleep(20); try { s = Clipboard.GetText(); } catch { } }
            if (s != "") Keys_.Type(how == "uppercase" ? s.ToUpper() : how == "lowercase" ? s.ToLower() : CultureInfo.CurrentCulture.TextInfo.ToTitleCase(s));
            try { if (keep != null) Clipboard.SetText(keep); else Clipboard.Clear(); } catch { }
            lastDictated = "";
        }

        /// Type dictated words, spacing and capitalising to follow on from the last ones. Spoken punctuation becomes symbols.
        public void Dictate(string text)
        {
            var t = Punctuation.Compose(text); string s = t.S; if (s == "") return;
            var fg = Native.GetForegroundWindow();
            if (lastDictated != "" && fg == dictWindow && s[0] != '\n')
            {
                if (t.Mark && t.Left && lastTyped.Auto && Untouched()) Keys_.Tap(8);   // "Hello." then "question mark": replace the guessed full stop
                char e = lastDictated[lastDictated.Length - 1]; bool I = s[0] == 'I' && (s.Length == 1 || !char.IsLetter(s[1]));
                if (char.IsLetter(s[0]) && !I) s = (lastTyped.Cap ? char.ToUpper(s[0]) : char.ToLower(s[0])) + s.Substring(1);
                if (!char.IsWhiteSpace(e) && !lastTyped.Right && !t.Left) s = " " + s;
            }
            Keys_.Type(s); lastDictated = s; lastTyped = t; dictWindow = fg; typedAt = Environment.TickCount;
        }
        /// Nothing typed or clicked by hand since the last dictation, so the caret is still where we left it.
        bool Untouched() { var li = new Native.LASTINPUT { size = 8 }; Native.GetLastInputInfo(ref li); return (int)li.time - typedAt < 300; }
        public void Spell(string norm) { Keys_.Type(SpellOut(norm)); lastDictated = ""; }
        public static string SpellOut(string norm)
        {
            string r = ""; bool cap = false; var w = norm.Split(' ');
            for (int i = 0; i < w.Length; i++)
            {
                string t = w[i]; if (t == "x" && i + 1 < w.Length && w[i + 1] == "ray") i++;
                if (t == "cap" || t == "capital") { cap = true; continue; }
                if (t == "space") { r += " "; continue; }
                char c = t[0]; r += cap ? char.ToUpper(c) : c; cap = false;
            }
            return r;
        }

        // ---------------------------------------------------------------- custom commands
        /// Lines like:  good morning = open outlook; open slack
        public void LoadCustom(string file)
        {
            All.RemoveAll(c => c.Cat == "Custom"); int at = 0;
            if (!File.Exists(file)) return;
            foreach (var raw in File.ReadAllLines(file))
            {
                string line = raw.Trim(); int eq = line.IndexOf('='); if (line.StartsWith("#") || eq < 1) continue;
                string say = Text.Norm(line.Substring(0, eq)), act = line.Substring(eq + 1).Trim(); if (say == "" || act == "") continue;
                All.Insert(at++, new Cmd("Custom", say, a => RunCustom(act), act));
            }
        }
        void RunCustom(string act)
        {
            foreach (var part in act.Split(';').Select(x => x.Trim()).Where(x => x != ""))
            {
                if (part.StartsWith("type ", StringComparison.OrdinalIgnoreCase)) { Keys_.Type(part.Substring(5).Replace("\\n", "\n")); continue; }
                string arg = part.StartsWith("open ", StringComparison.OrdinalIgnoreCase) ? part.Substring(5).Trim().Trim('"') : "";
                if (arg.Contains("://") || arg.Contains("\\")) { Process.Start(Environment.ExpandEnvironmentVariables(arg)); continue; }
                if (!Try(part)) { Say("Can\u2019t do \u201C" + part + "\u201D"); return; }
                Thread.Sleep(120);
            }
        }
    }
}
