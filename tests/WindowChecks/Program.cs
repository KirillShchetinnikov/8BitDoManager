using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
#if GESTURE_PROBE
                if (args is ["--gesture-usb"])
                {
                    await GestureProbe.RunAsync();
                    app.Shutdown(0);
                    return;
                }
#endif
                if (args is ["--resources" or "--resources-software" or "--resources-default"])
                    await ResourceChecks(args[0] == "--resources-default");
                else if (args is ["--online-release"])
                {
                    using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
                    var release = await new Updates(client).LatestAsync(default);
                    Console.WriteLine(release == null ? "GitHub latest: unavailable" :
                        $"GitHub latest: {release.Version} ({release.Page})");
                }
                else if (args is ["--online-catalog"]) await OnlineCatalogCheck();
                else if (args is ["--maintenance-preview", var outputFolder]) await MaintenancePreview(outputFolder);
                else if (args is ["--layer-usb"]) await LayerTestAsync();
                else if (args is ["--test-keys-usb"]) await PhysicalTestAsync();
                else if (args is ["--wheel-usb"]) await WheelProbe.RunAsync();
                else if (args is ["--dpi"]) DpiChecks();
                else if (args is ["--chrome"]) await ChromeAsync();
                else if (args is ["--audio-read"])
                {
                    Console.WriteLine($"Playback: {SystemAudio.Count(0)}, capture: {SystemAudio.Count(1)}");
                    if (SystemAudio.Count(1) > 0) { _ = SystemAudio.Muted(); Console.WriteLine("Read mute state"); }
                }
                else if (args is ["--diagnostics-preview", var destination]) await DiagnosticsAsync(destination);
                else if (args is ["--preview", var folder]) await PreviewAsync(folder);
                else if (args is ["--profiles-preview", var profiles]) await ProfilesAsync(profiles);
                else
                {
                    await MaintenanceChecks();
                    BatteryChecks();
                    await DiagnosticsAsync(null);
                    KeyTestChecks();
                    PressChecks();
                    await SoftwareChecks();
                    await ActionEditorChecks(args is ["--keyboard-preview", var shots] ? shots : null);
                    LayoutChecks();
                    await KeyboardAsync(args is ["--keyboard-preview", var output] ? output : null);
                    await OfflineAsync();
                    await WirelessAsync(args is ["--cache-preview", var cacheFolder] ? cacheFolder : null);
                    await BackupsAsync(args is ["--backup-preview", var location] ? location : null);
                    await ProfilesAsync(null);
                }
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        });
        return app.Run();
    }

    private static async Task DiagnosticsAsync(string? folder)
    {
        foreach (bool dark in new[] { false, true })
        {
            var window = new MainWindow(new(Dark: dark, English: dark), () => [], (_, _) => throw new Exception());
            new WindowInteropHelper(window).EnsureHandle();
            window.Width = dark ? 1340 : 820;
            window.Height = dark ? 778 : 620;
            await window.LoadAsync(true);
            window.DiagnosticsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Verify(window.Diagnostics.Visibility == Visibility.Visible && !window.TestToggle.IsEnabled &&
                window.TestBoard.Children.Count == 116 && window.PowerBar.Value == 0 &&
                window.PowerTitle.Text.Contains(dark ? "unknown" : "неизвестно"), "offline diagnostics and battery");
            if (folder != null)
                await RenderWindowAsync(window, folder, dark ? "dark" : "compact", (int)window.Width, (int)window.Height);
            window.Close();
        }
    }

    private static void BatteryChecks()
    {
        var temp = Directory.CreateTempSubdirectory("8bd-battery-");
        try
        {
            string path = Path.Combine(temp.FullName, "Battery.json");
            using var full = MainWindow.LevelIcon(100);
            using var low = MainWindow.LevelIcon(15);
            Verify(full.Width == 32 && low.Height == 32, "numeric battery icons");
            var log = new BatteryLog(path);
            var first = new PowerSample(DateTimeOffset.UtcNow, "Bluetooth", 20, ChargeState.Discharging);
            var cable = new PowerSample(first.Time.AddMinutes(5), "USB", 23, ChargeState.Unknown, 1);
            Verify(BatteryLog.Difference(first, cable) == 3 &&
                BatteryLog.Difference(cable with { Link = "2.4 GHz" }, first with { Time = cable.Time }) == 3 &&
                BatteryLog.Difference(cable, first) == null && BatteryLog.Difference(first, first) == null &&
                BatteryLog.Difference(first, cable with { Time = cable.Time.AddSeconds(1) }) == null,
                "HID minus Bluetooth only for close ordered samples");
            Verify(log.Add(first) && !log.Add(first) && log.Rows.Count == 1, "low battery notification once");
            Verify(!log.Add(first with { Level = 24 }) && !log.Add(first) &&
                !log.Add(first with { Level = 25 }) && !log.Add(first with { Charge = ChargeState.Charging }) &&
                log.Add(first), "charge suppression and hysteresis");
            log.Add(first with { Time = first.Time.AddHours(1) });
            Verify(new BatteryLog(path).Rows.SequenceEqual(log.Rows) && log.Rows.Count == 7, "hourly history survives restart");
            File.WriteAllText(path, "[null]");
            Verify(new BatteryLog(path).Failed, "invalid battery history isolated");
        }
        finally { temp.Delete(true); }
    }

    private static void KeyTestChecks()
    {
        var test = new KeyTest();
        test.Input(4, 30, 0, 65, 0);
        Verify(!test.Input(4, 30, 0, 65, 2), "ignore typematic");
        test.Input(228, 29, 2, 17, 11);
        Verify(test.Peak == 2 && test.Interval == 11 && test.Last.Contains("E0 1D"), "chord and extended scan");
        test.Input(4, 30, 1, 65, 12);
        test.Input(4, 30, 0, 65, 31);
        Verify(test.Bounce[4] == 1 && test.Seen.Count == 2, "possible chatter");
        var last = test.Last;
        test.Pause();
        Verify(test.Last == last && test.Interval == 19 && test.Held.Count == 0,
            "focus loss preserves the last transition and interval");
        test.Input(4, 30, 0, 65, 32);
        Verify(test.Interval == null && test.Held.Count == 1 && test.Bounce[4] == 1, "pause clears timing and held keys");
    }

    private static void Verify(bool result, string title)
    {
        if (!result) throw new Exception(title);
        Console.WriteLine($"PASS {title}");
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    private static extern bool PostMessage(nint hwnd, int message, nint wParam, nint lParam);

    private static async Task DeviceChangedAsync(nint hwnd, Func<bool> completed)
    {
        // A composite USB keyboard produces several notifications. Only target this test window.
        for (int i = 0; i < 3; i++)
            if (!PostMessage(hwnd, 0x0219, 7, 0)) throw new Exception("WM_DEVICECHANGE");
        for (int i = 0; i < 100 && !completed(); i++) await Task.Delay(25);
        if (!completed()) throw new TimeoutException("WM_DEVICECHANGE");
    }

    private static async Task OfflineAsync()
    {
        var keyboard = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
        HidDevice[] devices = [];
        int reads = 0;
        bool fail = false;
        Task<KeyboardState> Read(HidDevice _, CancellationToken token)
        {
            reads++;
            if (fail) throw new IOException("Unplugged");
            return Task.FromResult(new KeyboardState("Игры", 5,
                [new(233, 7, 0x06E0), new(4, 12, 0xCD)], [240], "1.1.5r", 100));
        }

        var window = new MainWindow(new(), () => devices, Read);
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        await window.LoadAsync(true);
        Verify(window.Mappings.Items.Count == 0 && reads == 0, "no stale data before connection");
        devices = [keyboard with { Product = 0x520A }];
        await window.LoadAsync(false);
        Verify(window.Alert.Visibility == Visibility.Visible && reads == 0, "unknown receiver interface is detect-only");
        Verify(window.Keyboard.Visibility == Visibility.Hidden, "other products do not show the USB Retro 108 illustration");
        devices = [keyboard];
        await window.LoadAsync(false);
        Verify(window.Mappings.Items.Count == 10 && window.Profile.Text == "Игры" &&
            window.Macros.Text == "K1" && window.Locks.Text == "Win, Alt+F4", "connect and read summary");
        window.DiagnosticsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Verify(!window.IsActive && !window.TestHint.Text.Contains("Подключите"),
            "inactive diagnostics distinguish a connected keyboard from a disconnected one");
        window.DeviceButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var rows = window.Mappings.ItemsSource;
        await window.LoadAsync(false);
        Verify(reads == 1 && window.Mappings.ItemsSource == rows, "unchanged keyboard keeps the mapping list");
        window.All.IsChecked = true;
        Verify(window.Mappings.Items.Count == 11 && ((Row)window.Mappings.Items[0]).Action == "L Ctrl + C",
            "all mappings include ordinary keys and extra buttons");
        fail = true;
        await window.LoadAsync(true);
        Verify(window.Alert.Visibility == Visibility.Visible && window.Mappings.Items.Count == 0 &&
            window.Profile.Text == "Игры" && window.ProfileLabel.Text.Contains("Последнее") && window.RefreshButton.IsEnabled, "failed refresh discards stale state");
        devices = [];
        await DeviceChangedAsync(hwnd, () => window.Status.Text == "Устройство не найдено");
        Verify(window.Mappings.Items.Count == 0 && window.Alert.Visibility == Visibility.Collapsed, "unplug");
        devices = [keyboard];
        fail = false;
        await DeviceChangedAsync(hwnd, () => window.Mappings.Items.Count == 11);
        Verify(reads == 3 && window.Mappings.Items.Count == 11, "reconnect");
        PostMessage(hwnd, 0x0218, 4, 0);
        PostMessage(hwnd, 0x0218, 18, 0);
        PostMessage(hwnd, 0x0218, 7, 0);
        for (int i = 0; i < 100 && reads == 3; i++) await Task.Delay(25);
        await Task.Delay(500);
        Verify(reads == 4 && window.RefreshButton.IsEnabled, "resume rereads unchanged USB path once");
        window.Close();

        var english = new MainWindow(new(Dark: true, English: true), () => devices, Read);
        await english.LoadAsync(true);
        Verify(english.ProfileLabel.Text == "Stored profile" && english.Mappings.Items.Count == 10,
            "English dark mode");
        english.Close();
    }

    private static async Task WirelessAsync(string? previewFolder)
    {
        var usb = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
        var ble = new HidDevice(
            @"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&022dc8_PID&5209_REV&0114_1020304050AB&Col08#test",
            0x2dc8, 0x5209, 0x114, 0xff01, 1, 0, 0);
        HidDevice[] devices = [usb];
        int usbReads = 0, bleReads = 0;
        bool transientDisconnect = false;
        IReadOnlyList<HidDevice> Discover()
        {
            if (!transientDisconnect) return devices;
            transientDisconnect = false;
            return [];
        }

        var firstBluetooth = new TaskCompletionSource<BluetoothInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new MainWindow(new(), Discover, (_, _) =>
        {
            usbReads++;
            return Task.FromResult(Sample(true));
        }, save: _ => { }, readBluetooth: (device, _) =>
        {
            if (device != ble) throw new Exception("wrong Bluetooth target");
            bleReads++;
            if (bleReads == 2) throw new IOException("disconnected");
            return bleReads == 1 ? firstBluetooth.Task : Task.FromResult(new BluetoothInfo(null, 0));
        });
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        await window.LoadAsync(true);
        Verify(window.Backups.CreateButton.IsEnabled && window.Mappings.Items.Count > 0, "USB profile before Bluetooth");
        window.DiagnosticsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        Verify(!window.IsActive && !window.TestHint.Text.Contains("Подключите"),
            "inactive diagnostics distinguish a connected keyboard from a disconnected one");
        window.DeviceButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var rows = window.Mappings.ItemsSource;
        transientDisconnect = true;
        devices = [ble];
        await DeviceChangedAsync(hwnd, () => Volatile.Read(ref bleReads) == 1);
        Verify(window.Mappings.ItemsSource == rows && window.Profile.Text == "Work" &&
            window.Keyboard.Opacity == 1 && window.LayoutView.Actual.Text == "L Ctrl + C" &&
            !window.Backups.CreateButton.IsEnabled && !window.LayoutView.Choose.IsEnabled,
            "USB profile stays visible and read-only while switching to Bluetooth");
        firstBluetooth.SetResult(new("1.1.5r", 100));
        for (int i = 0; i < 100 && !window.RefreshButton.IsEnabled; i++) await Task.Delay(25);
        Verify(window.Status.Text == "Подключена по Bluetooth", "Bluetooth connection after mode switch");
        Verify(window.PowerHint.Text.Contains("2BED") && window.Profile.ToolTip?.ToString()?.Contains("♥") == true,
            "stock 1.15 explains unavailable charging and profile switch states");
        Verify(usbReads == 1 && bleReads == 1 && window.Firmware.Text.EndsWith("1.1.5r") &&
            window.Battery.Text.EndsWith("100%") && !window.Battery.Text.Contains('≈') &&
            window.LayoutView.Connection.Text.Contains("Bluetooth"), "Bluetooth firmware and measured battery");
        Verify(window.Mappings.Items.Count == 10 && window.Profile.Text == "Work" && window.Macros.Text == "Нет макросов" &&
            window.Locks.Text.Contains("Win") && !window.Backups.CreateButton.IsEnabled && !window.LayoutView.Choose.IsEnabled &&
            window.LayoutView.Actual.Text == "L Ctrl + C" && window.Empty.Visibility == Visibility.Collapsed &&
            window.CacheNote.Visibility == Visibility.Visible && window.CacheNote.Text.Contains("USB"),
            "Bluetooth shows the last USB profile for viewing only");
        await window.LoadAsync(false);
        Verify(bleReads == 1, "unchanged Bluetooth device does not poll GATT");
        await window.LoadAsync(true);
        Verify(!window.Firmware.Text.Contains("1.1.5r") && !window.Battery.Text.Contains('%') &&
            window.Alert.Visibility == Visibility.Visible && window.Mappings.Items.Count == 0 &&
            window.Profile.Text == "Work" && window.ProfileLabel.Text.Contains("Последнее"), "failed Bluetooth refresh labels last reading and clears live telemetry");
        await window.LoadAsync(true);
        window.ShowSettings();
        window.maintenance!.LanguageChoice.SelectedIndex = 1 - window.maintenance.LanguageChoice.SelectedIndex;
        Verify(window.Status.Text == "Connected via Bluetooth" && window.Battery.Text.EndsWith("0%") &&
            window.Firmware.Text.EndsWith("—") && window.LayoutView.CurrentLabel.Text == "Cached" &&
            window.Profile.Text == "Work", "partial Bluetooth data in English never borrows USB telemetry");
        devices = [];
        await window.LoadAsync(false);
        Verify(!window.LayoutView.Connection.Text.Contains("Bluetooth") && !window.Battery.Text.Contains('%') &&
            window.Mappings.Items.Count == 0 && window.ProfileLabel.Text.Contains("Last reading"),
            "Bluetooth disconnect clears the connection");
        devices = [usb];
        await window.LoadAsync(false);
        Verify(window.LayoutView.Connection.Text == "USB" && window.LayoutView.Choose.IsEnabled &&
            window.Backups.CreateButton.IsEnabled && usbReads == 2 && window.CacheNote.Visibility == Visibility.Collapsed,
            "return to wired profile");
        window.Close();

        var receiver = usb with { Product = 0x520a, Revision = 0x108, Path = @"\\?\hid#vid_2dc8&pid_520a&mi_01#test" };
        Verify(MainWindow.HidCharge(usb, "1.1.5r", 100, 1) == ChargeState.Charging &&
            MainWindow.HidCharge(usb, "1.1.5r", 100, 2) == ChargeState.Full &&
            MainWindow.HidCharge(receiver, null, 99, 0) == ChargeState.Discharging, "observed 1.15 charge transitions");
        Verify(MainWindow.HidCharge(usb, "1.1.5r", 93, 2) == ChargeState.Unknown &&
            MainWindow.HidCharge(usb, "1.1.5r", null, 1) == ChargeState.Unknown &&
            MainWindow.HidCharge(usb, "1.1.6r", 100, 1) == ChargeState.Unknown &&
            MainWindow.HidCharge(receiver, null, 100, 1) == ChargeState.Unknown &&
            MainWindow.HidCharge(receiver with { Revision = 0x109 }, null, 99, 0) == ChargeState.Unknown,
            "no extrapolation to unverified flags or firmware");
        byte flag = 1;
        var power = new MainWindow(new(), () => [usb], (_, _) => Task.FromResult(Sample(true) with
        {
            Firmware = "1.1.5r", BatteryEstimate = 100,
            Responses = ["54061A00C82D095214010064" + flag.ToString("X2") + new string('0', 40)]
        }), save: _ => { });
        await power.LoadAsync(true);
        Verify(power.PowerTitle.Text.Contains("Заряжается"), "100 percent can still be charging");
        flag = 2;
        await power.LoadAsync(true);
        Verify(power.PowerTitle.Text.Contains("Зарядка завершена"), "charge completion without percentage change");
        power.Close();
        bool reachable = true;
        var radio = new MainWindow(new(), () => [receiver], (_, _) => reachable
            ? Task.FromResult(Sample(true) with { Firmware = null, BatteryEstimate = 100 })
            : throw new ReceiverOfflineException());
        await radio.LoadAsync(true);
        Verify(radio.Status.Text.Contains("2,4 ГГц") && radio.LayoutView.Connection.Text == "2,4 ГГц" &&
            radio.Revision.Text.Contains("адаптера") && radio.Firmware.Text.EndsWith("—") &&
            radio.Alert.Visibility == Visibility.Collapsed && radio.Keyboard.Visibility == Visibility.Visible &&
            radio.Backups.CreateButton.IsEnabled && radio.LayoutView.Choose.IsEnabled, "receiver profile and adapter identity");
        reachable = false;
        await radio.LoadAsync(true);
        Verify(radio.Mappings.Items.Count == 0 && !radio.Backups.CreateButton.IsEnabled &&
            radio.Status.Text.Contains("приёмник") && radio.Alert.Text.Contains("F5"), "no stale profile when only receiver remains");
        radio.Close();
        await ProfileCacheAsync(usb, receiver, ble, previewFolder);
    }

    // Explicit, local visual check. Read the actual device without creating any backups.
    private static async Task PreviewAsync(string folder)
    {
        var devices = WindowsHid.Discover();
        var selected = devices.First(d => d.CanRead || d.IsBluetooth);
        foreach (bool dark in new[] { false, true })
        {
            var window = new MainWindow(new(Dark: dark), () => devices, WindowsHid.ReadAsync);
            await window.LoadAsync(true);
            string mode = selected.IsBluetooth ? "Bluetooth" : selected.IsReceiver ? "2,4" : "USB";
            Verify(window.LayoutView.Connection.Text.Contains(mode) && window.Alert.Visibility != Visibility.Visible,
                $"live {mode} connection");
            await RenderWindowAsync(window, folder, mode.ToLowerInvariant() + (dark ? "-dark" : "-light"), 1340, 778);
            window.DeviceButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var view = (FrameworkElement)window.Content;
            foreach (var size in new[] { new Size(1000, 770), new Size(800, 570) })
            {
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(folder, $"{(dark ? "dark" : "light")}-{size.Width}.png"));
                encoder.Save(output);
            }
            window.Close();
        }
    }
}
