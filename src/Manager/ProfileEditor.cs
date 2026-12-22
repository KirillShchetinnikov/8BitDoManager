using BitDo.Devices;
using System.Windows;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class MainWindow
{
    private sealed record WindowsDraft(Rule[] Rules, WheelOptions Wheel);
    private readonly Dictionary<string, WindowsDraft> windowsEdits = [];
    internal ActionsWindow? bindings;
    private int lastButton;
    private string? windowsName;
    private bool pickingWindows;
    private string? BindingName => localName ?? windowsName;

    private void DiscardLocal(string name)
    {
        drafts.Remove(name);
        windowsEdits.Remove(name);
        pendingHardware.Remove(name);
        ResetBindings();
    }

    private void SaveProfile(string name)
    {
        var hardware = pendingHardware.GetValueOrDefault(name) ?? library.Hardware[name];
        if (drafts.TryGetValue(name, out var draft)) hardware = draft.Preview(hardware);
        var next = library with
        {
            Hardware = new(library.Hardware) { [name] = hardware },
            Modified = new(library.Modified) { [name] = DateTimeOffset.Now }
        };
        if (windowsEdits.TryGetValue(name, out var edit))
            next = next with
            {
                Rules = [.. next.Rules.Where(r => r.Profile != name), .. edit.Rules],
                Wheels = new(next.Wheels) { [name] = edit.Wheel }
            };
        Store(next, name, () => DiscardLocal(name));
    }

    private void ToggleLocalLock(string name, byte bit)
    {
        var value = EditorState!;
        StageHardware(name, value with { Locks = (byte)(value.Locks ^ bit) });
        Render();
    }

    private void EditLocalMacro(string name)
    {
        var source = EditorState!;
        byte key = (byte)LayoutView.Selected;
        if (!Keys108.Buttons.Contains(key) || source.Assignments.Any(a => a.Key == key) ||
            LayoutView.Changes.ContainsKey(key)) return;
        var macros = source.MacroData?.ToList() ?? [];
        var previous = macros.SingleOrDefault(m => m.Key == key);
        var editor = new MacroWindow(this, ui, [], "", key, previous);
        editor.Apply.Content = previous == null ? T("В черновик", "Add to draft") : T("Удалить из профиля", "Remove from profile");
        if (editor.ShowDialog() != true || editor.Change?.Macro is not { } macro) return;
        if (editor.Change.RemoveMacro) macros.Remove(macro);
        else macros.Add(macro);
        StageHardware(name, source with { MacroKeys = macros.Select(m => m.Key).ToArray(), MacroData = macros });
        Render();
    }

    private void RenderSource()
    {
        var view = LayoutView;
        bool windows = view.WindowsMode.IsChecked == true;
        bool local = localName != null;
        bool testingPage = Diagnostics.Visibility == Visibility.Visible;
        SourcePicker.Visibility = Visible(!testingPage);
        SourcePicker.IsEnabled = !writing && !busy;
        selectingSource = true;
        SourcePicker.ItemsSource = new[] { T("Текущая клавиатура", "Current keyboard") }
            .Concat(library.Profiles.Select(p => HasDraft(p) ? p + "  ●" : p))
            .Append(T("+ Новый профиль", "+ New profile")).ToArray();
        SourcePicker.SelectedIndex = local ? Array.IndexOf(library.Profiles, localName) + 1 : 0;
        selectingSource = false;
        view.Hardware.Content = T("В памяти клавиатуры", "On keyboard");
        view.WindowsMode.Content = T("В Windows", "In Windows");
        view.ModeHint.Text = windows ? T("Нужен запущенный Manager. Для слоя выберите вторую клавишу на раскладке.",
            "Manager must be running. For a layer, pick the second key on the layout.") :
            T("Работает без Manager. Запись в клавиатуру требует подтверждения.", "Works without Manager. Writing requires confirmation.");
        view.WindowsPanel.Visibility = Visible(windows);
        view.HardwareCommands.Visibility = view.Editor.Visibility = Visible(!windows);
        view.SaveKey.Visibility = view.RestoreUsb.Visibility = Visible(!local);
        view.UsbMacro.Visibility = Visible(Keys108.Buttons.Contains((byte)view.Selected));
        if (localName is string name)
        {
            var target = EditorState!;
            view.UsbMacro.IsEnabled = target.MacroKeys.Count == (target.MacroData?.Count ?? 0) &&
                !target.Assignments.Any(a => a.Key == view.Selected) && !view.Changes.ContainsKey((byte)view.Selected) &&
                (target.MacroKeys.Count < 8 || target.MacroKeys.Contains((byte)view.Selected));
            view.WriteHint.Text = LockHint.Text = T("Изменения профиля сохраняются на компьютере.", "Profile changes are saved locally.");
            ApplyLocal.IsEnabled = ApplyReason(name) == null;
            LocalHint.Text = ApplyReason(name) ?? "";
            Locks.Text = ui.Locks(target.Locks);
            Macros.Text = string.Join(", ", target.MacroKeys.Select(Keys108.Name));
        }
        LocalTools.Visibility = Visible(KeyTabs.Visibility == Visibility.Visible && !testingPage &&
            (local || state != null || bluetooth == null) && (!windows || LockPage.Visibility == Visibility.Visible));
        SaveLocal.Content = local ? T("Сохранить профиль", "Save profile") :
            state == null ? T("+ Новый профиль", "+ New profile") : T("Сохранить как профиль", "Save as profile");
        SaveLocal.IsEnabled = !busy && (!local || HasDraft(localName!));
        ApplyLocal.Visibility = LocalHint.Visibility = Visible(local);
        ApplyLocal.Content = T("Применить к клавиатуре…", "Apply to keyboard…");
        if (windows) RenderBindings();
        if (!local && state == null && bluetooth == null)
            LocalHint.Text = T("Нет подключения. Создайте профиль или выберите «Профили» → «Импорт».",
                "Offline. Create a profile or choose Profiles → Import.");
        LocalHint.Visibility = Visible(local || state == null && bluetooth == null);
    }

    private void SetupWindowsEditor()
    {
        var view = LayoutView;
        view.Hardware.Checked += (_, _) => RenderDraft();
        view.WindowsMode.Checked += (_, _) =>
        {
            windowsName = runActions ? software.Settings.Active : library.BaseProfile ?? library.Profiles.FirstOrDefault();
            RenderDraft();
        };
        view.NewWindowsProfile.Click += (_, _) => NewLocal();
        view.WindowsProfile.SelectionChanged += (_, _) =>
        {
            if (pickingWindows || view.WindowsProfile.SelectedItem is not string profile) return;
            windowsName = profile;
            RenderDraft();
        };
        view.SoftwareButton.Click += (_, _) =>
        {
            if (bindings != null)
            {
                bindings.WheelPanel.IsExpanded = true;
                bindings.WheelPanel.BringIntoView();
            }
        };
        view.Board.Children.Add(new Button
        {
            Name = "WheelHit", Opacity = 0, Width = 45, Height = 50, Cursor = System.Windows.Input.Cursors.Hand
        });
        var knob = (Button)view.Board.Children[^1];
        Canvas.SetLeft(knob, 75);
        Canvas.SetTop(knob, 14);
        System.Windows.Automation.AutomationProperties.SetName(knob, T("Колесо громкости", "Volume wheel"));
        knob.Click += (_, _) =>
        {
            view.WindowsMode.IsChecked = true;
            if (bindings != null) bindings.WheelPanel.IsExpanded = true;
            view.WindowsPanel.BringIntoView();
        };
        view.PickLayer = id => view.WindowsMode.IsChecked == true && bindings?.TryLayer(id) == true;
    }

    private void ResetBindings()
    {
        LayoutView.BindingsHost.Content = null;
        bindings?.Close();
        bindings = null;
    }

    private void RenderBindings()
    {
        var view = LayoutView;
        if (windowsName == null || !library.Profiles.Contains(windowsName))
            windowsName = library.Profiles.FirstOrDefault();
        pickingWindows = true;
        view.WindowsProfile.ItemsSource = library.Profiles;
        view.WindowsProfile.SelectedItem = BindingName;
        pickingWindows = false;
        view.WindowsProfile.Visibility = view.NewWindowsProfile.Visibility = Visible(localName == null);
        view.NewWindowsProfile.Content = T("+ Новый профиль", "+ New profile");
        view.SoftwareButton.Content = T("Колесо громкости", "Volume wheel");
        view.SoftwareButton.Visibility = Visible(BindingName != null);
        if (BindingName is not string name) { ResetBindings(); return; }
        int slot = Array.IndexOf(Keys108.Buttons.ToArray(), (byte)view.Selected);
        if (bindings?.Settings.Active == name)
        {
            if (view.Selected != lastButton && slot >= 0) bindings.SourceButton.SelectedIndex = slot;
            lastButton = view.Selected;
            return;
        }
        ResetBindings();
        var data = library with { Active = name, Wheel = library.WheelFor(name) };
        if (windowsEdits.TryGetValue(name, out var edit))
            data = data with { Rules = [.. data.Rules.Where(r => r.Profile != name), .. edit.Rules], Wheel = edit.Wheel };
        lastButton = view.Selected;
        var editor = bindings = new ActionsWindow(this, ui, data, actionStore,
            SoftwareSession.Routes(state, bluetooth != null), slot + 13, runActions, bluetooth != null, captureWheel, captureLayers);
        editor.Owner = null;
        var content = (FrameworkElement)editor.Content;
        foreach (var key in new[] { typeof(TextBox), typeof(ComboBox) })
            content.Resources[key] = editor.Resources[key];
        editor.Content = null;
        editor.Manage.Visibility = editor.RulePanel.Visibility = Visibility.Collapsed;
        editor.EditGrid.ColumnDefinitions[0].Width = new GridLength(0);
        editor.Heading.Text = name;
        editor.EditGrid.MaxHeight = 610;
        editor.Dismiss.IsCancel = false;
        editor.Dismiss.Content = T("Отменить правки Windows", "Discard Windows edits");
        editor.Confirm.Content = T("Сохранить в профиле", "Save to profile");
        editor.Dismiss.Click += (_, _) => { windowsEdits.Remove(name); ResetBindings(); RenderDraft(); };
        editor.OnDraft = changes =>
        {
            StageWindows(name, changes.Rules.Where(r => r.Profile == name).ToArray(), changes.Wheel);
            RenderDraft();
        };
        editor.OnSave = () => GuardProfile(() =>
        {
            bool enabled = editor.Run;
            bool suppress = editor.LayerEnable.IsChecked == true;
            bool wheelEnabled = editor.CaptureWheel;
            SaveProfile(name);
            captureWheel = enabled && wheelEnabled;
            ApplyActions(library with { Active = enabled && runActions ? software.Settings.Active : name }, enabled, suppress);
            RefreshCard();
        });
        editor.TrackWheel();
        view.BindingsHost.Content = content;
    }
}
