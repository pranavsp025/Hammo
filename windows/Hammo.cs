using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HammoPet;

using Steps = List<(string picture, int ms)>;

/** Who he is and what he does. The same hamster as in ../extension/extension.js: change both. */
class Hammo : IDisposable
{
    const double SIZE = 118;                   // of one picture on screen, px
    const double BODY = 34;                    // from his middle to his side
    const double SPEED = 48;                   // walking, px per second
    const double GRAVITY = 1800;               // px per second²
    const int TICK = 10;                       // ms between steps while he moves (Windows makes it about 16)
    const int STRIDE = 130;                    // ms per walking picture
    const uint AWAY = 2 * 60 * 1000;           // ms without any input before he goes to sleep
    const double HARD = 1300;                  // px per second: dropped faster than this, it hurts
    const int POKES = 4;                       // this many quick clicks make him angry

    // How often he does these; otherwise he walks.
    static readonly (string name, double share)[] OFTEN = { ("sleep", 0.1), ("eat", 0.14), ("music", 0.1), ("gym", 0.09), ("play", 0.1), ("confused", 0.05), ("climb", 0.1) };
    static readonly string[] TREATS = { "eat", "music", "gym", "play" };         // right-click, and right-click again
    // Seconds before the same thing makes him react again.
    static readonly Dictionary<string, double> COOL = new() { ["fright"] = 20, ["window"] = 15, ["rest"] = 120 };
    // Which way the pictures look. Asleep he always lies with his head to the left, or the Zs would be mirrored.
    // All other pictures look at you, and are never mirrored (nor are their question marks).
    static readonly Dictionary<string, int> LOOKS = new() { ["idle"] = -1, ["walk"] = 1, ["jump"] = 1, ["climb"] = 1, ["eat"] = 1, ["sleep"] = 1, ["sleep3"] = -1, ["sleep4"] = -1 };

    // Things he does on the spot: picture and ms.
    static readonly Steps BREATHE = S("idle1 1500, idle2 450, idle1 1300, idle2 450");
    static readonly Steps WINK = S("idle1 500, idle3 800");
    static readonly Steps WIGGLE = S("idle4 180, idle1 140, idle4 180, idle1 140, idle4 260");
    static readonly Steps BITE = S("eat2 380, eat3 420, eat2 300, eat3 650");
    static readonly Steps DOZE_OFF = S("sleep1 1400, sleep2 2600");
    static readonly Steps SNOOZE = S("sleep3 3800, sleep4 4600");
    static readonly Steps WAKE = S("sleep1 1000");
    static readonly Steps DANCE = S("music2 380, music3 380, music2 380, music3 380, music4 420");
    static readonly Steps LIFT = S("gym1 700, gym2 650, gym3 900, gym2 350");
    static readonly Steps ROLL = S("play1 700, play2 700, play3 1100, play2 500");
    static readonly Steps SURPRISE = S("surprise2 900, surprise1 700, surprise4 1100");
    static readonly Steps LOST = S("confused1 1500, confused2 1300, confused3 2000");
    static readonly Steps CRY = S("cry1 1000, cry2 800, cry3 700, cry2 400, cry3 900, cry1 800, cry4 1800");
    static readonly Dictionary<string, Steps> ACTS = new()
    {
        ["eat"] = [.. S("eat1 900"), .. BITE, .. S("eat1 500"), .. BITE, .. S("eat4 1800")],
        ["music"] = [.. S("music1 1400"), .. DANCE, .. DANCE, .. S("music1 900"), .. DANCE, .. S("music4 700")],
        ["gym"] = [.. S("gym1 900"), .. LIFT, .. LIFT, .. LIFT, .. S("gym3 500, gym4 1800, gym1 600")],
        ["play"] = [.. ROLL, .. ROLL, .. S("play1 500, play4 2000")],
        ["confused"] = [.. LOST, .. S("confused4 1800")],
        ["angry"] = S("angry1 1100, angry2 300, angry3 300, angry2 300, angry3 1300, angry4 1800"),
    };

    static Steps S(string text) => text.Split(',').Select(s => s.Trim().Split(' ')).Select(p => (p[0], int.Parse(p[1]))).ToList();

