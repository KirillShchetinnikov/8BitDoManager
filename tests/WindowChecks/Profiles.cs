using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

internal static partial class Program
{
    private static void CheckPalette(MainWindow window, string theme)
    {
        double Luminance(string name)
        {
            var color = ((System.Windows.Media.SolidColorBrush)window.FindResource(name)).Color;
            return .2126 * color.ScR + .7152 * color.ScG + .0722 * color.ScB;
        }

        void Check(string text, string background)
        {
            var a = Luminance(text);
            var b = Luminance(background);
            Verify((Math.Max(a, b) + .05) / (Math.Min(a, b) + .05) >= 4.5,
                $"{theme} contrast {text} on {background}");
        }

        foreach (var background in new[] { "Page", "Card", "Tint" })
            foreach (var text in new[] { "Ink", "Muted", "Accent", "Online" })
                Check(text, background);
        Check("OnAccent", "Accent");
    }

    private static async Task ProfilesAsync(string? preview)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var temp = Directory.CreateTempSubdirectory("8bd-profiles-");
        try
        {
            var usb = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
            HidDevice[] devices = [usb];
            var history = new BackupHistory(Path.Combine(temp.FullName, "Backups"));
            var store = new LocalProfiles(Path.Combine(temp.FullName, "Profiles"));
            var state = Sample(true);
            int reads = 0;
            MainWindow Open() => new(new(), () => devices, (_, _) =>
            {
                reads++;
                return Task.FromResult(state);
            }, history, _ => { }, profiles: store);
            var window = Open();
            await window.LoadAsync(true);
            var source = HwndSource.FromHwnd(new WindowInteropHelper(window).EnsureHandle());
            var layout = window.LayoutView;
            var view = window.Profiles;
            Verify(window.DevicePanel.Visibility == Visibility.Visible && window.Navigation.Children.Count == 3 &&
                window.Footer.Children.Count == 1, "device opens first with four primary destinations");
            Click(window.ServiceButton);
            Verify(window.SettingsPage.Content != null && window.SettingsPage.Visibility == Visibility.Visible, "inline settings");
            if (preview != null) await RenderWindowAsync(window, preview, "settings", 1100, 670);
            var options = window.maintenance!;
            options.TrayClose.IsChecked = true;
            options.TrayIconMode.SelectedIndex = 1;
            options.Level.SelectedIndex = 2;
            options.ThemeChoice.SelectedIndex = 1;
            options.LanguageChoice.SelectedIndex = 1;
            Verify(options.ThemeChoice.SelectedItem is "Dark" && options.LanguageLabel.Text == "Language" &&
                options.TrayClose.IsChecked == true && options.TrayIconMode.SelectedItem is "Application icon" &&
                options.Level.SelectedIndex == 2, "changing language keeps theme and unsaved preferences");
            if (preview != null) await RenderWindowAsync(window, preview, "settings-dark", 920, 660);
            options.LanguageChoice.SelectedIndex = 0;
            options.Sections.SelectedItem = options.FirmwareTab;
            var picker = options.Versions;
            Verify(picker.Visibility == Visibility.Collapsed, "hide firmware selector before catalog load");
            picker.ItemsSource = new FirmwareFile[]
            {
                new(new Version(1, 15), "2026-03-31", "Improved Bluetooth wake-up.", new Uri("https://example.invalid/15"), 1, ""),
                new(new Version(1, 14), "2025-11-12", "USB fixes.", new Uri("https://example.invalid/14"), 1, "")
            };
            picker.SelectedIndex = 0;
            picker.Measure(new Size(710, 42));
            picker.Arrange(new Rect(0, 0, 710, 42));
            var popup = (System.Windows.Controls.Primitives.Popup)picker.Template.FindName("PART_Popup", picker);
            foreach (var theme in new[] { "dark", "light" })
            {
                options.ThemeChoice.SelectedIndex = theme == "dark" ? 1 : 0;
                CheckPalette(window, theme);
                var menu = view.More.ContextMenu;
                menu.Measure(new Size(400, 400));
                menu.Arrange(new Rect(menu.DesiredSize));
                Verify(menu.Background == window.FindResource("Card") && view.Rename.Foreground == window.FindResource("Ink"),
                    $"profile menu follows {theme} theme");
                foreach (var box in new[] { window.SourcePicker, layout.Modifier, layout.ComboKey, layout.WindowsProfile, view.Applications })
                {
                    box.ApplyTemplate();
                    Verify(box.Template.FindName("Field", box) is Border background && background.Background == window.FindResource("Page")
                        && box.Foreground == window.FindResource("Ink"), $"themed selector {box.Name} in {theme}");
                }
                foreach (Control control in new Control[] { view.Edit, options.Confirm, view.Default, options.TrayClose })
                {
                    control.ApplyTemplate();
                    Verify(control.Template.FindName(control is CheckBox ? "Track" : "Shape", control) is Border,
                        $"themed control {control.Name} in {theme}");
                }
                if (preview != null) await RenderWindowAsync(window, preview, "firmware-" + theme, 1100, 670);
                popup.Child.Measure(new Size(picker.ActualWidth, 260));
                popup.Child.Arrange(new Rect(popup.Child.DesiredSize));
                popup.Child.UpdateLayout();
                var row = (ComboBoxItem)picker.ItemContainerGenerator.ContainerFromIndex(0);
                Verify(row is { IsSelected: true, ActualHeight: > 24 } &&
                    ((FrameworkElement)row.Template.FindName("Check", row)).Visibility == Visibility.Visible,
                    "firmware list marks selected version in " + theme);
                if (preview != null)
                {
                    var image = new System.Windows.Media.Imaging.RenderTargetBitmap((int)popup.Child.RenderSize.Width,
                        (int)popup.Child.RenderSize.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    image.Render(popup.Child);
                    var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                    using var output = File.Create(Path.Combine(preview, "picker-" + theme + ".png"));
                    encoder.Save(output);
                }
                var field = (Border)picker.Template.FindName("Field", picker);
                Verify(field.Background == window.FindResource("Page") && picker.Foreground == window.FindResource("Ink") &&
                    ((Border)popup.Child).Background == window.FindResource("Card"), "firmware field and popup follow " + theme + " theme");
            }
            picker.SelectedIndex = 1;
            Verify(options.Download.IsEnabled && options.Notes.Text == "USB fixes.", "firmware selection updates notes");
            Click(window.ProfilesButton);
            Click(view.NewButton);
            view.ProfileName.Text = "   ";
            Verify(!view.CreateButton.IsEnabled, "blank name rejected");
            view.ProfileName.Text = "Работа";
            Verify(view.FromCurrent.IsChecked == true && view.CreateButton.IsEnabled, "create from live reading");
            if (preview != null) await RenderWindowAsync(window, preview, "new-profile", 1260, 743);
            Click(view.CreateButton);
            var file = new ActionStore(Path.Combine(store.Folder, "Unified.json"));
            var data = file.LoadLibrary()!;
            Verify(data.Hardware["Работа"].Locks == state.Locks && data.Hardware["Работа"].Assignments.SequenceEqual(state.Assignments)
                && data.Hardware["Работа"].Responses.Count == 0 && reads == 1 && (await history.ListAsync()).Count == 1,
                "create from current settings without changing live data or history");
            Click(view.NewButton);
            view.ProfileName.Text = "работа";
            Verify(!view.CreateButton.IsEnabled, "duplicate name rejected");
            devices = [];
            await window.LoadAsync(true);
            view.Standard.IsChecked = true;
            view.ProfileName.Text = "Игры";
            Click(view.CreateButton);
            Verify(view.Saved.Items.Count == 2 && view.Heading.Text == "Игры", "offline standard profile");
            if (preview != null) await RenderWindowAsync(window, preview, "saved-profile", 820, 570);
            Click(view.Edit);
            Click(layout.Keys[Keys108.SuperA]);
            Click(layout.Choose);
            layout.Choices.SelectedIndex = DraftAction.Choices.ToList().FindIndex(a => a.Shortcut == "F13");
            layout.Choices.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Verify(layout.Changes.Count == 1 && window.DraftTab.Visibility == Visibility.Visible, "offline draft");
            window.SourcePicker.SelectedIndex = 1;
            Verify(layout.Changes.Count == 0, "draft isolated");
            window.SourcePicker.SelectedIndex = 2;
            Verify(layout.Changes.Count == 1, "draft restored");
            Click(window.LocksTabButton);
            Click(layout.WinLock);
            if (preview != null) await RenderWindowAsync(window, preview, "locks", 1100, 630);
            Click(window.SaveLocal);
            var saved = file.LoadLibrary()!.Hardware["Игры"];
            Verify(saved.Locks == 1 && saved.Assignments.Single().Value == 0x6800 && reads == 1, "local lock and binding saved offline");
            Click(window.AssignmentsButton);
            layout.WindowsMode.IsChecked = true;
            Verify(layout.BindingsHost.Content != null, "inline Windows editor");
            var editor = window.bindings!;
            editor.Mode.SelectedIndex = (int)Press.Layer;
            Click(layout.Keys[26]);
            Verify(editor.LayerKey.SelectedIndex == Array.IndexOf(ActionSettings.LayerKeys, 26), "pick layer key on board");
            editor.Argument.Text = "Up";
            Click(editor.Assign);
            editor.Step.SelectedIndex = 6;
            if (preview != null)
            {
                ((ScrollViewer)layout.Content).ScrollToBottom();
                await RenderWindowAsync(window, preview, "windows", 1220, 850);
            }
            window.SourcePicker.SelectedIndex = 1;
            Verify(window.bindings!.Step.SelectedIndex == 1, "other wheel unaffected");
            window.SourcePicker.SelectedIndex = 2;
            editor = window.bindings!;
            Verify(editor.Step.SelectedIndex == 6 && editor.Settings.Rules.Length == 1, "independent Windows draft");
            Click(editor.Confirm);
            var unified = file.LoadLibrary()!;
            Verify(unified.WheelFor("Игры").Step == 7 && unified.WheelFor("Работа").Step == 2 &&
                unified.Rules.Single().Gesture == new ButtonGesture(13, Press.Layer, 26), "saved wheel and layer");
            var target = saved with { Assignments = [], Locks = 0 };
            var planned = UsbSettings.PlanLocal(usb, state, target);
            Verify(planned.Count(c => c.Key != 0 && c.Action == null) == state.Assignments.Count &&
                planned.Count(c => c.LockBit != 0) == 2, "full replacement resets absent assignments and locks");
            try
            {
                UsbSettings.PlanLocal(usb, state, target with { MacroKeys = [233] });
                throw new Exception("macro must block full application");
            }
            catch (InvalidDataException) { Verify(true, "macro blocks full profile before writing"); }
            Click(window.DeviceButton);
            window.Close();
            var again = Open();
            await again.LoadAsync(true);
            Click(again.KeyboardButton);
            Verify(again.Profiles.Saved.Items.Count == 2 && again.SourcePicker.SelectedIndex > 0, "library survives restart");
            again.Close();
        }
        finally { temp.Delete(recursive: true); }
    }
}
