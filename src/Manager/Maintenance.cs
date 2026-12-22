using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace BitDo.Manager;

internal static class LoginStart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "8BitDoManager";
    internal static string Command => $"\"{Environment.ProcessPath}\"";
    internal static string? Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Key);
        return key?.GetValue(Name) as string;
    }

    internal static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled) key.SetValue(Name, Command);
        else key.DeleteValue(Name, false);
    }
}

internal sealed class ManagerLog(string folder)
{
    internal string FileName => Path.Combine(folder, "Manager.log");
    internal bool Failed { get; private set; }

    internal void Write(int level, string operation, Exception? error = null)
    {
        if (level < 1 || level == 1 && error == null) return;
        try
        {
            Directory.CreateDirectory(folder);
            if (File.Exists(FileName) && new FileInfo(FileName).Length >= 512 * 1024)
                File.Move(FileName, FileName + ".1", true);
            // Never include exception messages, user input, device paths or action parameters.
            File.AppendAllText(FileName, $"{DateTimeOffset.Now:O} {operation} {error?.GetType().Name}\n");
            Failed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Failed = true; }
    }
}

public partial class MainWindow
{
    internal bool Exiting { get; set; }
    internal bool StartHidden => settings.StartHidden;
    private bool suspended, resumePending;
    private readonly DispatcherTimer retry = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly ManagerLog log = new(ManagerPaths.Data);

    private void Log(string operation, Exception? error = null) => log.Write(settings.LogLevel, operation, error);

    private void SetupMaintenance()
    {
        Log("Start");
        retry.Tick += async (_, _) =>
        {
            if (!busy && !loading && !suspended && (problem != null || device == null || resumePending))
                await ReconnectAsync();
        };
        retry.Start();
        Closed += (_, _) => { retry.Stop(); Log("Exit"); };
    }

    internal void RestoreManager()
    {
        if (lifetime.IsCancellationRequested) return;
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void PowerChanged(int code)
    {
        if (code == 4) // PBT_APMSUSPEND
        {
            suspended = true;
            debounce.Stop();
            StopActions();
            InputSource.Disable();
            UpdateLighting();
            Log("Suspend");
        }
        else if (code is 7 or 18) // RESUMESUSPEND, RESUMEAUTOMATIC
        {
            suspended = false;
            resumePending = true;
            debounce.Stop();
            debounce.Start();
            Log("Resume");
        }
    }

    private async Task ReconnectAsync()
    {
        if (suspended || lifetime.IsCancellationRequested) return;
        if (loading || writing) { debounce.Start(); return; }
        bool force = resumePending;
        resumePending = false;
        await LoadAsync(force);
    }

    private void OpenMaintenance(object? sender, EventArgs e)
    {
        if (!IsEnabled || writing || OwnedWindows.Count != 0) return;
        RestoreManager();
        Navigate(ServiceButton, new RoutedEventArgs());
    }

    private MaintenanceWindow? maintenance;
    internal void ShowSettings()
    {
        if (maintenance != null)
        {
            maintenance.AppearanceHost.Content = null;
            maintenance.Close();
        }
        maintenance = new MaintenanceWindow(this, settings, log);
        maintenance.Owner = null;
        var page = (FrameworkElement)maintenance.Content;
        foreach (var key in new[] { typeof(System.Windows.Controls.CheckBox), typeof(System.Windows.Controls.TextBlock) })
            page.Resources[key] = maintenance.Resources[key];
        maintenance.Content = null;
        maintenance.Dismiss.Visibility = Visibility.Collapsed;
        maintenance.AppearanceHost.Content = Appearance;
        SettingsPage.Content = page;
    }

    internal bool SaveMaintenance(Preferences value)
    {
        value = value with { Dark = settings.Dark, English = settings.English, ExternalCollapsed = settings.ExternalCollapsed };
        var old = settings;
        settings = value;
        SavePreferences();
        if (saveFailed)
        {
            settings = old;
            RenderPower();
        }
        return !saveFailed;
    }

    internal string? InstalledFirmware => bluetooth?.Firmware ?? state?.Firmware;
}
