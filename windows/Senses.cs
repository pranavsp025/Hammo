using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace HammoPet;

/** Notices what goes on in the computer, and tells Hammo. Never looks at titles or texts, and never listens: only how loud it is. */
class Senses : IDisposable
{
    const double BUSY = 0.5, QUIET = 0.35;     // how much of the processor is in use when work starts and ends
    const double BREAK = 60 * 60, PAUSE = 3 * 60;              // seconds of work before a break, and how long a break is
    const double RUSH = 3500;                  // px per second
    const double REST = 8;                     // seconds without moving the mouse
    const int SONG = 5, SILENCE = 4;           // seconds of sound before he dances, and of silence before he stops

    readonly Hammo hammo;
    readonly Timer mouse = new() { Interval = 50 }, second = new() { Interval = 1000 };
    readonly HashSet<IntPtr> known;
    readonly List<(DateTime at, Point p)> trail = new();
    Point rested;
    DateTime moved = DateTime.UtcNow, workSince = DateTime.UtcNow, looked = DateTime.UtcNow;
    bool restTold = true;
    int beats, changed, offline;
    double sound, silence;
    (long all, long idle)? was;

    public bool Music { get; private set; }
    public bool Busy { get; private set; }
    public bool Low { get; private set; }
    public bool Online { get; private set; } = NetworkInterface.GetIsNetworkAvailable();

    public Senses(Hammo hammo)
    {
        this.hammo = hammo;
        known = new HashSet<IntPtr>(Desk.Windows());
        rested = Desk.Pointer();
        mouse.Tick += (_, _) => Mouse();
        second.Tick += (_, _) => Second();
        mouse.Start();
        second.Start();
    }

    public void Dispose()
    {
        mouse.Dispose();
        second.Dispose();
    }

    // ---- windows ----
    public void Appeared(IntPtr win)
    {
        if (!Desk.Usable(win) || !known.Add(win))
            return;
        var wait = new Timer { Interval = 1200 };              // by then it is in its place
        wait.Tick += (_, _) =>
        {
            wait.Dispose();
            hammo.OnWindow(win);
        };
        wait.Start();
    }

    // ---- mouse ----
    void Mouse()
    {
        var p = Desk.Pointer();
        var now = DateTime.UtcNow;
        trail.RemoveAll(t => (now - t.at).TotalSeconds > 0.25);
        if (p != rested)
        {
            if (trail.Count == 0)
                trail.Add((now.AddSeconds(-0.05), rested));    // it lay still, and only left there just now
            trail.Add((now, p));
            rested = p;
            moved = now;
            restTold = false;
            var (at, from) = trail[0];
            double far = Math.Sqrt(Math.Pow(p.X - from.X, 2) + Math.Pow(p.Y - from.Y, 2));
            if (far / Math.Max(0.05, (now - at).TotalSeconds) > RUSH * hammo.Scale && !Desk.ButtonDown)
                hammo.OnRush(from, p);
        }
        else if (!restTold && (now - moved).TotalSeconds > REST)
        {
            restTold = true;
            hammo.OnRest(p);
        }
    }

    // ---- every second ----
    void Second()
    {
        Listen();
        if (++beats % 5 != 0)
            return;
        SetLoad(Load());
        var power = SystemInformation.PowerStatus;
        SetBattery(power.PowerLineStatus == PowerLineStatus.Online, (power.BatteryChargeStatus & (BatteryChargeStatus.NoSystemBattery | BatteryChargeStatus.Unknown)) == 0, power.BatteryLifePercent);
        bool net = NetworkInterface.GetIsNetworkAvailable();
        offline = net == Online ? 0 : offline + 1;             // it often comes and goes a few times
        if (offline >= 2)
        {
            offline = 0;
            Online = net;
            hammo.OnOnline(net);
        }
        known.RemoveWhere(w => !IsWindow(w));

        var now = DateTime.UtcNow;
        if (Desk.Idle() / 1000.0 > PAUSE || (now - looked).TotalSeconds > PAUSE)               // you took a break, or the computer slept
            workSince = now;
        looked = now;
        if ((now - workSince).TotalSeconds > BREAK && hammo.OnBreak())
            workSince = now;
    }

    /** How much of the processor was in use since the last look, 0 to 1. */
    double Load()
    {
        var now = Desk.Processor();
        var before = was ?? now;
        was = now;
        return now.all > before.all ? 1 - (now.idle - before.idle) / (double)(now.all - before.all) : 0;
    }

    void SetLoad(double load)
    {
        bool other = Busy ? load < QUIET : load > BUSY;
        changed = other ? changed + 1 : 0;
        if (changed < (Busy ? 2 : 3))          // only when it lasts
            return;
        changed = 0;
        Busy = !Busy;
        hammo.OnBusy(Busy);
    }

    void SetBattery(bool plugged, bool exists, double left)
    {
        bool low = exists && !plugged && left <= 0.15;
        if (low == Low)
            return;
        Low = low;
        hammo.OnBattery(low, plugged);
    }

    // ---- music: something plays for a while, and it is not a call ----
    void Listen()
    {
        bool playing = Sound.Loudness() > 0.002 && !Sound.MicrophoneInUse();
        sound = playing ? sound + 1 : 0;
        silence = playing ? 0 : silence + 1;
        if (Music ? silence < SILENCE : sound < SONG)
            return;
        Music = !Music;
        hammo.OnMusic(Music);
    }

    [DllImport("user32")] static extern bool IsWindow(IntPtr w);
}

/** How loud the speakers are, and whether anything records. Without a sound card: silence. */
static class Sound
{
    public static float Loudness()
    {
        object meter = null;
        try
        {
            meter = Open(0, typeof(IAudioMeterInformation).GUID);
            if (meter == null)
                return 0;
            return ((IAudioMeterInformation)meter).GetPeakValue(out float peak) == 0 ? peak : 0;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return 0;
        }
        finally
        {
            Free(meter);
        }
    }

    public static bool MicrophoneInUse()
    {
        object manager = null, list = null;
        try
        {
            manager = Open(1, typeof(IAudioSessionManager2).GUID);
            if (manager == null || ((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions) != 0)
                return false;
            list = sessions;
            sessions.GetCount(out int n);
            for (int i = 0; i < n; i++)
            {
                if (sessions.GetSession(i, out var session) != 0)
                    continue;
                session.GetState(out int state);
                Free(session);
                if (state == 1)
                    return true;
            }
            return false;
        }
        catch (Exception e) when (e is COMException or InvalidCastException)
        {
            return false;
        }
        finally
        {
            Free(list);
            Free(manager);
        }
    }

    /** flow: 0 speakers, 1 microphone. */
    static object Open(int flow, Guid what)
    {
        object all = null;
        IMMDevice device = null;
        try
        {
            all = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            if (((IMMDeviceEnumerator)all).GetDefaultAudioEndpoint(flow, 1, out device) != 0)
                return null;
            return device.Activate(ref what, 23, IntPtr.Zero, out var found) == 0 ? found : null;
        }
        finally
        {
            Free(device);
            Free(all);
        }
    }

    static void Free(object o)
    {
        if (o != null && Marshal.IsComObject(o))
            Marshal.ReleaseComObject(o);
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid what, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object found);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr id, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr id, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int i, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
    }
}
