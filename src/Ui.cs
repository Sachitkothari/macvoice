using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MacVoice
{
    /// A borderless always-on-top window with per-pixel transparency that never takes focus.
    class Layered : Form
    {
        readonly int extra;
        public Layered(int extraStyle) { extra = extraStyle; FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual; AutoScaleMode = AutoScaleMode.None; }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { var c = base.CreateParams; c.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST | extra; return c; }
        }
        public void Raise() { Native.SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13); }
        public void Blit(Bitmap bmp, Point at)
        {
            IntPtr sdc = Native.GetDC(IntPtr.Zero), mdc = Native.CreateCompatibleDC(sdc), hb = bmp.GetHbitmap(Color.FromArgb(0)), old = Native.SelectObject(mdc, hb);
            try
            {
                var p = new Native.POINT(at.X, at.Y); var s = new Native.SIZE(bmp.Width, bmp.Height); var z = new Native.POINT(0, 0);
                var b = new Native.BLEND { Alpha = 255, Format = 1 };
                Native.UpdateLayeredWindow(Handle, sdc, ref p, ref s, mdc, ref z, 0, ref b, 2);
            }
            finally { Native.SelectObject(mdc, old); Native.DeleteObject(hb); Native.DeleteDC(mdc); Native.ReleaseDC(IntPtr.Zero, sdc); }
        }
        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90); p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
    }

    enum View { None, Numbers, Names, Grid, Pick }

    /// The number / name labels and the grid.
    sealed class Overlay : Layered
    {
        public View Mode = View.None;
        public new List<Target> Shown = new List<Target>();
        Rectangle region, home; bool windowGrid; string sig = "";
        float scale = 1, vw, vh;

        public Overlay() : base(Native.WS_EX_TRANSPARENT) { }

        static float ScaleNow() { uint d = Native.GetDpiForWindow(Native.GetForegroundWindow()); return (d == 0 ? Native.GetDpiForSystem() : d) / 96f; }

        public void Clear() { Mode = View.None; Shown = new List<Target>(); sig = ""; Hide(); }

        // ---------------- numbers and names ----------------
        public void ShowTargets(View mode, List<Target> t)
        {
            scale = ScaleNow();
            string s = mode + "|" + string.Join(";", t.Select(x => x.R.ToString() + (mode == View.Names || x.Buried ? x.Name : "")));
            Mode = mode; Shown = t;
            if (s == sig && Visible) { Raise(); return; }   // nothing moved: no flicker, no work
            sig = s; Draw(DrawLabels);
        }

        void DrawLabels(Graphics g, Point o)
        {
            var used = new List<RectangleF>(); var buried = Shown.Where(t => t.Buried).ToList(); if (buried.Count > 0) DrawList(g, o, buried);
            using (var f = new Font("Segoe UI", 11.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var bg = new SolidBrush(Color.FromArgb(235, 44, 44, 46))) using (var edge = new Pen(Color.FromArgb(150, 255, 255, 255), 1))
            foreach (var t in Shown.Where(t => !t.Buried))
            {
                string s = t.Num.ToString();
                if (Mode == View.Names && t.Norm != "")
                {
                    s = string.Join(" ", System.Text.RegularExpressions.Regex.Replace(t.Name, @"\s*\((Ctrl|Alt|Shift|F\d|Del|Win).*?\)+", "").Trim().Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries).Take(4));
                    if (s.Length > 24) s = s.Substring(0, 23) + "\u2026";
                }
                var m = g.MeasureString(s, f, 1000, StringFormat.GenericTypographic);
                float w = Math.Max(m.Width + 9 * scale, 16 * scale), h = m.Height + 2 * scale, tip = 4 * scale;
                // Mac style tag: sits just above the item with a small pointer down to it.
                float x = t.R.X - o.X + Math.Min(t.R.Width / 2f, 14 * scale) - w / 2, y = t.R.Y - o.Y - h * 0.55f;
                x = Math.Max(1, Math.Min(x, vw - w - 1)); y = Math.Max(1, Math.Min(y, vh - h - tip - 1));
                var r = new RectangleF(x, y, w, h);
                if (Mode == View.Names && s != t.Num.ToString() && used.Any(u => u.IntersectsWith(r)))
                {
                    // No room for the name here: show the number, which can be said just as well.
                    s = t.Num.ToString(); m = g.MeasureString(s, f, 1000, StringFormat.GenericTypographic); w = Math.Max(m.Width + 9 * scale, 16 * scale);
                    r = new RectangleF(Math.Max(1, Math.Min(t.R.X - o.X + Math.Min(t.R.Width / 2f, 14 * scale) - w / 2, vw - w - 1)), y, w, h); x = r.X;
                }
                for (int k = 0; k < 6; k++) { var hit = used.FirstOrDefault(u => u.IntersectsWith(r)); if (hit.IsEmpty) break; r.X = hit.Right + 1; }
                if (r.Right > vw) r.X = x;
                used.Add(r);
                using (var p = Round(r, 4 * scale)) { g.FillPath(bg, p); g.DrawPath(edge, p); }
                float cx = r.X + r.Width / 2;
                g.FillPolygon(bg, new[] { new PointF(cx - tip, r.Bottom), new PointF(cx + tip, r.Bottom), new PointF(cx, r.Bottom + tip) });
                g.DrawString(s, f, Brushes.White, r.X + (w - m.Width) / 2, r.Y + (h - m.Height) / 2, StringFormat.GenericTypographic);
            }
        }

        /// Items we cannot draw on top of (the Start menu) are listed beside it instead.
        void DrawList(Graphics g, Point o, List<Target> items)
        {
            var box = items.Select(t => t.R).Aggregate(Rectangle.Union); var wa = Screen.FromRectangle(box).WorkingArea; float gap = 28 * scale;
            float right = wa.Right - box.Right - gap * 1.5f, left = box.Left - wa.Left - gap * 1.5f, room = Math.Max(left, right); if (room < 60 * scale) return;
            int cols = Math.Max(1, (int)(room / (150 * scale))); float top = 50 * scale, high = wa.Height - top - 10 * scale;
            float row = 21 * scale; int need = (int)Math.Ceiling(items.Count / (double)cols); row = Math.Max(11 * scale, Math.Min(row, high / need)); int rows = Math.Max(1, (int)(high / row));
            cols = Math.Min(cols, (items.Count + rows - 1) / rows); float w = Math.Min(230 * scale, room / cols), num = 30 * scale;
            float x0 = (right >= left ? box.Right + gap : box.Left - gap - w * cols) - o.X, y0 = wa.Top + top - o.Y;
            using (var f = new Font("Segoe UI", row * 0.6f, FontStyle.Regular, GraphicsUnit.Pixel)) using (var b = new Font(f, FontStyle.Bold))
            using (var bg = new SolidBrush(Color.FromArgb(240, 30, 30, 32))) using (var blue = new SolidBrush(Color.FromArgb(100, 180, 255)))
            using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center })
            {
                using (var p = Round(new RectangleF(x0 - 6 * scale, y0 - 6 * scale, w * cols + 12 * scale, Math.Min(rows, items.Count) * row + 12 * scale), 8 * scale)) g.FillPath(bg, p);
                for (int i = 0; i < items.Count && i < rows * cols; i++)
                {
                    float x = x0 + i / rows * w, y = y0 + i % rows * row;
                    g.DrawString(items[i].Num.ToString(), b, blue, new RectangleF(x, y, num, row), sf);
                    g.DrawString(items[i].Name == "" ? "(unnamed)" : items[i].Name, f, Brushes.White, new RectangleF(x + num, y, w - num, row), sf);
                }
            }
        }

        // ---------------- grid ----------------
        public void ShowGrid(bool window)
        {
            windowGrid = window; scale = ScaleNow(); var fg = Native.GetForegroundWindow();
            home = fg == IntPtr.Zero ? Screen.PrimaryScreen.Bounds : Screen.FromHandle(fg).Bounds;
            Native.RECT r; if (window && Native.GetWindowRect(fg, out r)) { var x = Rectangle.Intersect(r.ToRect(), home); if (x.Width > 60 && x.Height > 60) home = x; }
            SetRegion(home, true);
        }
        public void ResetGrid() { if (Mode == View.Grid) ShowGrid(windowGrid); }
        void SetRegion(Rectangle r, bool top)
        {
            region = r; float cell = 110 * scale;
            int cols = top ? Math.Max(3, Math.Min(12, (int)(r.Width / cell))) : 3, rows = top ? Math.Max(3, Math.Min(8, (int)(r.Height / (cell * 0.8f)))) : 3;
            var l = new List<Target>();
            for (int y = 0; y < rows; y++) for (int x = 0; x < cols; x++)
                l.Add(new Target { Num = l.Count + 1, Name = "", Norm = "", R = Rectangle.FromLTRB(r.X + r.Width * x / cols, r.Y + r.Height * y / rows, r.X + r.Width * (x + 1) / cols, r.Y + r.Height * (y + 1) / rows) });
            Mode = View.Grid; Shown = l; sig = ""; Draw(DrawGrid);
        }
        /// Too small to divide again: saying a number now clicks.
        public bool GridIsFinal { get { return Shown.Count > 0 && Shown[0].R.Width < 46 * scale; } }
        public void Drill(int n) { SetRegion(Shown[n - 1].R, false); }

        void DrawGrid(Graphics g, Point o)
        {
            bool fin = GridIsFinal; float fs = Math.Max(8, Math.Min(15 * scale, Shown[0].R.Height * 0.55f));
            using (var dim = new SolidBrush(Color.FromArgb(60, 0, 0, 0))) using (var dark = new Pen(Color.FromArgb(150, 0, 0, 0), 3)) using (var light = new Pen(Color.FromArgb(230, 255, 255, 255), 1))
            using (var bg = new SolidBrush(Color.FromArgb(215, 44, 44, 46))) using (var f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel))
            {
                if (region != home)
                {
                    g.SetClip(new Rectangle(region.X - o.X, region.Y - o.Y, region.Width, region.Height), CombineMode.Exclude);
                    g.FillRectangle(dim, home.X - o.X, home.Y - o.Y, home.Width, home.Height); g.ResetClip();
                }
                foreach (var pen in new[] { dark, light }) foreach (var t in Shown) g.DrawRectangle(pen, t.R.X - o.X, t.R.Y - o.Y, t.R.Width - 1, t.R.Height - 1);
                foreach (var t in Shown)
                {
                    string s = t.Num.ToString(); var m = g.MeasureString(s, f, 1000, StringFormat.GenericTypographic);
                    float cx = t.Center.X - o.X, cy = t.Center.Y - o.Y, w = m.Width + 10 * scale, h = m.Height + 2 * scale;
                    if (!fin) using (var p = Round(new RectangleF(cx - w / 2, cy - h / 2, w, h), 5 * scale)) g.FillPath(bg, p);
                    else g.DrawString(s, f, Brushes.Black, cx - m.Width / 2 + 1, cy - m.Height / 2 + 1, StringFormat.GenericTypographic);
                    g.DrawString(s, f, Brushes.White, cx - m.Width / 2, cy - m.Height / 2, StringFormat.GenericTypographic);
                }
            }
        }

        void Draw(Action<Graphics, Point> paint)
        {
            var v = SystemInformation.VirtualScreen; vw = v.Width; vh = v.Height;
            if (!Visible) Show();
            using (var b = new Bitmap(v.Width, v.Height, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(b)) { g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit; paint(g, v.Location); }
                Blit(b, v.Location);
            }
            Raise();
        }
    }

    /// The small status bar at the top of the screen.
    sealed class Bar : Layered
    {
        public event Action ToggleRequested, MenuRequested; public event Action<Point> Moved;
        public Action<string> RemoteCommand; public Func<string, bool> RemoteTest;
        string state = "Starting\u2026", heard = ""; bool awake = true, mic = true, good = true, dragged; float level; Point? down; Point start, pos;
        readonly Timer fade = new Timer { Interval = 3500 };
        readonly float s = Native.GetDpiForSystem() / 96f;

        public Bar(Point? at) : base(0)
        {
            Text = "MacVoiceBar"; var a = Screen.PrimaryScreen.WorkingArea; Size = new Size((int)(250 * s), (int)(38 * s));
            var home = new Point(a.X + (a.Width - Width) / 2, a.Y + (int)(4 * s)); pos = at ?? home;
            if (!Screen.AllScreens.Any(x => x.WorkingArea.Contains(pos.X + Width / 2, pos.Y + Height / 2))) pos = home;
            fade.Tick += delegate { fade.Stop(); heard = ""; Redraw(); };
        }
        public Rectangle Area { get { return new Rectangle(pos, Size); } }
        public void Set(bool awake_, bool mic_, string state_) { awake = awake_; mic = mic_; state = state_; if (!awake) level = 0; Redraw(); }
        public void Heard(string t, bool ok) { heard = t; good = ok; fade.Stop(); fade.Start(); Redraw(); }
        public void Level(int v) { float n = awake ? Math.Min(1, v / 60f) : 0; if (Math.Abs(n - level) < 0.08f && !(n == 0 && level > 0)) return; level = n; if (Visible) Redraw(); }
        protected override void OnShown(EventArgs e) { base.OnShown(e); Redraw(); Raise(); }
        public void ClickThrough(bool on)
        {
            int x = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
            Native.SetWindowLong(Handle, Native.GWL_EXSTYLE, on ? x | Native.WS_EX_TRANSPARENT : x & ~Native.WS_EX_TRANSPARENT);
        }

        void Redraw()
        {
            if (!IsHandleCreated) return;
            using (var b = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb))
            {
                using (var g = Graphics.FromImage(b))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    float h = Height, w = Width;
                    using (var p = Round(new RectangleF(0.5f, 0.5f, w - 1.5f, h - 1.5f), h / 2)) using (var bg = new SolidBrush(Color.FromArgb(238, 30, 30, 32))) using (var e = new Pen(Color.FromArgb(70, 255, 255, 255))) { g.FillPath(bg, p); g.DrawPath(e, p); }
                    Color c = !mic ? Color.FromArgb(255, 69, 58) : awake ? Color.FromArgb(10, 132, 255) : Color.FromArgb(110, 110, 115);
                    float d = h - 12 * s, cx = h / 2, cy = h / 2;
                    if (level > 0) using (var halo = new SolidBrush(Color.FromArgb(90, c))) { float hd = d + 9 * s * level; g.FillEllipse(halo, cx - hd / 2, cy - hd / 2, hd, hd); }
                    using (var mb = new SolidBrush(c)) g.FillEllipse(mb, cx - d / 2, cy - d / 2, d, d);
                    Mic(g, cx, cy, s, awake && mic);
                    bool showHeard = heard != "";
                    using (var f = new Font("Segoe UI", 13 * s, showHeard && good ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel))
                    using (var tb = new SolidBrush((showHeard && !good) || !awake ? Color.FromArgb(165, 165, 170) : Color.White))
                    using (var sf = new StringFormat(StringFormatFlags.NoWrap) { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center })
                        g.DrawString(showHeard ? heard : state, f, tb, new RectangleF(h + 2 * s, 0, w - h * 2.1f, h), sf);
                    for (int i = -1; i <= 1; i++) g.FillEllipse(Brushes.Silver, w - h * 0.6f + i * 6 * s - 1.6f * s, h / 2 - 1.6f * s, 3.2f * s, 3.2f * s); // menu button
                }
                Blit(b, pos);
            }
        }
        public static void Mic(Graphics g, float cx, float cy, float s, bool on)
        {
            using (var p = new Pen(Color.White, 1.6f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                using (var body = Round(new RectangleF(cx - 2.6f * s, cy - 7.5f * s, 5.2f * s, 9.5f * s), 2.6f * s)) g.FillPath(Brushes.White, body);
                g.DrawArc(p, cx - 5 * s, cy - 5 * s, 10 * s, 9.5f * s, 10, 160); g.DrawLine(p, cx, cy + 4.6f * s, cx, cy + 7.2f * s);
                if (!on) g.DrawLine(p, cx - 7 * s, cy - 7 * s, cx + 7 * s, cy + 7 * s);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = Cursor.Position; start = pos; dragged = false; } }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (down == null) return; var c = Cursor.Position; int dx = c.X - down.Value.X, dy = c.Y - down.Value.Y;
            if (!dragged && Math.Abs(dx) + Math.Abs(dy) < 5) return;
            dragged = true; pos = new Point(start.X + dx, start.Y + dy); Redraw();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { if (MenuRequested != null) MenuRequested(); return; }
            bool was = down != null; down = null; if (!was) return;
            if (dragged) { if (Moved != null) Moved(pos); } else if (e.X > Width - Height * 1.05f) { if (MenuRequested != null) MenuRequested(); } else if (ToggleRequested != null) ToggleRequested();
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = (IntPtr)3; return; } // never activate on click
            if (m.Msg == 0x4A) // text sent by "MacVoice.exe --do ..."
            {
                var cd = (Native.COPYDATA)Marshal.PtrToStructure(m.LParam, typeof(Native.COPYDATA));
                if (cd.cb > 0 && cd.cb < 4000 && RemoteCommand != null)
                {
                    string t = Marshal.PtrToStringUni(cd.lpData, cd.cb / 2);
                    m.Result = (IntPtr)(RemoteTest(t) ? 1 : 2); BeginInvoke((Action)delegate { RemoteCommand(t); });
                }
                return;
            }
            base.WndProc(ref m);
        }
    }
}
