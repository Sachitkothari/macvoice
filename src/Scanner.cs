using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using UIA;

namespace MacVoice
{
    sealed class Target { public int Num, Type; public bool Buried /* in a window drawn above our labels */; public Rectangle R; public string Name, Norm; public Point Center { get { return new Point(R.X + R.Width / 2, R.Y + R.Height / 2); } } }

    /// Finds the clickable things on screen. Runs on its own low-duty thread and never blocks the UI.
    sealed class Scanner
    {
        public event Action<List<Target>> Scanned;          // raised on the scanner thread
        public volatile bool Live;                           // overlay is up: keep watching
        public volatile bool Paused;                         // asleep: do nothing
        public IntPtr BarHandle;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        IUIAutomation uia; IUIAutomationCondition cond; IUIAutomationCacheRequest cache;

        static readonly int[] types = {
            50000 /*button*/, 50002 /*checkbox*/, 50003 /*combo*/, 50004 /*edit*/, 50005 /*link*/, 50007 /*listitem*/, 50011 /*menuitem*/,
            50013 /*radio*/, 50015 /*slider*/, 50016 /*spinner*/, 50019 /*tab*/, 50024 /*treeitem*/, 50029 /*dataitem*/, 50031 /*split*/, 50035 /*headeritem*/ };

        public void Start() { var t = new Thread(Loop) { IsBackground = true, Priority = ThreadPriority.BelowNormal }; t.SetApartmentState(ApartmentState.MTA); t.Start(); }
        public void Kick() { wake.Set(); }

        void Init()
        {
            uia = (IUIAutomation)new CUIAutomation8();
            try { var u2 = (IUIAutomation2)uia; u2.ConnectionTimeout = 1500; u2.TransactionTimeout = 2500; u2.AutoSetFocus = 0; } catch { }
            var ors = types.Select(t => uia.CreatePropertyCondition(30003, t)).ToList();
            ors.Add(uia.CreatePropertyCondition(30031, true));   // anything invokable
            ors.Add(uia.CreatePropertyCondition(30041, true));   // anything toggleable
            var any = uia.CreateOrConditionFromArray(ors.ToArray());
            cond = uia.CreateAndConditionFromArray(new[] { any, uia.CreatePropertyCondition(30022, false), uia.CreatePropertyCondition(30010, true) });
            cache = uia.CreateCacheRequest();
            cache.AddProperty(30001); cache.AddProperty(30003); cache.AddProperty(30005);
            cache.AutomationElementMode = AutomationElementMode.AutomationElementMode_None;
        }

        void Loop()
        {
            Init();
            string last = null; int lastTick = 0;
            while (true)
            {
                bool kicked = wake.WaitOne(Live ? 450 : 700);
                if (Paused) { last = null; continue; }
                IntPtr fg = Native.GetForegroundWindow();
                string key = fg + Native.Title(fg);
                if (!Live && !kicked && key == last)
                {
                    // Idle: only look again if the person has done something since, and not often.
                    var li = new Native.LASTINPUT { size = 8 }; Native.GetLastInputInfo(ref li);
                    if ((int)li.time - lastTick < 0 || Environment.TickCount - lastTick < 2500) continue;
                }
                last = key; lastTick = Environment.TickCount;
                try { var r = Scan(); if (Scanned != null) Scanned(r); } catch { }
            }
        }

        static List<IntPtr> Roots()
        {
            var fg = Native.GetForegroundWindow(); uint pid = Native.Pid(fg);
            var l = new List<IntPtr>(); int me = System.Diagnostics.Process.GetCurrentProcess().Id;
            Native.EnumWindows(delegate(IntPtr h, IntPtr x)
            {
                if (!Native.IsWindowVisible(h) || Native.Cloaked(h)) return true;
                string c = Native.Class(h);
                bool bar = c == "Shell_TrayWnd" || c == "Shell_SecondaryTrayWnd";
                bool pop = c == "#32768" || c == "Xaml_WindowedPopupClass" || (Native.Pid(h) == pid && h != fg && Native.GetWindow(h, 4) != IntPtr.Zero);
                if (h == fg || bar || (pop && !(Native.Pid(h) == me && (Native.GetWindowLong(h, Native.GWL_EXSTYLE) & Native.WS_EX_LAYERED) != 0))) l.Add(h);
                return true;
            }, IntPtr.Zero);
            if (fg != IntPtr.Zero && !l.Contains(fg)) l.Insert(0, fg);
            // With Start open the focus is in a separate Search window, and its menus (Power) are windows too. EnumWindows lists none of them.
            foreach (var cls in new[] { "Xaml_WindowedPopupClass", "Windows.UI.Core.CoreWindow" })
            for (IntPtr c = IntPtr.Zero; (c = Native.FindWindowEx(IntPtr.Zero, c, cls, null)) != IntPtr.Zero; )
                if (!l.Contains(c) && Native.IsWindowVisible(c) && !Native.Cloaked(c) && Native.AboveApps(c)) l.Add(c);
            return l;
        }

