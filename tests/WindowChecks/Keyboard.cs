using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

internal static partial class Program
{
    private sealed class DraftSimulation(HidDevice device) : IKeyMappingSession
    {
        internal KeyboardState State = Sample(true);

        public Task<(IReadOnlyList<HidDevice>, KeyboardState)> ReadAsync(CancellationToken token) =>
            Task.FromResult<(IReadOnlyList<HidDevice>, KeyboardState)>(([device], State));

        public Task SetMappingAsync(byte key, Assignment? assignment, (string Path, Backup Copy) original, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (key != Keys108.SuperA || assignment is not { Key: Keys108.SuperA, Type: 7 }) throw new Exception("Unexpected draft action");
            State = Sample(true, checked((ushort)assignment.Value));
            return Task.CompletedTask;
        }
    }

    private static async Task KeyboardAsync(string? folder)
    {
        var temp = Directory.CreateTempSubdirectory("8bd-keyboard-");
        try { await CheckKeyboardAsync(folder, new BackupHistory(temp.FullName)); }
        finally { temp.Delete(recursive: true); }
    }

    private static async Task CheckKeyboardAsync(string? folder, BackupHistory history)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var device = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
        HidDevice[] devices = [device];
        int reads = 0;
        var state = Sample(false);
        var prefs = JsonSerializer.Deserialize<Preferences>("""{"Dark":true,"English":false}""")!;
        Verify(prefs.Dark && !prefs.ExternalCollapsed, "0.2 settings show external buttons initially");
        var window = new MainWindow(prefs, () => devices, (_, _) =>
        {
            reads++;
            return Task.FromResult(state);
        }, history, saved => prefs = saved);
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle());
        var view = window.LayoutView;
        async Task Shot(string name, int width = 1340, int height = 778)
        {
            if (folder != null) await RenderWindowAsync(window, folder, "keyboard-" + name, width, height);
        }
        void Pick(int key, string shortcut)
        {
            Click(view.Keys[key]);
            Click(view.Choose);
            view.Choices.SelectedIndex = DraftAction.Choices.ToList().FindIndex(a => a.Shortcut == shortcut);
            view.Choices.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }
        string? Hint(byte key)
        {
            var panel = (DockPanel)((Border)window.DraftItems.Children[view.Changes.Keys.ToList().IndexOf(key)]).Child;
            return (string?)((Button)panel.Children[1]).ToolTip;
        }
        await window.LoadAsync(true);
        var artwork = window.Keyboard.Source;
        Verify(artwork is DrawingImage { IsFrozen: true } && !window.Keyboard.IsHitTestVisible &&
            window.Keyboard.Opacity == 1, "read-only device illustration is a frozen vector drawing");
        Click(window.DeviceButton);
        await Shot("device-dark");
        Click(window.KeyboardButton);
        Verify(view.Visibility == Visibility.Visible && view.Keys.Count == 116 && view.Selected == 233 &&
            view.Actual.Text == "Не назначено" && view.Choose.IsEnabled, "keyboard page with read-only live assignments");
        var lighting = new KeyLighting(view);
        Verify(device.MatchesKeyboard(device.Path) && !device.MatchesKeyboard(device.Path.Replace("5209", "520a")),
            "wired lighting excludes other products");
        Verify(lighting.Enable(source.Handle, device), "foreground Raw Input registration");
        lighting.Show(0x11, 0, 0x57);
        lighting.Show(0x11, 0, 0x57);
        lighting.Show(0x1C, 2, 0x0D);
        Verify(view.Keys[26].Held && view.Keys[88].Held && !view.Keys[40].Held && view.Selected == 233,
            "simulated W and keypad Enter do not change selection");
        lighting.Show(0x11, 1, 0x57);
        Verify(!view.Keys[26].Held && view.Keys[88].Held, "key release after auto repeat");
        lighting.Show(0x1C, 0, 0x0D);
        lighting.Show(0x1D, 2, 0xA3);
        foreach (ushort scan in new ushort[] { 0x48, 0x50, 0x4B, 0x4D })
        {
            lighting.Show(scan, 2, 0);
            lighting.Show(scan, 0, 0);
        }
        Verify(new[] { 40, 88, 228, 82, 81, 80, 79, 96, 90, 92, 94 }.All(id => view.Keys[id].Held) &&
            !view.Keys[224].Held, "simulated Enter pair, right Ctrl, arrows and numeric keypad");
        lighting.Disable();
        Verify(view.Keys.Values.All(k => !k.Held) && KeyLighting.Usage(0x1D, 2, 0) == 228 &&
            KeyLighting.Usage(0x48, 0, 0) == 96 && KeyLighting.Usage(0x48, 2, 0) == 82 &&
            KeyLighting.Usage(0xFF, 0, 0) == 0, "focus loss clears keys and extended codes stay distinct");
        Pick(232, "F24");
        Pick(235, "F14");
        Pick(40, "F15");
        Pick(88, "F16");
        Verify(Hint(232) == "Super B · Не назначено → F24" && Hint(235) == "K8 · Не назначено → F14" &&
            Hint(40) == "Enter · По умолчанию → F15" && Hint(88) == "Num Enter · По умолчанию → F16",
            "independent draft hints for Super B, external keys and the two Enter keys");
        Pick(41, "F13");
        Pick(41, "Esc");
        Pick(72, "Pause");
        Verify(view.Changes.Count == 4 && !view.Undo.IsEnabled && reads == 1,
            "restoring default Esc and Pause does not create a mapping");
        Click(window.ClearDraft);
        Pick(233, "F13");
        Verify(!view.SaveKey.IsEnabled && !view.WinLock.IsEnabled, "unnamed profile is draft only");
        Verify(view.DraftLabel.Text == "Черновик · проверено по USB" &&
            view.SuperA is { HasChange: true, Before: null } trial && trial.Device == device &&
            trial.Expected.Assignments.SequenceEqual([new Assignment(233, 7, 0x6800)]) &&
            Hint(233) == "Super A · Не назначено → F13", "Russian Super A preview starts from an empty button");
        Pick(233, "Ctrl+C");
        Pick(232, "Ctrl+V");
        Pick(240, "F13");
        Click(view.Keys[233]);
        Verify(view.Changes.Count == 3 && view.Actual.Text == "Не назначено" && view.Shortcut.Text == "Ctrl+C" &&
            window.DraftItems.Children.Count == 3 && state.Assignments.Count == 0 && reads == 1, "preview never writes or rereads");
        Verify(view.SuperA!.Expected.Assignments.SequenceEqual([new Assignment(233, 7, 0x06E0)]),
            "Super B and K1 drafts stay outside the Super A plan");
        await Shot("dark");
        var key = view.Keys[233];
        var surface = (FrameworkElement)window.Content;
        surface.Measure(new Size(1340, 778));
        surface.Arrange(new Rect(0, 0, 1340, 778));
        surface.UpdateLayout();
        var center = key.TranslatePoint(new Point(key.Width / 2, key.Height / 2), surface);
        // The window itself is hidden. Skip collapsed pages, which keep their previous drawing.
        DependencyObject? hit = null;
        VisualTreeHelper.HitTest(surface,
            node => node is UIElement { Visibility: not Visibility.Visible } or UIElement { IsHitTestVisible: false }
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue,
            result => { hit = result.VisualHit; return HitTestResultBehavior.Stop; }, new PointHitTestParameters(center));
        Verify(key.IsEnabled && hit == key, "Super A visual hit lands on the button after visiting Device");
        window.ShowSettings();
        window.maintenance!.ThemeChoice.SelectedIndex = 1 - window.maintenance.ThemeChoice.SelectedIndex;
        await Shot("light");
        Click(window.DeviceButton);
        Verify(window.Keyboard.Source == artwork && view.Changes.Count == 3, "device artwork ignores selection, theme and draft");
        await Shot("device-light");
        Click(window.KeyboardButton);
        Click(view.Fold);
        Verify(prefs.ExternalCollapsed && !prefs.Dark && view.Modules.Visibility == Visibility.Collapsed &&
            view.Changes.ContainsKey(240), "collapsing K1-K8 preserves edits and saves local preference");
        await Shot("compact", 800, 570);
        var scroll = (ScrollViewer)view.Content;
        surface.Measure(new Size(800, 570));
        surface.Arrange(new Rect(0, 0, 800, 570));
        surface.UpdateLayout();
        scroll.ScrollToEnd();
        surface.UpdateLayout();
        var bottom = view.F4Lock.TranslatePoint(new Point(view.F4Lock.ActualWidth, view.F4Lock.ActualHeight), scroll);
        Verify(bottom.Y <= scroll.ActualHeight && bottom.X <= scroll.ActualWidth &&
            view.SaveKey.TranslatePoint(new Point(), scroll).Y >= 0, "USB controls fit the scrolled compact window");
        await Shot("compact-usb", 800, 570);
        scroll.ScrollToTop();
        await window.LoadAsync(true, manual: true);
        Verify((await history.ListAsync()).First().Copy!.State.Assignments.Count == 0 &&
            view.Changes.Count == 3, "manual backup excludes all draft assignments");
        window.ShowSettings();
        window.maintenance!.LanguageChoice.SelectedIndex = 1 - window.maintenance.LanguageChoice.SelectedIndex;
        Click(window.DeviceButton);
        Verify(view.Visibility == Visibility.Collapsed && window.DevicePanel.Visibility == Visibility.Visible &&
            window.Mappings.Items.Cast<Row>().All(r => r.Action == "Unassigned"), "original data stays separate from edits");
        await Shot("device", 800, 570);
        Click(window.KeyboardButton);
        Click(view.Undo);
        Verify(view.Changes.Count == 2 && view.SuperA == null && !view.Changes.ContainsKey(233) && view.Actual.Text == "Unassigned",
            "language, navigation and selective undo");
        Click(view.Fold);
        await window.LoadAsync(true);
        Verify(view.Changes.Count == 2 && view.Modules.Visibility == Visibility.Visible, "refresh keeps edits");
        Click(window.ClearDraft);
        Verify(view.Changes.Count == 0 && !view.Undo.IsEnabled, "undo all");
        state = Sample(true);
        await window.LoadAsync(true);
        Click(view.Keys[232]);
        Verify(view.UsbMacro.IsEnabled, "USB macro editor enabled for free Super B");
        bool asked = false;
        var f13Macro = HardwareMacro.Create(232, "F13", 1, [MacroEvent.Key(104, true), MacroEvent.Key(104, false)]);
        await window.ChangeUsbAsync(null, prompt => { asked = prompt.Contains("Super B") && prompt.Contains("F13"); return false; },
            _ => throw new Exception("macro write on cancellation"), new(232, null) { Macro = f13Macro });
        Verify(asked, "USB macro confirmation identifies slot and name");
        Pick(233, "▶Ⅱ");
        Verify(!view.UsbMacro.IsEnabled, "occupied mapping blocks macro");
        Verify(view.SaveKey.IsEnabled && view.SuperA?.After == new Assignment(233, 12, 0xCD) &&
            view.WinLock.IsEnabled && view.WinLock.Tag is "On" &&
            view.TabLock.Tag is "Off" && view.F4Lock.Tag is "On",
            "media code and live USB lock states");
        Pick(233, "RMB");
        Verify(view.SuperA?.After == new Assignment(233, 1, 2), "mouse button mapping");
        Pick(233, "↺");
        Verify(view.SuperA is { After: null } && view.SaveKey.IsEnabled, "reset occupied slot");
        Click(view.Choose);
        view.Modifier.SelectedIndex = 2;
        view.ComboKey.SelectedIndex = 0;
        Click(view.AddCombo);
        Verify(view.SuperA?.After == new Assignment(233, 7, 0x04E2), "custom Alt+A combination");
        Pick(240, "F13");
        Verify(!view.SaveKey.IsEnabled, "external buttons stay draft only");
        Pick(233, "F14");
        var pendingPath = Path.Combine(history.Folder, "Manager.pending");
        await File.WriteAllTextAsync(pendingPath, "{}");
        await window.LoadAsync(true);
        Verify(view.RestoreUsb.IsEnabled && !view.SaveKey.IsEnabled && !view.WinLock.IsEnabled,
            "pending journal offers explicit recovery and blocks all new edits");
        File.Delete(pendingPath);
        await window.LoadAsync(true);
        int confirmations = 0;
        foreach (byte bit in new byte[] { 0, 1, 2, 4 })
            await window.ChangeUsbAsync(bit, prompt => { confirmations++; return false; },
                _ => throw new Exception("write on cancellation"));
        Verify(confirmations == 4 && view.SaveKey.IsEnabled, "all changes require explicit confirmation");
        await window.ChangeUsbAsync(0, prompt => prompt.Contains("Super A") && prompt.Contains("F14"), edit =>
        {
            Verify(edit == new UsbChange(233, new(233, 7, 0x6900)) && !view.SaveKey.IsEnabled,
                "confirmed editor change only sends selected key");
            return Task.FromResult(state = Sample(true, 0x6900));
        });
        Verify(view.Changes.Keys.SequenceEqual(new byte[] { 240 }) && !view.SaveKey.IsEnabled,
            "verified save preserves other draft keys");
        Click(window.ClearDraft);
        state = Sample(true);
        await window.LoadAsync(true);
        view.Actions.IsChecked = true;
        Click(view.Keys[4]);
        Verify(view.Actual.Text == "Play / pause" && view.Keys[233].ToolTip.ToString()!.Contains("L Ctrl + C"),
            "live custom mappings on normal and Super keys");
        Click(view.Keys[RetroLayout.Fn]);
        Verify(!view.Choose.IsEnabled, "fixed control cannot be remapped");
        Pick(4, "Ctrl+X");
        Verify(view.PlanFor(4) is { Before.Type: 12, After.Value: 0x1BE0 } ordinary &&
            ordinary.Expected.Assignments[0] == state.Assignments[0] &&
            Hint(4) == "A · Play / pause → L Ctrl + X", "ordinary key plans preserve Super A and show the original media action");
        await Shot("assignments", 1040, 685);
        int beforePreview = reads;
        Pick(233, "F13");
        var plan = view.SuperA!;
        Verify(view.DraftLabel.Text == "Draft · USB untested" &&
            plan.Before == new Assignment(233, 7, 0x06E0) && plan.Expected.Profile == "Work" &&
            plan.Expected.Locks == 5 && plan.Expected.Assignments.SequenceEqual(
                [new Assignment(233, 7, 0x6800), new Assignment(4, 12, 0xCD)]) &&
            Hint(233) == "Super A · L Ctrl + C → F13" && state.Assignments[0] == plan.Before &&
            state.Responses.SequenceEqual(Sample(true).Responses), "English preview preserves ordinary A, locks, name and reports");
        var simulated = new DraftSimulation(device);
        var isolated = new BackupHistory(Path.Combine(history.Folder, "Trial"));
        int copies = (await history.ListAsync()).Count;
        Verify(await new KeyMappingTrial(plan, isolated, simulated).RunAsync() == TrialResult.Restored &&
            simulated.State.Responses.SequenceEqual(state.Responses) && view.Changes.Count == 2 &&
            (await isolated.ListAsync()).Count == 2 && (await history.ListAsync()).Count == copies &&
            reads == beforePreview, "trial from the editor leaves the window, its reader and backup history untouched");
        Pick(233, "Ctrl+C");
        Verify(view.SuperA == null && view.Changes.Keys.SequenceEqual(new byte[] { 4 }) &&
            !view.Undo.IsEnabled && reads == beforePreview, "selecting the original Super A action removes only its difference");
        Pick(233, "F13");
        devices = [];
        await window.LoadAsync(false);
        Verify(window.Keyboard.Opacity < 1, "disconnected illustration is dimmed");
        Verify(!view.Choose.IsEnabled && view.Changes.Count == 0 && view.SuperA == null && view.PlanFor(4) == null &&
            view.Actual.Text == "No data" &&
            !view.Keys[233].ToolTip.ToString()!.Contains("Ctrl"), "unplug clears mappings and draft");
        window.Close();
    }
}
