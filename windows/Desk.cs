using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace HammoPet;

struct Box
{
    public double X, Y, W, H;
    public readonly double Right => X + W;
    public readonly double Bottom => Y + H;
}

/** The desktop as he sees it: the windows, the screens and the pointer. Never looks at titles. */
static class Desk
{
    /** Windows in view, front to back. */
    public static List<IntPtr> Windows()
    {
        var found = new List<IntPtr>();
        EnumWindows((w, _) =>
        {
            if (Usable(w))
                found.Add(w);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /** A normal window, on this virtual desktop, that you can see. */
    public static bool Usable(IntPtr w)
    {
        if (!IsWindowVisible(w) || IsIconic(w))
            return false;
        long style = GetWindowLong(w, -16), ex = GetWindowLong(w, -20);
        if ((style & 0x40000000) != 0 || (style & 0x00C40000) == 0 || (ex & 0x08000080) != 0)     // a child, without a frame, or a tool window
            return false;
        if (DwmGetWindowAttribute(w, 14, out int cloaked, 4) == 0 && cloaked != 0)                // on another desktop, or a sleeping app
            return false;
        var r = Rect(w);
        return r.W > 60 && r.H > 40;
    }

    /** What you see of it, without the invisible border Windows puts around. */
    public static Box Rect(IntPtr w)
    {
        if (DwmGetWindowAttribute(w, 9, out RECT r, Marshal.SizeOf(typeof(RECT))) != 0)
            GetWindowRect(w, out r);
        return ToBox(r);
    }

    /** The usable part of the screen at x, y: without the taskbar. */
    public static Box Area(double x, double y) => ToBox(Monitor(MonitorFromPoint(new POINT((int)x, (int)y), 2)).Work);

    public static double Scale(double x, double y)
    {
        try
        {
            return GetDpiForMonitor(MonitorFromPoint(new POINT((int)x, (int)y), 2), 0, out uint dpi, out _) == 0 ? dpi / 96.0 : 1;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return 1;
        }
    }

    /** Is a video, game or presentation filling the screen at x, y? */
    public static bool Fullscreen(double x, double y)
    {
        var w = GetForegroundWindow();
        if (w == IntPtr.Zero || !IsWindowVisible(w))
            return false;
        var name = new StringBuilder(64);
        GetClassName(w, name, 64);
        if (name.ToString() is "Progman" or "WorkerW" or "#32769")            // the desktop itself
            return false;
        var screen = MonitorFromPoint(new POINT((int)x, (int)y), 2);
        if (MonitorFromWindow(w, 2) != screen)
            return false;
        GetWindowRect(w, out var r);
        var m = Monitor(screen).All;
        return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom && (GetWindowLong(w, -16) & 0x00C00000) != 0x00C00000;
    }

    public static Point Pointer()
    {
        GetCursorPos(out var p);
        return new Point(p.X, p.Y);
    }

    public static bool ButtonDown => GetAsyncKeyState(1) < 0;

    /** Milliseconds since you last touched the mouse or the keyboard. */
    public static uint Idle()
    {
        var i = new LASTINPUTINFO { Size = 8 };
        return GetLastInputInfo(ref i) ? unchecked((uint)Environment.TickCount - i.Time) : 0;
    }

    /** All processor time so far, and how much of it was idle. */
    public static (long all, long idle) Processor()
    {
        GetSystemTimes(out long idle, out long kernel, out long user);
        return (kernel + user, idle);                                         // kernel time includes the idle time
    }

    /** Calls back when windows appear, move, close or change order. Keep what it returns, or it stops. */
    public static WinEvent Listen(WinEvent call)
    {
        foreach (var (from, to) in new[] { (0x0003u, 0x0003u), (0x0016u, 0x0017u), (0x8001u, 0x8004u), (0x800Bu, 0x800Bu), (0x8017u, 0x8018u) })
            hooks.Add(SetWinEventHook(from, to, IntPtr.Zero, call, 0, 0, 2));   // 2: not from ourselves
        return call;
    }

    public static void Deaf()
    {
        hooks.ForEach(h => UnhookWinEvent(h));
        hooks.Clear();
    }

    static readonly List<IntPtr> hooks = new();

    static Box ToBox(RECT r) => new() { X = r.Left, Y = r.Top, W = r.Right - r.Left, H = r.Bottom - r.Top };

    static MONITORINFO Monitor(IntPtr screen)
    {
        var m = new MONITORINFO { Size = Marshal.SizeOf(typeof(MONITORINFO)) };
        GetMonitorInfo(screen, ref m);
        return m;
    }

    // ---- Windows itself ----
    public delegate void WinEvent(IntPtr hook, uint what, IntPtr window, int obj, int child, uint thread, uint time);
    delegate bool EnumProc(IntPtr w, IntPtr data);

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT All, Work; public int Flags; }
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint Size, Time; }

    [DllImport("user32")] static extern bool EnumWindows(EnumProc call, IntPtr data);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr w);
    [DllImport("user32")] static extern bool IsIconic(IntPtr w);
    [DllImport("user32", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr w, int what);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr w, out RECT r);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr w, StringBuilder name, int size);
    [DllImport("user32")] static extern IntPtr MonitorFromPoint(POINT p, int otherwise);
    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr w, int otherwise);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr screen, ref MONITORINFO m);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("user32")] static extern IntPtr SetWinEventHook(uint from, uint to, IntPtr module, WinEvent call, uint process, uint thread, uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("shcore")] static extern int GetDpiForMonitor(IntPtr screen, int kind, out uint x, out uint y);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr w, int what, out RECT value, int size);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr w, int what, out int value, int size);
}
