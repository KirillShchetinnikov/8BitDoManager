#if KEY_USB_PROBE
using BitDo.Devices;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

// This window exists only in the opt-in USB checks build. Every step uses KeyProbe's
// original checkpoint, readback and recovery receipt. Only the expected function is registered.
internal sealed partial class SuperASeries : Window
{
    private readonly TextBlock position = new() { FontSize = 14, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock title = new() { FontSize = 29, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock steps = new() { FontSize = 18, LineHeight = 28, TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar progress = new() { Height = 6, Foreground = Brushes.SeaGreen };
    private readonly Button next = new() { Content = "Начать", MinWidth = 155, Height = 45, IsEnabled = false };
    private readonly Button stop = new() { Content = "Отмена", MinWidth = 155, Height = 45 };
    private readonly int first, last;
    private readonly BackupHistory history = new(Path.Combine("Backups", "SuperA"));
    private TaskCompletionSource<bool>? decision;
    private int current, registered;
    private nint handle;
    private bool running;
    private int result = 1;

    internal static int ShowRange(string from, string to)
    {
        static int Number(string s) => Enumerable.Range(14, 11).SingleOrDefault(i => s == $"F{i}");
        int start = Number(from), end = Number(to);
        if (start == 0 || end < start)
        {
            Console.Error.WriteLine("Нужен диапазон от F14 до F24 по возрастанию.");
            return 2;
        }
        int exitCode = 1;
        var thread = new Thread(() =>
        {
            var window = new SuperASeries(start, end);
            window.ShowDialog();
            exitCode = window.result;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exitCode;
    }

    private SuperASeries(int start, int end, bool playback = false, bool power = false)
    {
        first = start;
        last = end;
        Title = power ? "Retro 108   ·   Super B после выключения" : "Retro 108   ·   Проверка Super A по USB";
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanMinimize;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        Topmost = true;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 16;
        Background = new SolidColorBrush(Color.FromRgb(250, 247, 239));
        Foreground = new SolidColorBrush(Color.FromRgb(45, 39, 43));
        var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        Content = panel;
        panel.Children.Add(position);
        progress.Maximum = last - first + 1;
        progress.Margin = new Thickness(0, 12, 0, 17);
        panel.Children.Add(progress);
        panel.Children.Add(title);
        steps.Margin = new Thickness(0, 9, 0, 20);
        steps.MinHeight = 96;
        panel.Children.Add(steps);
        var buttons = new DockPanel();
        stop.Padding = next.Padding = new Thickness(15, 0, 15, 0);
        next.Margin = new Thickness(12, 0, 0, 0);
        next.FontWeight = FontWeights.SemiBold;
        next.Background = new SolidColorBrush(Color.FromRgb(255, 203, 125));
        buttons.Children.Add(stop);
        buttons.Children.Add(next);
        panel.Children.Add(buttons);
        panel.Children.Add(new TextBlock { Text = power ? "Отключайте USB только по подсказке в этом окне." : "Не отключайте USB до завершения проверки.", FontSize = 14,
            Margin = new Thickness(0, 18, 0, 0), Foreground = Brushes.DimGray });
        next.Click += (_, _) => Decide(true);
        stop.Click += (_, _) => { if (!running && decision == null) Close(); else Decide(false); };
        Closing += (_, e) => { if (running) e.Cancel = true; };
        if (playback) Loaded += async (_, _) => await PlaybackAsync(power);
        else Loaded += async (_, _) => await RunAsync();
    }

    private void Decide(bool advance)
    {
        var waiting = decision;
        if (waiting == null || advance && !next.IsEnabled) return;
        decision = null;
        stop.IsEnabled = next.IsEnabled = false;
        waiting.SetResult(advance);
    }

    private Task<bool> WaitAsync(bool allowNext)
    {
        decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
        stop.IsEnabled = true;
        next.IsEnabled = allowNext;
        return decision.Task;
    }

    private void Present(string heading, string message)
    {
        title.Text = heading;
        steps.Text = message;
        Console.WriteLine(heading);
    }

    private async Task RunAsync()
    {
        handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle).AddHook(OnMessage);
        position.Text = $"SUPER A     /     USB     /     F{first}–F{last}";
        Present("Проверка Super A", "Перед началом убедитесь, что Profile погашен.\nНа каждом шаге временно назначим одну F-клавишу и вернём исходное действие.");
        if (!await WaitAsync(true)) { Close(); return; }
        running = true;
        try
        {
            Present("Читаем профиль", "Оставьте Profile выключенным.");
            var device = KeyProbe.Select(WindowsHid.Discover());
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            var (_, baseline) = await new KeyProbe(device, WindowsHid.Discover, stream, history).ReadAsync(default);
            for (current = first; current <= last; current++)
            {
                position.Text = $"SUPER A     /     ШАГ {current - first + 1} ИЗ {last - first + 1}";
                Present($"Назначаем F{current}", "Пока ничего не нажимайте. Проверяем профиль и копию.");
                var target = new KeyProtocol(Keys108.SuperA, current);
                var probe = new KeyProbe(device, WindowsHid.Discover, stream, history, target);
                if (!RegisterHotKey(handle, current, 0x4000, (uint)(0x70 + current - 1)))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                registered = current;
                bool advance = false;
                var outcome = await probe.RunSeriesStepAsync(baseline, async () =>
                {
                    stop.Content = "Вернуть и выйти";
                    next.Content = current == last ? "Завершить" : "Дальше";
                    Present($"Ждём F{current}", "1.  Нажмите ♥, чтобы загорелся Profile.\n2.  Нажмите и отпустите Super A один раз.\nДля остановки погасите Profile и нажмите «Вернуть и выйти».");
                    advance = await WaitAsync(false);
                    Present("Возвращаем Super A", "Не нажимайте клавиши до окончания сверки.");
                });
                Release();
                if (registered != 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                if (outcome != TrialResult.Restored || probe.CompletedCopy == null)
                    throw new InvalidDataException("Проба не подтверждена. Проверьте исходные настройки.");
                await probe.VerifyAsync(probe.CompletedCopy);
                Console.WriteLine($"VERIFIED F{current} {Path.GetFileName(probe.CompletedCopy)}");
                if (!advance)
                {
                    Present("Серия остановлена", "Исходное назначение Super A восстановлено и проверено.");
                    return;
                }
                progress.Value++;
            }
            result = 0;
            Present("Готово", $"Проверены F{first}–F{last}. Исходное назначение Super A восстановлено. Можно закрыть окно.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"F{current} {ex.Message}");
            Present("Серия остановлена", ex.Message + (File.Exists(Path.Combine(history.Folder, "SuperA.pending"))
                ? "\nОставьте USB подключённым, погасите Profile и вернитесь в чат для сверки." : ""));
        }
        finally
        {
            Release();
            running = false;
            stop.Visibility = Visibility.Collapsed;
            next.Visibility = Visibility.Collapsed;
            var close = new Button { Content = "Закрыть", Height = 42 };
            close.Click += (_, _) => Close();
            ((DockPanel)stop.Parent).Children.Add(close);
            Topmost = false;
        }
    }

    private nint OnMessage(nint hwnd, int message, nint id, nint data, ref bool handled)
    {
        if (message != 0x0312 || id != registered || registered == 0 || decision == null ||
            ((data.ToInt64() >> 16) & 0xFFFF) != 0x70 + current - 1 || next.IsEnabled) return 0;
        handled = true;
        Console.WriteLine($"RECEIVED F{current} WM_HOTKEY VK=0x{0x70 + current - 1:X2}");
        Present($"Windows получила F{current}", $"3.  Погасите Profile кнопкой ♥.\n4.  При погашенном индикаторе нажмите «{next.Content}».");
        next.IsEnabled = true;
        return 0;
    }

    private void Release()
    {
        if (registered != 0 && UnregisterHotKey(handle, registered)) registered = 0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint key);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(nint handle, int id);
}
#endif
