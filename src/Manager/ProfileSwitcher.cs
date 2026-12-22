using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace BitDo.Manager;

public partial class MainWindow
{
    // The notification area uses WinForms. Resolve the same WPF palette on each repaint.
    private sealed class TrayRenderer(MainWindow window) : Forms.ToolStripRenderer
    {
        private Drawing.Color Color(string name)
        {
            var c = ((System.Windows.Media.SolidColorBrush)window.FindResource(name)).Color;
            return Drawing.Color.FromArgb(c.R, c.G, c.B);
        }

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e) =>
            e.Graphics.Clear(Color("Card"));

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            using var brush = new Drawing.SolidBrush(Color("Tint"));
            e.Graphics.FillRectangle(brush, 0, 0, e.Item.Width, e.Item.Height);
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Color(e.Item.Enabled ? "Ink" : "Muted");
            base.OnRenderItemText(e);
        }

        protected override void OnRenderItemCheck(Forms.ToolStripItemImageRenderEventArgs e)
        {
            using var pen = new Drawing.Pen(Color("Accent"), 2);
            var r = e.ImageRectangle;
            e.Graphics.DrawLines(pen, new Drawing.Point[] { new(r.Left + 2, r.Top + r.Height / 2),
                new(r.Left + r.Width / 3, r.Bottom - 3), new(r.Right - 2, r.Top + 2) });
        }

        protected override void OnRenderSeparator(Forms.ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Drawing.Pen(Color("Line"));
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, 6, y, e.Item.Width - 6, y);
        }
    }

    private Forms.NotifyIcon? tray;
    private readonly DispatcherTimer foregroundTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private uint? lastPid;
    private string fallback = "";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    internal static System.Drawing.Icon LevelIcon(byte percent)
    {
        using var bitmap = new System.Drawing.Bitmap(32, 32);
        using var graphics = System.Drawing.Graphics.FromImage(bitmap);
        graphics.Clear(percent <= 20 ? System.Drawing.Color.Firebrick : System.Drawing.Color.FromArgb(25, 116, 91));
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var font = new System.Drawing.Font("Segoe UI", percent == 100 ? 16 : 22,
            System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
        using var format = new System.Drawing.StringFormat
        {
            Alignment = System.Drawing.StringAlignment.Center, LineAlignment = System.Drawing.StringAlignment.Center,
            FormatFlags = System.Drawing.StringFormatFlags.NoWrap
        };
        graphics.DrawString(percent.ToString(), font, System.Drawing.Brushes.White, new System.Drawing.PointF(16, 16), format);
        var handle = bitmap.GetHicon();
        try { return (System.Drawing.Icon)System.Drawing.Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    private byte? displayedIconLevel;
    private byte? IconLevel => settings.UseAppIcon || batteryLog == null ? null : level;

    private System.Drawing.Icon? BatteryIcon() => IconLevel is byte percent
        ? LevelIcon(percent) : System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!);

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
        bool actions = runActions && !editingActions;
        if (lifetime.IsCancellationRequested || !actions && batteryLog == null) return;
        var settings = software.Settings;
        if (actions && settings.Apps.Length > 0) foregroundTimer.Start();
        bool macros = actions && settings.Rules.Any(r => r.Action.Kind == ActionKind.Macro);
        if (batteryLog == null && settings.Profiles.Length < 2 && !macros) return;
        var menu = new Forms.ContextMenuStrip { Renderer = new TrayRenderer(this) };
        menu.Items.Add(T("Открыть", "Open"), null, (_, _) => RestoreManager());
        menu.Items.Add(T("Настройки", "Settings"), null, OpenMaintenance);
        if (batteryLog != null)
            menu.Items.Add(T("Аккумулятор", "Battery"), null, (_, _) =>
            {
                RestoreManager();
                Navigate(DeviceButton, new RoutedEventArgs());
                PowerHistory.IsExpanded = true;
            });
        foreach (var name in actions ? settings.Profiles : Array.Empty<string>())
        {
            var item = new Forms.ToolStripMenuItem(name.Replace("&", "&&")) { Tag = name };
            item.Click += (_, _) => software.Switch(name);
            menu.Items.Add(item);
        }
        if (macros)
        {
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add(T("Остановить действия", "Stop actions"), null, (_, _) => software.Stop());
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(T("Выход", "Exit"), null, (_, _) =>
        {
            if (writing || !IsEnabled || OwnedWindows.Count != 0) return;
            Exiting = true;
            Close();
        });
        menu.Opening += (_, _) =>
        {
            foreach (var item in menu.Items.OfType<Forms.ToolStripMenuItem>().Where(i => i.Tag is string))
                item.Checked = (string?)item.Tag == software.Settings.Active;
        };
        displayedIconLevel = IconLevel;
        tray = new Forms.NotifyIcon
        {
            Text = TrayText, ContextMenuStrip = menu,
            Icon = BatteryIcon(), Visible = true
        };
        tray.DoubleClick += (_, _) => RestoreManager();
    }
}
