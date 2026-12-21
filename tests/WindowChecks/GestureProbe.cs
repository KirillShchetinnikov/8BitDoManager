#if GESTURE_PROBE
using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

internal static class GestureProbe
{
    internal static async Task RunAsync()
    {
        var device = WindowsHid.Discover().Single(d => d.CanRead && !d.IsReceiver);
        var original = await WindowsHid.ReadAsync(device, default);
        if (!UsbSettings.Supported(device, original)) throw new InvalidDataException("Profile not supported.");
        var root = new BackupHistory("Backups");
        if (File.Exists(Path.Combine(root.Folder, "SuperA", "SuperA.pending")) || new UsbSettings(root).NeedsRecovery)
            throw new InvalidDataException("Unfinished operation.");
        UsbSettings Session(string name) => new(new BackupHistory(Path.Combine(root.Folder, "Gestures", name)));
        var first = Session("A");
        var second = Session("B");
        bool recovering = first.NeedsRecovery || second.NeedsRecovery;
        if (!recovering && original.Assignments.Any(a => a.Key is Keys108.SuperA or Keys108.SuperB ||
            a is { Type: 7, Value: 0x6800 or 0x6900 })) throw new InvalidDataException("A, B and F13/F14 must be free.");

        var title = new TextBlock { FontSize = 23, FontWeight = FontWeights.Bold, Text = "Retro 108   ·   Super A + Super B" };
        var info = new TextBlock { FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 16) };
        var status = new TextBlock { FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 18) };
        var button = new Button { Height = 48, FontSize = 16 };
        var box = new StackPanel { Margin = new Thickness(25), Children = { title, info, status, button } };
        var window = new Window { Title = "8BitDo Manager · Проверка USB", Width = 595, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = box, Topmost = true };
        bool locked = false;
        window.Closing += (_, e) => e.Cancel = locked;
        var done = new TaskCompletionSource();
        window.Closed += (_, _) => done.TrySetResult();
        var lighting = new KeyLighting(null) { Foreground = false };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        HashSet<Press> observed = [];
        HashSet<int> seen = [];
        var gestures = new Presses(_ => true, t =>
        {
            if (observed.Add(t.Press)) Console.WriteLine($"PASS {t.Press}");
            status.Text = $"F13 {(seen.Contains(13) ? "✓" : "—")}    F14 {(seen.Contains(14) ? "✓" : "—")}    Проверено {observed.Count}/6\n" +
                string.Join("   ", observed.Select(p => new[] { "Одиночное", "Двойное", "Долгое", "Удержание", "Отпускание", "Вместе" }[(int)p]));
        });
        timer.Tick += (_, _) => gestures.Tick(Environment.TickCount64);
        lighting.FunctionKey += (key, down) =>
        {
            if (!timer.IsEnabled || key is not (13 or 14)) return;
            if (down && seen.Add(key)) Console.WriteLine($"PASS Retro 108 F{key}");
            gestures.Input(key, down, Environment.TickCount64);
        };
        window.Show();
        var source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source.AddHook((nint hwnd, int msg, nint w, nint l, ref bool handled) =>
        {
            if (msg == 0xFF) lighting.Receive(l);
            return 0;
        });
        if (!recovering && !lighting.Enable(source.Handle, device, true)) throw new IOException("Raw Input registration failed.");
        info.Text = recovering ? "Незавершённая проба. Погасите ♥ перед возвратом." :
            "Погасите индикатор ♥. Временно назначим F13 на Super A и F14 на Super B. Перед каждым изменением сохраним копию. До начала можно закрыть окно.";
        button.Content = recovering ? "♥ погашен · Восстановить" : "♥ погашен · Начать";
        async Task<KeyboardState> Apply(UsbSettings settings, KeyboardState baseline, byte key, uint action)
        {
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            return await settings.RunAsync(device, baseline, new(key, new(key, 7, action)), stream, WindowsHid.Discover, default, temporary: true);
        }
        bool restore = recovering;
        button.Click += async (_, _) =>
        {
            locked = true;
            button.IsEnabled = false;
            try
            {
                if (!restore)
                {
                    restore = true;
                    info.Text = "Сверяем профиль и назначения. Не нажимайте ♥.";
                    var one = await Apply(first, original, Keys108.SuperA, 0x6800);
                    await Apply(second, one, Keys108.SuperB, 0x6900);
                    Console.WriteLine("READY F13 + F14");
                    info.Text = "Включите ♥. Между пунктами делайте паузу в секунду.\n\n1. Нажмите Super A один раз.\n2. Быстро нажмите Super A дважды.\n3. Зажмите Super B на секунду и отпустите.\n4. Нажмите Super A и Super B вместе.\n\nЗатем погасите ♥ и нажмите кнопку ниже.";
                    button.Content = "♥ погашен · Вернуть настройки и закрыть";
                    timer.Start();
                }
                else
                {
                    timer.Stop();
                    lighting.Disable();
                    info.Text = "Возвращаем настройки. Не нажимайте ♥.";
                    foreach (var session in new[] { second, first })
                        if (session.NeedsRecovery)
                            await session.RestoreAsync(device, await WindowsHid.ReadAsync(device, default), default);
                    await Task.Delay(800);
                    var final = await WindowsHid.ReadAsync(device, default);
                    if (!recovering && (final.Firmware != original.Firmware || BackupComparison.Differences(original, final).Any()))
                        throw new InvalidDataException("Final profile mismatch.");
                    Console.WriteLine($"RESTORED verified. Keys {seen.Count}/2, gestures {observed.Count}/6");
                    locked = false;
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex.Message);
                info.Text = "Проверьте кабель и погасите ♥. " + ex.Message;
                button.Content = "♥ погашен · Проверить возврат";
                locked = first.NeedsRecovery || second.NeedsRecovery;
            }
            finally { button.IsEnabled = true; }
        };
        await done.Task;
        lighting.Disable();
    }
}
#endif