    static readonly Random random = new();
    static double Rand(double a, double b) => a + random.NextDouble() * (b - a);
    static double Clamp(double v, double low, double high) => Math.Max(low, Math.Min(high, v));
    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    sealed class Hand { public double X, Y, DX, DY, VX, At; public bool Moved; }
    sealed class Goal { public IntPtr Window; public int Tries; }
    sealed class Way { public double Wall, Top; public int Face; }

    readonly Body body;
    readonly Senses senses;
    readonly Timer timer = new();
    readonly Timer guard = new() { Interval = 500 };
    readonly Desk.WinEvent listener;
    readonly Dictionary<string, double> last = new();      // when he last reacted to what
    Action ticked;
    double size, scale;
    double x, y, vx, vy;                       // x, y: his feet
    int face = 1;
    IntPtr on;                                 // the window he stands on, or zero for the bottom of the screen
    double offset;                             // how far along it
    string mode = "", picture = "idle1", why = "";
    Goal goal;                                 // the window he is on his way to
    Hand hand;                                 // while you hold him
    Action later;
    int pokes;
    double poked;
    bool away, hidden, checking;

    public Hammo(Body body)
    {
        this.body = body;
        var area = Desk.Area(0, 0);
        Grow(area.X, area.Y);
        x = area.X + Rand(0.2, 0.8) * area.W;
        y = area.Y + 40;
        timer.Tick += (_, _) => ticked?.Invoke();
        body.MouseDown += Press;
        body.MouseMove += Move;
        body.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) Release(); };
        body.MouseCaptureChanged += (_, _) => { if (!body.Capture) Release(); };
        Show("walk3");
        Place();
        body.Show();
        senses = new Senses(this);
        listener = Desk.Listen(Changed);
        guard.Tick += (_, _) => Guard();
        guard.Start();
        SystemEvents.DisplaySettingsChanged += Screens;
        Fall();
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= Screens;
        Desk.Deaf();
        senses.Dispose();
        guard.Dispose();
        timer.Dispose();
    }

    void Grow(double px, double py)
    {
        scale = Desk.Scale(px, py);
        size = SIZE * scale;
        body.Fit(size, scale);
    }

    double Side => BODY * scale;

    // ---- where he can stand ----
    /** The usable part of the screen he is on. */
    Box Area() => Desk.Area(x, y - 1);

    /** What he walks on: the window, or the whole screen. */
    Box Ground() => on != IntPtr.Zero ? Desk.Rect(on) : Area();

    /** Can he stand on this window at px: is its top edge there, on screen and not behind another window? */
    bool Holds(IntPtr win, List<IntPtr> windows = null, double? px = null)
    {
        double at = px ?? x;
        Box r = Desk.Rect(win), area = Area();
        if (at < r.X || at > r.Right || r.Y < area.Y + size * 0.8 || r.Y > area.Bottom)
            return false;
        windows ??= Desk.Windows();
        int depth = windows.IndexOf(win);
        return depth >= 0 && !windows.Take(depth).Any(w =>
        {
            var o = Desk.Rect(w);
            return at > o.X && at < o.Right && r.Y >= o.Y && r.Y < o.Bottom;
        });
    }

    void Stand(IntPtr win)
    {
        on = win;
        vx = vy = 0;
        if (win != IntPtr.Zero)
            offset = x - Desk.Rect(win).X;
        Check();
    }

    /** Is he on his feet (or asleep), rather than in the air, on a wall or in your hand? */
    bool Standing => mode is not ("fall" or "held" or "jump" or "climb");

    /** Something on the desktop changed: is he still standing on anything? */
    void Check()
    {
        if (!Standing)
            return;
        if (on != IntPtr.Zero)
        {
            if (!Holds(on))
            {
                Fall(0, "lost");
                return;
            }
            y = Desk.Rect(on).Y;
        }
        else
        {
            var area = Area();
            if (y < area.Bottom - 1)
            {
                Fall(0, "lost");
                return;
            }
            y = area.Bottom;
            x = Clamp(x, area.X + Side, area.Right - Side);
        }
        Place();
    }

    /** Windows tells what happens to the windows. */
    void Changed(IntPtr hook, uint what, IntPtr window, int obj, int child, uint thread, uint time)
    {
        if (window == IntPtr.Zero || obj != 0 || child != 0)
            return;
        if (what == 0x8002)
            senses.Appeared(window);
        if (window == on && what == 0x800B)                    // it moves, and he rides along
        {
            if (Standing)
                x = Desk.Rect(on).X + offset;
            Check();
        }
        else if (what != 0x800B && on != IntPtr.Zero && !checking)
        {
            checking = true;                                   // a few of these come at once
            body.BeginInvoke((Action)(() =>
            {
                checking = false;
                Check();
            }));
        }
    }

    void Screens(object sender, EventArgs e) => body.BeginInvoke((Action)(() =>
    {
        Grow(x, y);
        Check();
    }));

    /** Twice a second: what Windows does not tell. */
    void Guard()
    {
        bool full = Desk.Fullscreen(x, y - 1);                 // out of the way of videos and games
        if (full != hidden && hand == null)
        {
            hidden = full;
            body.Visible = !full;
        }
        Check();

        bool gone = Desk.Idle() > AWAY;
        if (gone == away)
            return;
        away = gone;
        if (!away && mode == "sleep")
            Idle(WAKE);
        else if (away && Standing && mode != "sleep" && !senses.Music && !senses.Busy)
            Sleep();
    }

    // ---- drawing ----
    /** name: such as "idle1". */
    void Show(string name)
    {
        picture = name;
        if (!LOOKS.TryGetValue(name, out int looks))
            LOOKS.TryGetValue(name.Substring(0, name.Length - 1), out looks);
        body.Picture(name, looks * face < 0);
    }

    void Place() => body.Place(x, y);

    // ---- what he is doing ----
    void Halt()
    {
        timer.Stop();
        ticked = null;
    }

    void After(int ms, Action then)
    {
        Halt();
        ticked = then;
        timer.Interval = ms;
        timer.Start();
    }

    /** Calls step(seconds) until it returns false. */
    void Run(Func<double, bool> step)
    {
        double before = Now;
        Action tick = null;
        tick = () =>
        {
            double now = Now;
            bool more = step(Math.Min(0.05, now - before));
            before = now;
            if (!more && ticked == tick)       // unless he started something else
                Halt();
        };
        After(TICK, tick);
    }

    /** Shows pictures one after the other, then calls then. */
    void Play(string mode, IEnumerable<(string picture, int ms)> steps, Action then)
    {
        this.mode = mode;
        Halt();
        var queue = new Queue<(string picture, int ms)>(steps);
        void Next()
        {
            Halt();
            if (queue.Count == 0)
            {
                then();
                return;
            }
            var (name, ms) = queue.Dequeue();
            Show(name);
            After(ms, Next);
        }
        Next();
    }

    void Idle(IEnumerable<(string picture, int ms)> first = null)
    {
        Steps steps = [.. first ?? [], .. BREATHE];
        if (Night && random.NextDouble() < 0.4)
            steps.AddRange([.. WAKE, .. BREATHE]);
        for (int n = random.Next(3); n > 0; n--)
            steps.AddRange([.. random.NextDouble() < 0.5 ? WINK : WIGGLE, .. BREATHE]);
        Play("idle", steps, Next);
    }

    /** Late enough that you should be in bed. */
    static bool Night => DateTime.Now.Hour is >= 23 or < 5;

    /** What to do now? What goes on in the computer comes first, then his own ideas. */
    void Next()
    {
        if (senses.Busy && random.NextDouble() < 0.85)
            Act("gym");
        else if (senses.Music && random.NextDouble() < 0.85)
            Act("music");
        else if (away)
            Sleep();
        else if (senses.Low && random.NextDouble() < 0.5)
            Idle(CRY);
        else if (!senses.Online && random.NextDouble() < 0.3)
            Idle(LOST);
        else
            Whim();
    }

    void Whim()
    {
        double mood = random.NextDouble();
        string act = null;
        foreach (var (name, share) in OFTEN)
        {
            mood -= share * (name == "sleep" && Night ? 3 : 1);
            if (mood >= 0)
                continue;
            act = name;
            break;
        }
        var windows = act == "climb" ? Desk.Windows().Where(w => WayTo(w) != null).ToList() : [];
        if (windows.Count > 0)
            Visit(windows[random.Next(windows.Count)]);
        else if (act == "sleep")
            Sleep();
        else if (act != null && act != "climb")
            Act(act);
        else
            Walk();
    }

    /** name: one of ACTS. */
    void Act(string name) => Play(name, ACTS[name], () =>
    {
        if ((name == "music" && senses.Music) || (name == "gym" && senses.Busy))
            Next();
        else
            Idle();
    });

    /** A nap of half a minute or so, or until you are back. */
    void Sleep()
    {
        face = -1;
        int rounds = random.Next(2, 6);
        void Snooze()
        {
            if (away || rounds-- > 0)
                Play("sleep", SNOOZE, Snooze);
            else
                Idle(WAKE);
        }
        Play("sleep", DOZE_OFF, Snooze);
    }

    void Walk()
    {
        mode = "walk";
        if (random.NextDouble() < 0.5)
            face = -face;
        double left = Rand(2, 8), t = 0;
        Run(dt =>
        {
            t += dt;
            left -= dt;
            x += face * SPEED * scale * dt;
            Show($"walk{(int)(t * 1000 / STRIDE) % 4 + 1}");
            var r = Ground();
            if ((face > 0 && x > r.Right - Side) || (face < 0 && x < r.X + Side))
            {
                if (on != IntPtr.Zero && random.NextDouble() < 0.3)            // off the edge of the window
                {
                    x = face > 0 ? r.Right + Side : r.X - Side;
                    Fall(face * 60 * scale);
                    return false;
                }
                face = -face;
            }
            offset = x - r.X;
            Place();
            if (left > 0)
                return true;
            Idle();
            return false;
        });
    }

    /** because: "lost" when what he stood on is gone, "dropped" when you let go of him. */
    void Fall(double speed = 0, string because = "")
    {
        mode = "fall";
        if (because != "")
            goal = null;
        why = because;
        on = IntPtr.Zero;
        vx = speed;
        vy = 0;
        Run(Drop);
    }

    /** In the air: until he meets a window's top edge or the bottom of the screen. */
    bool Drop(double dt)
    {
        var area = Area();
        double before = y;
        vy = Math.Min(vy + GRAVITY * scale * dt, 1500 * scale);
        x = Clamp(x + vx * dt, area.X + Side, area.Right - Side);
        y += vy * dt;
        Show(why == "lost" ? "surprise3" : "walk3");                           // paws out
        var windows = Desk.Windows();
        var win = windows.FirstOrDefault(w =>
        {
            double top = Desk.Rect(w).Y;
            return top >= before - 1 && top <= y && Holds(w, windows);
        });
        if (win == IntPtr.Zero && y < area.Bottom)
        {
            Place();
            return true;
        }
        y = win != IntPtr.Zero ? Desk.Rect(win).Y : area.Bottom;
        bool hurt = why == "dropped" && vy > HARD * scale;
        Idle([("idle2", 350), .. hurt ? CRY : why == "lost" ? SURPRISE : []]);
        Stand(win);
        var next = later;
        later = null;
        if (next != null)
            next();
        else if (goal != null && Standing)
            Pursue();
        return false;
    }

    // ---- jumping and climbing ----
    /** Where to climb up to this window, all for his feet, or null if he can't get there. */
    Way WayTo(IntPtr win)
    {
        var windows = Desk.Windows();
        if (win == on || !windows.Contains(win))
            return null;
        Box r = Desk.Rect(win), area = Area();
        double reach = size * 0.3;
        if (r.W <= Side * 2)
            return null;
        return new[] { new Way { Wall = r.X - reach, Top = r.X + Side, Face = 1 }, new Way { Wall = r.Right + reach, Top = r.Right - Side, Face = -1 } }
            .Where(w => w.Wall >= area.X + Side && w.Wall <= area.Right - Side && Holds(win, windows, w.Top))
            .OrderBy(w => Math.Abs(w.Wall - x)).FirstOrDefault();
    }

    void Visit(IntPtr win)
    {
        goal = new Goal { Window = win };
        Pursue();
    }

    void GiveUp()
    {
        goal = null;
        Idle();
    }

    void Pursue()
    {
        var win = goal.Window;
        var start = WayTo(win);
        if (start == null || goal.Tries++ > 3)
        {
            GiveUp();
            return;
        }
        var g = Ground();
        WalkTo(Clamp(start.Wall, g.X + Side, g.Right - Side), () =>
        {
            var way = WayTo(win);
            if (way == null)
            {
                GiveUp();
                return;
            }
            var r = Desk.Rect(win);
            int dir = Math.Sign(way.Wall - x);
            if (on != IntPtr.Zero && Math.Abs(way.Wall - x) > size * 2.5)      // too far to jump: get down first
            {
                var o = Desk.Rect(on);
                x = dir > 0 ? o.Right + Side : o.X - Side;
                Fall(dir * 40 * scale);
            }
            else if (y - r.Y < size * 1.4)
                Jump(way.Top, r.Y, () => Arrive(win));
            else
                Jump(way.Wall, Math.Max(r.Y + size * 0.6, Math.Min(y - size * 0.6, r.Bottom)), () => Climb(win, way));
        });
    }

    /** Along the ground he is on, a bit faster than usual. */
    void WalkTo(double to, Action then)
    {
        mode = "walk";
        double Base() => on != IntPtr.Zero ? Desk.Rect(on).X : 0;
        double end = to - Base(), t = 0;                       // the window may move under him
        Run(dt =>
        {
            double from = Base(), left = from + end - x, step = SPEED * 2.2 * scale * dt;
            t += dt;
            bool more = Math.Abs(left) > step;
            if (more)
            {
                face = Math.Sign(left);
                x += face * step;
                Show($"walk{(int)(t * 2000 / STRIDE) % 4 + 1}");
            }
            else
                x = from + end;
            offset = x - from;
            Place();
            if (more)
                return true;
            then();
            return false;
        });
    }

    /** Crouches, then flies in an arc to there. */
    void Jump(double tx, double ty, Action then)
    {
        if (Math.Abs(tx - x) > 1)
            face = Math.Sign(tx - x);
        Play("jump", S("jump1 240"), () =>
        {
            on = IntPtr.Zero;
            Arc(tx, ty, then);
        });
    }

    void Arc(double tx, double ty, Action then)
    {
        double x0 = x, y0 = y, high = size * 0.4, t = 0;
        double time = Clamp(Math.Sqrt((tx - x0) * (tx - x0) + (ty - y0) * (ty - y0)) / (size * 5), 0.35, 0.8);
        Run(dt =>
        {
            t = Math.Min(1, t + dt / time);
            x = x0 + (tx - x0) * t;
            y = y0 + (ty - y0) * t - high * 4 * t * (1 - t);
            Show(t < 0.55 ? "jump2" : "jump3");
            Place();
            if (t < 1)
                return true;
            then();
            return false;
        });
    }

    /** Up the side of a window, and onto it. */
    void Climb(IntPtr win, Way way)
    {
        mode = "climb";
        face = way.Face;
        double below = y - Desk.Rect(win).Y, t = 0;
        Run(dt =>
        {
            if (WayTo(win) == null)                            // closed, minimised or covered
            {
                Fall(0, "lost");
                return false;
            }
            var r = Desk.Rect(win);
            bool left = way.Face > 0;
            t += dt;
            below -= size * 0.6 * dt;
            x = left ? r.X - size * 0.3 : r.Right + size * 0.3;
            y = r.Y + below;
            Show($"climb{(int)(t / 0.17) % 4 + 1}");
            Place();
            if (below > size * 0.3)
                return true;
            mode = "jump";
            Arc(left ? r.X + Side : r.Right - Side, r.Y, () => Arrive(win));
            return false;
        });
    }

    void Arrive(IntPtr win)
    {
        goal = null;
        if (!Holds(win))
        {
            Fall(0, "lost");
            return;
        }
        Idle([("jump4", 500), .. WIGGLE]);
        Stand(win);
    }

    /** Jumps on the spot, in fright. */
    void Startle()
    {
        mode = "jump";
        double floor = y, t = 0;
        var under = on;
        Run(dt =>
        {
            t = Math.Min(1, t + dt / 0.4);
            y = (under != IntPtr.Zero ? Desk.Rect(under).Y : floor) - size * 0.35 * 4 * t * (1 - t);
            Show("surprise3");
            Place();
            if (t < 1)
                return true;
            Idle(SURPRISE);
            Check();
            return false;
        });
    }

    // ---- what goes on in the computer (see Senses.cs) ----
    /** Does this now, unless you are busy with something fullscreen, away, or he did it just before. */
    bool React(string name, Action how)
    {
        COOL.TryGetValue(name, out double cool);
        if (away || hidden || hand != null || (last.TryGetValue(name, out double before) && Now - before < cool))
            return false;
        if (!Standing)
        {
            if (mode == "fall")
                later = () => React(name, how);
            return false;
        }
        last[name] = Now;
        goal = null;
        how();
        return true;
    }

    public void OnMusic(bool playing)
    {
        if (playing)
            React("music", () => Act("music"));
        else if (mode == "music")
            Idle();
    }

    public void OnBusy(bool busy)
    {
        if (busy)
            React("busy", () => Act("gym"));
        else if (mode == "gym")
            Idle(S("gym4 1800"));
    }

    public void OnBattery(bool low, bool charging)
    {
        if (low)
            React("battery", () => Idle(CRY));
        else if (charging)
            React("charger", () => Act("eat"));
    }

    public void OnOnline(bool online) => React("online", () => Idle(online ? [("confused4", 2200), .. WIGGLE] : LOST));

    /** You have been at it for an hour. True if he told you so. */
    public bool OnBreak() => React("break", () => Act("play"));

    public void OnWindow(IntPtr win)
    {
        if (WayTo(win) != null)
            React("window", () => Visit(win));
    }

    /** The mouse moved fast from one point to another. */
    public void OnRush(Point from, Point to)
    {
        double Near(Point p) => Math.Sqrt(Math.Pow(p.X - x, 2) + Math.Pow(p.Y - (y - size * 0.4), 2));
        if (Near(to) < size * 0.9 && Near(from) > size * 2.5)
            React("fright", Startle);
    }

    /** The mouse has not moved for a while: he lies down next to it, if it is close to the ground he is on. */
    public void OnRest(Point p)
    {
        var g = Ground();
        if (mode is not ("idle" or "walk") || goal != null || senses.Music || senses.Busy ||
            Math.Abs(p.X - x) > size * 5 || p.Y < y - size * 1.5 || p.Y > y + size * 0.5 || p.X < g.X || p.X > g.Right)
            return;
        double beside = p.X + (x < p.X ? -1 : 1) * size * 0.5;
        React("rest", () => WalkTo(Clamp(beside, g.X + Side, g.Right - Side), Sleep));
    }

    public double Scale => scale;

    // ---- you ----
    void Press(object sender, MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right && Standing)
            Act(TREATS[(Array.IndexOf(TREATS, mode) + 1) % TREATS.Length]);     // a cookie first
        if (e.Button != MouseButtons.Left)
            return;
        var p = Desk.Pointer();
        hand = new Hand { X = p.X, Y = p.Y, DX = x - p.X, DY = y - p.Y, At = Now };
        body.Capture = true;
    }

    void Move(object sender, MouseEventArgs e)
    {
        var h = hand;
        if (h == null)
            return;
        var p = Desk.Pointer();
        if (!h.Moved)
        {
            if (Math.Sqrt(Math.Pow(p.X - h.X, 2) + Math.Pow(p.Y - h.Y, 2)) < 6 * scale)
                return;
            h.Moved = true;
            mode = "held";
            Halt();
            goal = null;
            on = IntPtr.Zero;
            Show("walk3");
        }
        if (p.X == h.X && p.Y == h.Y)                          // he moved, not the mouse
            return;
        double now = Now, dt = Math.Max(0.001, now - h.At);
        h.VX = h.VX * 0.6 + (p.X - h.X) / dt * 0.4;
        (h.X, h.Y, h.At) = (p.X, p.Y, now);
        x = p.X + h.DX;
        y = p.Y + h.DY;
        Place();
    }

    void Release()
    {
        var h = hand;
        if (h == null)
            return;
        hand = null;
        body.Capture = false;
        if (h.Moved)
        {
            if (Now - h.At > 0.1)                              // held still first: not a throw
                h.VX = 0;
            Fall(Clamp(h.VX, -900 * scale, 900 * scale), "dropped");
        }
        else if (Standing)
            Pet();
    }

    /** A click: he winks, and a heart floats up. If he was asleep, he yawns first. Too many clicks make him angry. */
    void Pet()
    {
        if (mode == "angry")
            return;
        pokes = Now - poked < 0.7 ? pokes + 1 : 1;
        poked = Now;
        if (pokes >= POKES)
        {
            pokes = 0;
            Act("angry");
            return;
        }
        Idle([.. picture.StartsWith("sleep") ? WAKE : [], ("idle3", 900), .. WIGGLE]);
        body.Heart();
    }
}
