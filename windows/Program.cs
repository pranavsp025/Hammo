using System;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HammoPet;

static class Program
{
    const string RUN = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    static void Main()
    {
        using var only = new Mutex(true, "HammoTheHamster", out bool first);
        if (!first)                            // he is here already
            return;
        Application.EnableVisualStyles();
        using var body = new Body();
        using var hammo = new Hammo(body);
        using var tray = Tray();
        Application.Run();
        tray.Visible = false;
        GC.KeepAlive(only);
    }

    /** His icon next to the clock. */
    static NotifyIcon Tray()
    {
        var login = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        login.Click += (_, _) =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(RUN);
            if (login.Checked)
                key.SetValue("Hammo", $"\"{Application.ExecutablePath}\"");
            else
                key.DeleteValue("Hammo", false);
        };
        var menu = new ContextMenuStrip();
        menu.Items.Add(login);
        menu.Items.Add("Send him away", null, (_, _) => Application.Exit());
        menu.Opening += (_, _) =>
        {
            using var key = Registry.CurrentUser.OpenSubKey(RUN);
            login.Checked = key?.GetValue("Hammo") != null;
        };
        using var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("icon");
        return new NotifyIcon { Icon = new Icon(icon, SystemInformation.SmallIconSize), Text = "Hammo", ContextMenuStrip = menu, Visible = true };
    }
}
