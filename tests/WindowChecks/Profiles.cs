using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

internal static partial class Program
{
    private static async Task ProfilesAsync(string? preview)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static async Task WaitAsync(Func<bool> ready)
        {
            for (int i = 0; i < 150 && !ready(); i++) await Task.Delay(20);
            if (!ready()) throw new TimeoutException("Profile action");
        }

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
            Click(layout.Keys[Keys108.SuperA]);
            Click(layout.Choose);
            layout.Choices.SelectedIndex = DraftAction.Choices.ToList().FindIndex(a => a.Shortcut == "F13");
            layout.Choices.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            var view = window.Profiles;
            Click(window.ProfilesButton);
            await WaitAsync(() => view.NewButton.IsEnabled);
            Verify(view.Visibility == Visibility.Visible && view.Sources.Items.Count == 2 &&
                view.Sources.SelectedIndex == 0 && !view.CreateButton.IsEnabled && view.Mappings.Items.Count == 2 &&
                view.Locks.Text.Contains("Alt+F4") && view.Origin.Text.Contains("Work"),
                "profile preview shows the last reading before creation");
            view.ProfileName.Text = "   ";
            Verify(!view.CreateButton.IsEnabled, "blank name rejected in the editor");
            view.ProfileName.Text = "Основной";
            Verify(view.CreateButton.IsEnabled && layout.SuperA?.After?.Value == 0x6800, "valid name with a separate Super A draft");
            if (preview != null) await RenderWindowAsync(window, preview, "new-profile", 1260, 743);
            Click(view.CreateButton);
            await WaitAsync(() => view.Saved.Items.Count == 1 && view.NewButton.IsEnabled);
            var local = (await store.ListAsync()).Single().Profile!;
            Verify(local.Name == "Основной" && local.Settings.Assignments.Single(a => a.Key == 233).Value == 0x06E0 &&
                local.Settings.Locks == 5 && view.Heading.Text == local.Name && view.Feedback.Text.Contains("сохранён") &&
                reads == 1 && window.Profile.Text == "Work" && layout.SuperA?.After?.Value == 0x6800 &&
                (await history.ListAsync()).Count == 1 && (await history.LatestProfileAsync())!.State.Profile == "Work",
                "create from actual settings without changing live data, cache, history or draft");
            Click(window.LanguageButton);
            Click(window.ThemeButton);
            Verify(view.Heading.Text == "Основной" && view.Origin.Text.Contains("Original") &&
                view.Locks.Text.Contains("Locks"), "changing language keeps the selected local profile");
            Verify(view.NameCheck.Visibility == Visibility.Visible && view.CheckDetail.Text.Contains("Renaming") &&
                reads == 1, "an existing USB name cannot be overwritten from the saved profile");
            if (preview != null) await RenderWindowAsync(window, preview, "saved-profile", 820, 570);
            Click(view.NewButton);
            Verify(view.NameCheck.Visibility == Visibility.Collapsed, "comparison belongs to saved profiles only");
            view.ProfileName.Text = "Основной";
            Verify(!view.CreateButton.IsEnabled && view.NameHint.Text.Contains("already"), "duplicate name explained before saving");
            if (preview != null) await RenderWindowAsync(window, preview, "duplicate-profile", 820, 570);
            view.ProfileName.Text = "Игры";
            state = Sample(false);
            await window.LoadAsync(true);
            Verify(view.Sources.SelectedIndex == -1 && !view.CreateButton.IsEnabled && view.ProfileName.Text == "Игры",
                "a changed keyboard cannot silently replace the source");
            view.Sources.SelectedIndex = 0;
            await view.CreateAsync();
            Verify(view.Saved.Items.Count == 2 && view.Heading.Text == "Игры" && view.Mappings.Items.Count == 0 &&
                window.Profile.Text == "No name", "name an empty keyboard locally");
            Verify(view.CheckDetail.Text.Contains("unnamed → “Игры”") && reads == 2,
                "shows the only difference from the latest USB reading with no extra I/O");
            if (preview != null) await RenderWindowAsync(window, preview, "ready-profile", 820, 570);
            window.Close();

