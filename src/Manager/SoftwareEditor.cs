using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace BitDo.Manager;

public partial class MainWindow
{
    private readonly DispatcherTimer gestureClock = new() { Interval = TimeSpan.FromMilliseconds(20) };
    private readonly SoftwareSession software;
    private readonly ActionStore actionStore;
    private Dictionary<int, int> routes = [];
    private readonly VolumeWheel wheel = new();
    private bool captureWheel, captureLayers;
    private bool runActions, editingActions;
    private string? actionError;

    private void SetupActions()
    {
        SetupSwitcher();

        InputSource.WheelReport += report => LayoutView.ActionStatus.Text =
            $"Retro 108 · {report} · {software.Settings.Active}";
        InputSource.OrdinaryKey += software.Key;
        InputSource.FunctionKey += (function, down) =>
        {
            if (!routes.TryGetValue(function, out int slot)) return;
            software.Input(slot, down, Environment.TickCount64);
            if (software.Pending) gestureClock.Start();
        };
        gestureClock.Tick += (_, _) =>
        {
            software.Tick(Environment.TickCount64);
            if (!software.Pending) gestureClock.Stop();
        };
        software.ProfileChanged += _ => { UpdateLighting(); RefreshCard(); };
        software.Finished += error =>
        {
            if (error != null) Log("Action failed", error);
            actionError = error == null ? null : error.GetType().Name + " · " + error.Message;
            ShowStatus();
        };
    }

    internal void ApplyActions(ActionSettings settings, bool enabled, bool suppressLayers = false)
    {
        software.Configure(settings);
        captureLayers = enabled && suppressLayers;

        actionError = null;
        runActions = enabled;
        fallback = settings.Active;
        if (!editingActions) RefreshSwitcher();
        UpdateLighting();
    }

    private void ShowStatus()
    {
        ActiveWindows.Text = runActions ? software.Settings.Active : T("Выключены", "Disabled");
        var view = LayoutView;
        view.ActionStatus.Visibility = runActions ? Visibility.Visible : Visibility.Collapsed;
        view.ActionStatus.Text = actionError != null ? T("Ошибка действия · ", "Action failed · ") + actionError :
            routes.Count == 0 ? T("Действия ожидают одну Retro 108 с назначениями F13–F22.", "Waiting for one Retro 108 with F13–F22 mappings.") :
            T("Программный профиль · ", "Software profile · ") + software.Settings.Active + "    " +
            string.Join("   ", routes.Select(kv => $"{SoftwareSession.Name(kv.Value)} · F{kv.Key}"));
    }

    private void StopActions()
    {
        wheel.Stop();
        gestureClock.Stop();
        routes.Clear();
        software.Stop();
    }

    private void UpdateActions(bool ready)
    {
        bool layers = ready && software.Settings.Rules.Any(r => r.Profile == software.Settings.Active && r.Gesture.Press == Press.Layer);
        bool filter = layers && captureLayers;
        if (!ready || !captureWheel && !filter) wheel.Stop();
        else if (!wheel.Start(software.Settings.WheelFor(software.Settings.Active), captureWheel ? Turn : null, filter ? software.CaptureLayer : null))
        {
            filter = false;
            actionError = T("Перехват клавиш недоступен", "Keyboard hook unavailable");
        }
        InputSource.Layers = layers && !filter;
        if (ready) routes = SoftwareSession.Routes(state, bluetooth != null);
        else if (routes.Count > 0 || software.Pending) StopActions();
        LayoutView.SoftwareButton.IsEnabled = !busy && !editingActions;
        ShowStatus();
    }

    private void Turn(WheelTarget target, int delta, uint pid)
    {
        if (target == WheelTarget.Tracks)
        {
            software.Execute(new(ActionKind.Media, delta > 0 ? "Next" : "Previous"));
            return;
        }
        bool app = target == WheelTarget.Application;
        try
        {
            if (app && pid == 0) throw new InvalidOperationException();
            int level = SystemAudio.Volume(app ? pid : 0, delta);
            wheel.Show((app ? T("Приложение", "Application") : T("Громкость", "Volume")) + $"  {level}%");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or InvalidCastException)
        {
            wheel.Show(T("Звук недоступен", "Audio unavailable"));
        }
    }

}
