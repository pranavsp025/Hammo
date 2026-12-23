using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HammoPet;

/** What you see of him: a small see-through window, always on top. Clicks next to him reach what is below. */
class Body : Form
{
    const int RISE = 34, HEART = 1200;         // how far the heart floats up, px, and for how long, ms

    readonly Dictionary<string, Bitmap> pictures = new();
    readonly System.Diagnostics.Stopwatch since = new();
    readonly Timer beat = new() { Interval = 25 };
    double size, scale;
    int head;                                  // room above him for the heart
    string shown;
    bool mirrored;
    Point at;

    public Body()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Text = "Hammo";
        beat.Tick += (_, _) => Draw();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var p = base.CreateParams;
            p.ExStyle |= 0x08080088;           // layered, always on top, not in Alt+Tab, never takes the keyboard
            return p;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x21)                     // clicked: stay in the background
        {
            m.Result = (IntPtr)3;
            return;
        }
        base.WndProc(ref m);
    }

    /** size: of one picture on screen, px. */
    public void Fit(double size, double scale)
    {
        this.size = size;
        this.scale = scale;
        head = (int)Math.Ceiling((RISE + 6) * scale);
        foreach (var b in pictures.Values)
            b.Dispose();
        pictures.Clear();
        if (shown != null)
            Draw();
    }

    public void Picture(string name, bool mirror)
    {
        if (name == shown && mirror == mirrored)
            return;
        shown = name;
        mirrored = mirror;
        Draw();
    }

    /** x, y: his feet. */
    public void Place(double x, double y)
    {
        var p = new Point((int)Math.Round(x - size / 2), (int)Math.Round(y - size + scale) - head);
        if (p == at)
            return;
        at = p;
        if (IsHandleCreated)
            SetWindowPos(Handle, (IntPtr)(-1), p.X, p.Y, 0, 0, 0x0011);       // on top, same size, without the keyboard
    }

    public void Heart()
    {
        since.Restart();
        beat.Start();
    }

    Bitmap Art(string name, bool mirror)
    {
        var key = mirror ? name + "<" : name;
        if (pictures.TryGetValue(key, out var ready))
            return ready;
        var file = name.Insert(name.Length - 1, "_");
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(file);
        using var full = new Bitmap(stream);
        int s = (int)Math.Round(size);
        var b = new Bitmap(s, s, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(b))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(full, new Rectangle(0, 0, s, s));
        }
        if (mirror)
            b.RotateFlip(RotateFlipType.RotateNoneFlipX);
        return pictures[key] = b;
    }

    void Draw()
    {
        if (shown == null || !IsHandleCreated)
            return;
        int s = (int)Math.Round(size);
        using var canvas = new Bitmap(s, s + head, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(canvas))
        {
            g.DrawImageUnscaled(Art(shown, mirrored), 0, head);
            double t = since.IsRunning ? since.ElapsedMilliseconds / (double)HEART : 1;
            if (t < 1)
                DrawHeart(g, size * 0.8, head + size * 0.12 - RISE * scale * (1 - (1 - t) * (1 - t)), 9 * scale, (int)(255 * (1 - t)));
            else
            {
                since.Reset();
                beat.Stop();
            }
        }
        Push(canvas);
    }

    static void DrawHeart(Graphics g, double x, double y, double r, int alpha)
    {
        PointF P(double dx, double dy) => new((float)(x + dx * r), (float)(y + dy * r));
        using var path = new GraphicsPath();
        path.AddBezier(P(0, 0.9), P(-1.5, -0.1), P(-0.9, -1.2), P(0, -0.4));
        path.AddBezier(P(0, -0.4), P(0.9, -1.2), P(1.5, -0.1), P(0, 0.9));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pink = new SolidBrush(Color.FromArgb(alpha, 255, 92, 122));
        g.FillPath(pink, path);
    }

    /** Hands the picture to Windows, with its see-through parts. */
    void Push(Bitmap b)
    {
        IntPtr screen = GetDC(IntPtr.Zero), dc = CreateCompatibleDC(screen), bits = b.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, bits);
        try
        {
            var where = new Desk.POINT(at.X, at.Y);
            var big = new Desk.POINT(b.Width, b.Height);
            var from = new Desk.POINT(0, 0);
            var blend = new BLEND { Alpha = 255, Format = 1 };
            UpdateLayeredWindow(Handle, screen, ref where, ref big, dc, ref from, 0, ref blend, 2);
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bits);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }

    [DllImport("user32")] static extern bool SetWindowPos(IntPtr w, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] static extern bool UpdateLayeredWindow(IntPtr w, IntPtr screen, ref Desk.POINT at, ref Desk.POINT size, IntPtr dc, ref Desk.POINT from, int key, ref BLEND blend, int flags);
    [DllImport("user32")] static extern IntPtr GetDC(IntPtr w);
    [DllImport("user32")] static extern int ReleaseDC(IntPtr w, IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr thing);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr thing);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
}
