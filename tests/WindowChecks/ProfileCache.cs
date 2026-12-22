using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    private static async Task ProfileCacheAsync(HidDevice usb, HidDevice receiver, HidDevice ble, string? folder)
    {
        var temp = Directory.CreateTempSubdirectory("8bd-cache-");
        try
        {
            HidDevice[] devices = [ble];
            var history = new BackupHistory(temp.FullName);
            var state = Sample(true);
            MainWindow Open() => new(new(), () => devices, (device, _) => device.CanRead
                ? Task.FromResult(state) : throw new Exception("Unexpected HID request"),
                new BackupHistory(temp.FullName), _ => { }, (_, _) => Task.FromResult(new BluetoothInfo("1.1.5r", 57)));
            var window = Open();
            await window.LoadAsync(true);
            Verify(window.CacheNote.Visibility == Visibility.Collapsed && window.Mappings.Items.Count == 0 &&
                window.Empty.Text.Contains("USB") && window.LayoutView.Actual.Text.Contains("2,4") &&
                !window.All.IsEnabled, "Bluetooth without a cache explains how to read a profile");

            var previous = Backup.Capture(usb, state, DateTimeOffset.UtcNow.AddMinutes(-1), automatic: true);
            await history.AddAsync(previous);
            devices = [usb];
            await window.LoadAsync(false);
            var latest = await history.LatestProfileAsync();
            Verify(latest!.CapturedAt > previous.CapturedAt && latest.Device.Product == usb.Product &&
                (await history.ListAsync()).Single().Copy!.CapturedAt == previous.CapturedAt,
                "repeated USB reading advances cache time only");

            // Receiver identity first, no firmware frames. K1 carries a macro.
            string[] frames = [state.Responses[^1], .. state.Responses.SkipLast(3)];
            frames[3] = "5482F0" + frames[3][6..];
            state = state with { Firmware = null, Responses = frames, MacroKeys = [240] };
            devices = [receiver];
            await window.LoadAsync(false);
            window.Close();
            var radio = (await history.ListAsync())[0].Copy!;
            string time = radio.CapturedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss");
            devices = [ble, receiver];
            window = Open();
            await window.LoadAsync(true);
            var view = window.LayoutView;
            Verify(radio.Device.Product == receiver.Product && window.CacheNote.Visibility == Visibility.Visible &&
                window.CacheNote.Text.Contains(time) && window.CacheNote.Text.Contains("2,4 ГГц") &&
                window.Profile.Text == "Work" && window.Macros.Text == "K1" && window.Battery.Text.EndsWith("57%"),
                "restart on Bluetooth shows receiver profile, local capture time and live battery");
            view.Actions.IsChecked = true;
            view.SelectKey(240);
            Verify(view.Actual.Text == "Макрос" && view.CurrentLabel.Text == "В кеше" && !view.Choose.IsEnabled &&
                !window.Backups.CreateButton.IsEnabled && view.SuperA == null, "cached macro key is view-only");
            if (folder != null) await RenderWindowAsync(window, folder, "cache-keyboard", 1340, 778);
            window.DeviceButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.All.IsChecked = true;
            Verify(window.All.IsEnabled && window.Mappings.Items.Count == 11 &&
                window.Mappings.Items.OfType<Row>().Any(r => r.Id == 240 && r.Action == "Макрос"),
                "filtering cached assignments includes ordinary keys and macros");
            window.ShowSettings();
            window.maintenance!.LanguageChoice.SelectedIndex = 1 - window.maintenance.LanguageChoice.SelectedIndex;
            window.ShowSettings();
            window.maintenance!.ThemeChoice.SelectedIndex = 1 - window.maintenance.ThemeChoice.SelectedIndex;
            await window.LoadAsync(true);
            Verify(window.CacheNote.Text.Contains("Cached profile") && window.CacheNote.Text.Contains("2.4 GHz") &&
                window.CacheNote.Text.Contains(time) && view.Actual.Text == "Macro" &&
                (await history.LatestProfileAsync())?.CapturedAt == radio.CapturedAt && (await history.ListAsync()).Count == 2,
                "Bluetooth refresh and language switch preserve capture time and history");
            if (folder != null) await RenderWindowAsync(window, folder, "cache-device", 800, 570);
            window.BackupsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 100 && window.Backups.History.Items.Count == 0; i++) await Task.Delay(20);
            Verify(window.CacheNote.Visibility == Visibility.Collapsed && !window.Backups.CreateButton.IsEnabled &&
                window.Backups.History.Items.Count == 2 && window.Backups.SelectAll.Visibility == Visibility.Collapsed,
                "cached profile is not a live backup comparison target");
            window.Close();
        }
        finally { temp.Delete(recursive: true); }
    }
}
