using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

internal static partial class Program
{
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
        await window.LoadAsync(true);
        Verify(view.Visibility == Visibility.Visible && view.Keys.Count == 116 && view.Selected == 233 &&
            view.Actual.Text == "Не назначено" && view.Choose.IsEnabled, "keyboard page with read-only live assignments");
        var lighting = new KeyLighting(view);
        Verify(KeyLighting.IsRetro(device.Path) && !KeyLighting.IsRetro(device.Path.Replace("5209", "520a")),
            "lighting accepts only the wired Retro 108");
        Verify(lighting.Enable(source.Handle), "foreground Raw Input registration");
        lighting.Show(0x11, 0, 0x57);
        lighting.Show(0x11, 0, 0x57);
        lighting.Show(0x1C, 2, 0x0D);
        Verify(view.Keys[26].Held && view.Keys[88].Held && !view.Keys[40].Held && view.Selected == 233,
            "simulated W and keypad Enter do not change selection");
        lighting.Show(0x11, 1, 0x57);
        Verify(!view.Keys[26].Held && view.Keys[88].Held, "key release after auto repeat");
        lighting.Disable();
        Verify(view.Keys.Values.All(k => !k.Held) && KeyLighting.Usage(0x1D, 2, 0) == 228 &&
            KeyLighting.Usage(0x48, 0, 0) == 96 && KeyLighting.Usage(0x48, 2, 0) == 82 &&
            KeyLighting.Usage(0xFF, 0, 0) == 0, "focus loss clears keys and extended codes stay distinct");
        Pick(233, "Ctrl+C");
        Pick(232, "Ctrl+V");
        Pick(240, "F13");
        Click(view.Keys[233]);
        Verify(view.Changes.Count == 3 && view.Actual.Text == "Не назначено" && view.Shortcut.Text == "Ctrl+C" &&
            window.DraftItems.Children.Count == 3 && state.Assignments.Count == 0 && reads == 1, "preview never writes or rereads");
        await Shot("dark");
        var key = view.Keys[233];
        var surface = (FrameworkElement)window.Content;
        surface.Measure(new Size(1340, 778));
        surface.Arrange(new Rect(0, 0, 1340, 778));
        surface.UpdateLayout();
        var center = key.TranslatePoint(new Point(key.Width / 2, key.Height / 2), surface);
        // The window remains hidden. InputHitTest skips hidden windows, so check the visual at the hit point.
        Verify(key.IsEnabled && key.IsHitTestVisible &&
            System.Windows.Media.VisualTreeHelper.HitTest(surface, center)?.VisualHit == key,
            "Super A visual hit lands on the button");
        Click(window.ThemeButton);
        await Shot("light");
        Click(view.Fold);
        Verify(prefs.ExternalCollapsed && !prefs.Dark && view.Modules.Visibility == Visibility.Collapsed &&
            view.Changes.ContainsKey(240), "collapsing K1-K8 preserves edits and saves local preference");
        await Shot("compact", 800, 570);
        await window.LoadAsync(true, manual: true);
        Verify((await history.ListAsync()).First().Copy!.State.Assignments.Count == 0 &&
            view.Changes.Count == 3, "manual backup excludes all draft assignments");
        Click(window.LanguageButton);
        Click(window.DeviceButton);
        Verify(view.Visibility == Visibility.Collapsed && window.DevicePanel.Visibility == Visibility.Visible &&
            window.Mappings.Items.Cast<Row>().All(r => r.Action == "Unassigned"), "original data stays separate from edits");
        await Shot("device", 800, 570);
        Click(window.KeyboardButton);
        Click(view.Undo);
        Verify(view.Changes.Count == 2 && !view.Changes.ContainsKey(233) && view.Actual.Text == "Unassigned",
            "language, navigation and selective undo");
        Click(view.Fold);
        await window.LoadAsync(true);
        Verify(view.Changes.Count == 2 && view.Modules.Visibility == Visibility.Visible, "refresh keeps edits");
        Click(window.ClearDraft);
        Verify(view.Changes.Count == 0 && !view.Undo.IsEnabled, "undo all");
        state = Sample(true);
        await window.LoadAsync(true);
        view.Actions.IsChecked = true;
        Click(view.Keys[4]);
        Verify(view.Actual.Text == "Play / pause" && view.Keys[233].ToolTip.ToString()!.Contains("L Ctrl + C"),
            "live custom mappings on normal and Super keys");
        Click(view.Keys[RetroLayout.Fn]);
        Verify(!view.Choose.IsEnabled, "fixed control cannot be remapped");
        Pick(4, "Ctrl+X");
        await Shot("assignments", 1040, 685);
        devices = [];
        await window.LoadAsync(false);
        Verify(!view.Choose.IsEnabled && view.Changes.Count == 0 && view.Actual.Text == "No data" &&
            !view.Keys[233].ToolTip.ToString()!.Contains("Ctrl"), "unplug clears mappings and draft");
        window.Close();
    }
}