            devices = [];
            window = Open();
            await window.LoadAsync(true);
            view = window.Profiles;
            Click(window.ProfilesButton);
            await WaitAsync(() => view.NewButton.IsEnabled);
            view.Saved.SelectedIndex = 1;
            Verify(view.Saved.Items.Count == 2 && view.Heading.Text == "Основной" && view.Mappings.Items.Count == 2,
                "saved profiles are readable offline after restarting");
            Verify(view.CheckDetail.Text.Contains("F5"), "no USB comparison from cache while offline");
            Click(view.NewButton);
            view.ProfileName.Text = "Копия";
            Verify(!view.CreateButton.IsEnabled, "offline requires explicit source selection");
            view.Sources.SelectedIndex = 1;
            await view.CreateAsync();
            Verify(view.Heading.Text == "Копия" && view.Origin.Text.Contains("Work") && reads == 2,
                "create from verified history without a keyboard");

            var receiver = usb with { Product = 0x520a, Revision = 0x108, Path = @"\\?\hid#vid_2dc8&pid_520a&mi_01#test" };
            var original = Sample(true);
            string[] frames = [original.Responses[^1], .. original.Responses.SkipLast(3)];
            frames[3] = "5482F0" + frames[3][6..];
            var radio = original with { Firmware = null, Responses = frames, MacroKeys = [240] };
            var file = Path.Combine(temp.FullName, "radio.8bd.json");
            await BackupFile.SaveAsync(file, Backup.Capture(receiver, radio, DateTimeOffset.UtcNow, false));
            await window.Backups.OpenAsync(file);
            Click(window.ProfilesButton);
            await WaitAsync(() => view.NewButton.IsEnabled);
            Click(view.NewButton);
            view.Sources.SelectedIndex = 0;
            view.ProfileName.Text = "С макросом";
            Verify(view.SourceInfo.Text.Contains("2,4") && view.Macros.Text.Contains("K1") &&
                view.Warning.Visibility == Visibility.Visible, "external receiver source explains macro limitations");
            if (preview != null) await RenderWindowAsync(window, preview, "macro-profile", 820, 570);
            await view.CreateAsync();
            Verify(view.Heading.Text == "С макросом" && (await store.ListAsync())[0].Profile!.Settings.MacroKeys.Single() == 240,
                "macro keys survive profile creation from an external backup");
            Verify(view.CheckDetail.Text.Contains("проводной"), "receiver capture remains view-only for USB naming");
            Click(view.NewButton);
            view.ProfileName.Text = "Другой";
            File.Delete(file);
            await BackupFile.SaveAsync(file, Backup.Capture(usb, state, DateTimeOffset.UtcNow, false));
            await view.CreateAsync();
            Verify(view.Feedback.Text.Contains("Не удалось") && view.Saved.Items.Count == 4 && reads == 2 &&
                view.ProfileName.Text == "Другой", "replaced file cannot change saved settings behind the preview");
            view.Saved.SelectedIndex = 2;
            devices = [usb, usb with { Path = usb.Path + "2" }];
            await window.LoadAsync(true);
            Verify(view.Heading.Text == "Игры" && view.CheckDetail.Text.Contains("одну Retro"),
                "ambiguous USB connection never shows a matching name plan");
            devices = [usb];
            state = Sample(true);
            await window.LoadAsync(true);
            Verify(view.CheckDetail.Text.Contains("отличаются"), "manual refresh detects mapping and lock changes");
            state = Sample(false);
            await window.LoadAsync(true);
            Verify(view.CheckDetail.Text.Contains("без имени → «Игры»"), "fresh USB match clears the stale warning");
            if (preview != null) await RenderWindowAsync(window, preview, "compare-profile", 1260, 743);
            var reports = state.Responses.ToArray();
            reports[0] = "54800800041804330440044B" + new string('0', 42);
            state = state with { Profile = "Игры", Responses = reports };
            await window.LoadAsync(true);
            Verify(view.CheckDetail.Text.Contains("Имя и настройки совпадают") &&
                view.CheckDetail.Text.Contains("неизвестно") && reads == 6,
                "USB name matches without inferring the physical switch or rereading");
            window.Close();
        }
        finally { temp.Delete(recursive: true); }
    }
}
