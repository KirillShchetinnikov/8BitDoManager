using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace BitDo.Manager;

public partial class MainWindow
{
    private Forms.NotifyIcon? tray;
    private readonly DispatcherTimer foregroundTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private uint? lastPid;
    private string fallback = "";

    private void SetupSwitcher()
    {
        foregroundTimer.Tick += (_, _) =>
        {
            VolumeWheel.GetWindowThreadProcessId(VolumeWheel.GetForegroundWindow(), out uint pid);
            if (pid == lastPid || pid == Environment.ProcessId) return;
            string path = "";
            try
            {
                using var process = Process.GetProcessById((int)pid);
                path = process.MainModule?.FileName ?? "";
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or
                System.ComponentModel.Win32Exception or NotSupportedException) { }
            lastPid = pid;
            software.Switch(software.Settings.ForApp(path) ?? fallback);
        };
        Closed += (_, _) => ClearSwitcher();
    }

    private void ClearSwitcher()
    {
        foregroundTimer.Stop();
        lastPid = null;
        if (tray == null) return;
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Icon?.Dispose();
        tray.Dispose();
        tray = null;
    }

    private void RefreshSwitcher()
    {
        ClearSwitcher();
        if (!runActions || editingActions || lifetime.IsCancellationRequested) return;
        var settings = software.Settings;
        if (settings.Apps.Length > 0) foregroundTimer.Start();
        if (settings.Profiles.Length < 2) return;
        var menu = new Forms.ContextMenuStrip();
        foreach (var name in settings.Profiles)
        {
            var item = new Forms.ToolStripMenuItem(name.Replace("&", "&&")) { Tag = name };
            item.Click += (_, _) => software.Switch(name);
            menu.Items.Add(item);
        }
        menu.Opening += (_, _) =>
        {
            foreach (Forms.ToolStripMenuItem item in menu.Items)
                item.Checked = (string?)item.Tag == software.Settings.Active;
        };
        tray = new Forms.NotifyIcon
        {
            Text = "8BitDo Manager", ContextMenuStrip = menu,
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!), Visible = true
        };
        tray.DoubleClick += (_, _) => { WindowState = WindowState.Normal; Activate(); };
    }
}
