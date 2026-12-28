using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace MacVoice
{
    static class Native
    {
        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
        [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int W, H; public SIZE(int w, int h) { W = w; H = h; } }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; public Rectangle ToRect() { return Rectangle.FromLTRB(L, T, R, B); } }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public int data; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] public struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Explicit)] public struct INPUTUNION { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint type; public INPUTUNION u; }
        [StructLayout(LayoutKind.Sequential)] public struct LASTINPUT { public uint size, time; }
        [StructLayout(LayoutKind.Sequential)] public struct COPYDATA { public IntPtr dwData; public int cb; public IntPtr lpData; }
        public delegate bool EnumProc(IntPtr h, IntPtr l);

        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint c);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string c, string t);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, int m, IntPtr w, ref COPYDATA l, uint f, uint t, out IntPtr r);
        [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] i, int size);
        [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint c, uint t);
        [StructLayout(LayoutKind.Sequential)] public struct GUITHREAD { public int size, flags; public IntPtr active, focus, capture, menu, move, caret; public RECT rc; }
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint thread, ref GUITHREAD g);
        [DllImport("user32.dll")] public static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern short VkKeyScanEx(char c, IntPtr hkl);
        [DllImport("user32.dll")] public static extern uint MapVirtualKeyEx(uint c, uint t, IntPtr hkl);
        public static uint ForegroundThread() { uint p; return GetWindowThreadProcessId(GetForegroundWindow(), out p); }
        [DllImport("user32.dll")] public static extern bool GetLastInputInfo(ref LASTINPUT l);
        [DllImport("user32.dll")] public static extern bool LockWorkStation();
        [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT p, ref SIZE s, IntPtr src, ref POINT sp, int key, ref BLEND b, int f);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int n);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string c, string t);
        [DllImport("user32.dll")] static extern bool GetWindowBand(IntPtr h, out uint band);   // undocumented, so allowed to be missing
        /// Start, Search and the like live in a layer that ordinary topmost windows cannot reach.
        public static bool AboveApps(IntPtr h) { uint b; try { return GetWindowBand(h, out b) && b > 1; } catch (EntryPointNotFoundException) { return false; } }

        public const int GWL_EXSTYLE = -20, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOPMOST = 8;

        public static string Title(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, 512); return s.ToString(); }
        public static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }
        public static uint Pid(IntPtr h) { uint p; GetWindowThreadProcessId(h, out p); return p; }
        public static bool Cloaked(IntPtr h) { int v; return DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0; }

        /// Windows a person would see in Alt+Tab, front to back.
        public static List<IntPtr> AppWindows()
        {
            var l = new List<IntPtr>();
            EnumWindows(delegate(IntPtr h, IntPtr x)
            {
                if (IsWindowVisible(h) && !Cloaked(h) && (GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) == 0
                    && GetWindow(h, 4) == IntPtr.Zero && Title(h).Length > 0 && Class(h) != "Progman") l.Add(h);
                return true;
            }, IntPtr.Zero);
            return l;
        }

        public static void Activate(IntPtr h)
        {
            if (IsIconic(h)) ShowWindow(h, 9);
            Keys_.Tap(0xE8); // unassigned key: earns the right to change the foreground window
            SetForegroundWindow(h);
        }
    }

    /// Synthetic keyboard input.
    static class Keys_
    {
        public const ushort Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Win = 0x5B, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28,
            Home = 0x24, End = 0x23, PgUp = 0x21, PgDn = 0x22, Back = 8, Tab = 9, Enter = 13, Esc = 27, Del = 0x2E, Space = 32;
        static readonly HashSet<ushort> ext = new HashSet<ushort> { Left, Up, Right, Down, Home, End, PgUp, PgDn, Del, 0x2D, Win, 0x5D, 0x2C };
        static readonly int sz = Marshal.SizeOf(typeof(Native.INPUT));

        static Native.INPUT K(ushort vk, bool up)
        {
            var i = new Native.INPUT { type = 1 };
            i.u.ki = new Native.KEYBDINPUT { vk = vk, scan = (ushort)Native.MapVirtualKey(vk, 0), flags = (up ? 2u : 0u) | (ext.Contains(vk) ? 1u : 0u) };
            return i;
        }
        static void Send(List<Native.INPUT> l) { Native.SendInput((uint)l.Count, l.ToArray(), sz); }
        public static void Down_(ushort vk) { Send(new List<Native.INPUT> { K(vk, false) }); }
        public static void Up_(ushort vk) { Send(new List<Native.INPUT> { K(vk, true) }); }

        /// Press a chord: every key but the last is held as a modifier.
        public static void Tap(params ushort[] vks) { Times(1, vks); }
        public static void Times(int n, params ushort[] vks)
        {
            var l = new List<Native.INPUT>();
            for (int i = 0; i < vks.Length - 1; i++) l.Add(K(vks[i], false));
            ushort last = vks[vks.Length - 1];
            for (int i = 0; i < Math.Min(n, 200); i++) { l.Add(K(last, false)); l.Add(K(last, true)); }
            for (int i = vks.Length - 2; i >= 0; i--) l.Add(K(vks[i], true));
            Send(l);
        }
        /// Real key presses where the layout has them; some apps (Windows 11 Notepad) garble a burst of Unicode input.
        public static void Type(string s)
        {
            var l = new List<Native.INPUT>(); bool caps = (Native.GetKeyState(0x14) & 1) != 0; IntPtr hkl = Native.GetKeyboardLayout(Native.ForegroundThread());
            foreach (char c in s)
            {
                if (c == '\r') continue;
                if (c == '\n') { l.Add(K(Enter, false)); l.Add(K(Enter, true)); continue; }
                short v = Native.VkKeyScanEx(c, hkl); ushort vk = (ushort)(v & 0xFF); int st = (v >> 8) & 0xFF;
                bool dead = (Native.MapVirtualKeyEx(vk, 2, hkl) & 0x80000000) != 0;
                if (v != -1 && st <= 1 && !dead && (c < 128 || !caps))
                {
                    bool sh = (st == 1) ^ (caps && char.IsLetter(c));
                    if (sh) l.Add(K(Shift, false)); l.Add(K(vk, false)); l.Add(K(vk, true)); if (sh) l.Add(K(Shift, true));
                    continue;
                }
                if (l.Count > 0) { Send(l); l.Clear(); Thread.Sleep(15); }
                for (uint f = 4; f <= 6; f += 2)
                {
                    var i = new Native.INPUT { type = 1 }; i.u.ki = new Native.KEYBDINPUT { scan = c, flags = f }; l.Add(i);
                }
                Send(l); l.Clear(); Thread.Sleep(15);
            }
            if (l.Count > 0) Send(l);
        }
    }
    /// Synthetic mouse input, in physical screen pixels.
    static class Mouse
    {
        static void Ev(uint flags, int data)
        {
            var i = new Native.INPUT { type = 0 };
            i.u.mi = new Native.MOUSEINPUT { flags = flags, data = data };
            Native.SendInput(1, new[] { i }, Marshal.SizeOf(typeof(Native.INPUT)));
        }
        public static Point Pos { get { Native.POINT p; Native.GetCursorPos(out p); return new Point(p.X, p.Y); } }
        public static void Move(Point p) { Native.SetCursorPos(p.X, p.Y); Ev(1, 0); }
        public static void Press(bool right) { Ev(right ? 8u : 2u, 0); }
        public static void Release(bool right) { Ev(right ? 16u : 4u, 0); }
        public static void Click(int n, bool right) { for (int i = 0; i < n; i++) { Press(right); Release(right); } }
        public static void Wheel(int notches) { Ev(0x800, notches * 120); }
        public static void HWheel(int notches) { Ev(0x1000, notches * 120); }
        public static void Drag(Point a, Point b)
        {
            Move(a); Thread.Sleep(40); Press(false); Thread.Sleep(80);
            for (int i = 1; i <= 12; i++) { Move(new Point(a.X + (b.X - a.X) * i / 12, a.Y + (b.Y - a.Y) * i / 12)); Thread.Sleep(12); }
            Thread.Sleep(80); Release(false);
        }
    }
}
