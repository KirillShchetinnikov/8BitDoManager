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
    private bool runActions, editingActions, actionsLoaded;
    private string? actionError;

    private void SetupActions()
    {
        SetupSwitcher();
        LayoutView.SoftwareButton.Click += (_, _) => EditActions();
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
        software.ProfileChanged += _ => ShowStatus();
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
        actionsLoaded = true;
        actionError = null;
        runActions = enabled;
        fallback = settings.Active;
        if (!editingActions) RefreshSwitcher();
        UpdateLighting();
    }

    private void ShowStatus()
    {
        var view = LayoutView;
        view.SoftwareButton.Content = runActions ? T("● Действия", "● Actions") : T("Действия", "Actions");
        view.SoftwareButton.ToolTip = T("Программные действия дополнительных кнопок", "Software actions for extra buttons");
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
        bool layers = ready && software.Settings.Rules.Any(r => r.Gesture.Press == Press.Layer);
        bool filter = layers && captureLayers;
        if (!ready || !captureWheel && !filter) wheel.Stop();
        else if (!wheel.Start(software.Settings.Wheel, captureWheel ? Turn : null, filter ? software.CaptureLayer : null))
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

    private void EditActions()
    {
        if (busy || editingActions) return;
        editingActions = true;
        ClearSwitcher();
        StopActions();
        UpdateLighting();
        try
        {
            if (!actionsLoaded)
            {
                software.Configure(actionStore.Load());
                actionsLoaded = true;
            }
            int selected = Enumerable.Range(13, 10).FirstOrDefault(i =>
                BitDo.Devices.Keys108.Buttons[i - 13] == LayoutView.Selected);
            var editor = new ActionsWindow(this, ui, software.Settings, actionStore,
                SoftwareSession.Routes(state, bluetooth != null), selected, runActions, bluetooth != null, captureWheel, captureLayers);
            if (editor.ShowDialog() != true) return;
            captureWheel = editor.Run && editor.CaptureWheel;
            ApplyActions(editor.Settings, editor.Run, editor.LayerEnable.IsChecked == true);
        }
        catch (Exception ex) when (StorageError(ex) || ex is System.Text.Json.JsonException or ArgumentException)
        {
            MessageBox.Show(this, T("Ошибка файла назначений. ", "Cannot read action settings. ") + ex.Message,
                "8BitDo Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            editingActions = false;
            RefreshSwitcher();
            UpdateLighting();
        }
    }
}