        List<Target> Scan()
        {
            var res = new List<Target>(); var roots = Roots();
            foreach (var h in roots)
            {
                Native.RECT wr; if (!Native.GetWindowRect(h, out wr)) continue;
                var win = wr.ToRect(); bool buried = Native.AboveApps(h); var part = new List<Target>();
                IUIAutomationElementArray a;
                try { a = uia.ElementFromHandle(h).FindAllBuildCache(TreeScope.TreeScope_Descendants, cond, cache); } catch { continue; }
                if (a == null) continue;
                int n = Math.Min(a.Length, 1500);
                for (int i = 0; i < n; i++)
                {
                    try
                    {
                        var e = a.GetElement(i); var b = e.CachedBoundingRectangle;
                        var r = Rectangle.Intersect(Rectangle.FromLTRB(b.left, b.top, b.right, b.bottom), win);
                        if (r.Width < 5 || r.Height < 5) continue;
                        if (r.Width > win.Width * 0.95 && r.Height > win.Height * 0.8) continue; // a whole-window container
                        string name = e.CachedName ?? "";
                        part.Add(new Target { R = r, Buried = buried, Type = e.CachedControlType, Name = name, Norm = Text.Label(name) });
                    }
                    catch { }
                }
                part = Tidy(part.Where(x => Reachable(x, h)).ToList()); foreach (var t in part) if (!Dup(res, t)) res.Add(t);
                if (res.Count >= 900) break;
            }
            // Reading order: rows top to bottom, then left to right.
            res = res.OrderBy(t => t.Center.Y / 24).ThenBy(t => t.R.X).Take(900).ToList();
            for (int i = 0; i < res.Count; i++) res[i].Num = i + 1;
            return res;
        }

        bool Reachable(Target t, IntPtr root)
        {
            var c = t.Center; var h = Native.GetAncestor(Native.WindowFromPoint(new Native.POINT(c.X, c.Y)), 2);
            return h != IntPtr.Zero && (h == root || h == BarHandle);
        }

        // Web-style apps wrap each item in layers of clickable containers. Keep one tag per thing a person would see.
        static List<Target> Tidy(List<Target> l)
        {
            var drop = new HashSet<Target>();
            foreach (var o in l)
            {
                if (drop.Contains(o)) continue;
                foreach (var i in l)
                {
                    if (i == o || drop.Contains(i) || !o.R.Contains(i.R) || (o.R == i.R && o.Norm == "" && i.Norm == "")) continue;
                    if (o.Norm == "" && o.Type != 50004) { drop.Add(o); break; }                     // a nameless wrapper
                    bool sameName = i.Norm == "" || i.Norm == o.Norm, sameRow = i.R.Height >= o.R.Height * 0.55, sameStart = i.R.X - o.R.X < o.R.Height * 1.6 && i.R.Width >= o.R.Width * 0.3;
                    if (sameRow && (sameName && i.Norm != "" || sameStart && i.Type != 50000 && i.Type != 50002)) drop.Add(i); // the label inside a row
                }
            }
            return l.Where(x => !drop.Contains(x)).ToList();
        }

        // The same thing is often exposed twice (a list item and the link that fills it).
        static bool Dup(List<Target> l, Target t)
        {
            foreach (var o in l)
            {
                if (Math.Abs(o.Center.X - t.Center.X) > 8 || Math.Abs(o.Center.Y - t.Center.Y) > 8) continue;
                var x = Rectangle.Intersect(o.R, t.R); double small = Math.Min(o.R.Width * (double)o.R.Height, t.R.Width * (double)t.R.Height);
                if (x.Width * (double)x.Height >= small * 0.7) { if (o.Norm == "" && t.Norm != "") { o.Name = t.Name; o.Norm = t.Norm; } return true; }
            }
            return false;
        }

        // ---- one-off questions about the focused text field, run off the UI thread with a deadline ----
        static T Ask<T>(Func<IUIAutomation, T> f, T dflt)
        {
            T r = dflt; var done = new ManualResetEvent(false);
            ThreadPool.QueueUserWorkItem(delegate { try { r = f((IUIAutomation)new CUIAutomation8()); } catch { } done.Set(); });
            return done.WaitOne(900) ? r : dflt;
        }

        public static bool FocusIsEditable()
        {
            string cls = Native.Class(Native.GetForegroundWindow());
            if (cls == "ConsoleWindowClass" || cls == "CASCADIA_HOSTING_WINDOW_CLASS" || cls == "mintty") return true;
            var gi = new Native.GUITHREAD { size = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.GUITHREAD)) };
            if (Native.GetGUIThreadInfo(Native.ForegroundThread(), ref gi) && gi.caret != IntPtr.Zero) return true; // a blinking text cursor
            return Ask(delegate(IUIAutomation u)
            {
                var e = u.GetFocusedElement(); if (e == null) return false;
                int t = e.CurrentControlType; bool text = t == 50004 || t == 50030 || t == 50003;
                object v = e.GetCurrentPattern(10002);
                if (v != null) return ((IUIAutomationValuePattern)v).CurrentIsReadOnly == 0 && (text || e.GetCurrentPattern(10014) != null);
                return text && t != 50003;
            }, false);
        }

        /// Select the closest occurrence of a phrase before the caret (or anywhere) in the focused text.
        public static bool SelectPhrase(string phrase)
        {
            return Ask(delegate(IUIAutomation u)
            {
                var p = u.GetFocusedElement().GetCurrentPattern(10014) as IUIAutomationTextPattern; if (p == null) return false;
                IUIAutomationTextRange hit = null;
                var sel = p.GetSelection();
                if (sel != null && sel.Length > 0)
                {
                    var before = p.DocumentRange.Clone();
                    before.MoveEndpointByRange(TextPatternRangeEndpoint.TextPatternRangeEndpoint_End, sel.GetElement(0), TextPatternRangeEndpoint.TextPatternRangeEndpoint_End);
                    hit = before.FindText(phrase, 1, 1);
                }
                if (hit == null) hit = p.DocumentRange.FindText(phrase, 0, 1);
                if (hit == null) return false;
                hit.Select(); return true;
            }, false);
        }
    }
}
