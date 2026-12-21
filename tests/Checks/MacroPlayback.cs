#if KEY_USB_PROBE
using BitDo.Devices;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

internal sealed partial class SuperASeries
{
    private static readonly BackupHistory PlaybackHistory = new("Backups/MacroPlayback");
    private static readonly UsbSettings Session = new(PlaybackHistory);
    private sealed record Scenario(HardwareMacro Macro, int[] Expected, int Duration);

    // Independent expectations: signed Windows virtual keys, positive for down.
    private static Scenario[] Cases()
    {
        static MacroEvent Down(byte usage) => MacroEvent.Key(usage, true);
        static MacroEvent Up(byte usage) => MacroEvent.Key(usage, false);
        static MacroEvent Pause(ushort ms) => new(15, ms);
        static HardwareMacro Make(string name, int repeats, params MacroEvent[] steps) =>
            HardwareMacro.Create(Keys108.SuperA, name, repeats, steps);
        var sequence = Enumerable.Range(0, 50).Select(i => i % 4).ToArray();
        return [
            new(Make("F13", 1, Down(104), Pause(60), Up(104)), [124, -124], 60),
            new(Make("Ctrl F14", 1, Down(224), Pause(60), Down(105), Pause(60), Up(105), Pause(60), Up(224)),
                [17, 125, -125, -17], 180),
            new(Make("F15 x3", 3, Down(106), Pause(60), Up(106), Pause(200)),
                [126, -126, 126, -126, 126, -126], 780),
            new(Make("F16-F19", 1, sequence.SelectMany(i => new[] {
                Down((byte)(107 + i)), Pause(40), Up((byte)(107 + i)), Pause(60) }).ToArray()),
                sequence.SelectMany(i => new[] { 127 + i, -127 - i }).ToArray(), 5000)
        ];
    }

    private static Scenario PowerCase()
    {
        var test = Cases()[^1];
        return test with { Macro = test.Macro with { Key = Keys108.SuperB } };
    }

    private static void ValidateCases()
    {
        foreach (var test in Cases().Append(PowerCase()))
        {
            var data = Convert.FromHexString(test.Macro.Hex);
            var events = test.Macro.Decode();
            var codes = Enumerable.Repeat(events, data[1]).SelectMany(e => e)
                .Where(e => e.Code != 15).Select(e => (e.Code >= 128 ? 1 : -1) *
                    (e.Value == 224 ? 17 : e.Value + 20));
            var packets = MacroWire.Frames(test.Macro).Skip(1).ToArray();
            if (!codes.SequenceEqual(test.Expected) ||
                events.Where(e => e.Code == 15).Sum(e => e.Value) * data[1] != test.Duration ||
                !packets.SelectMany(p => p.Skip(7).Take(p[6])).Take(data.Length).SequenceEqual(data))
                throw new InvalidDataException(test.Macro.Name);
            Console.WriteLine($"PLAN {Keys108.Name(test.Macro.Key)} {test.Macro.Name}: {events.Length} steps, {packets.Length} data reports, {test.Expected.Length} edges");
        }
    }

    internal static async Task<int> PlayAsync(string mode)
    {
        ValidateCases();
        if (mode == "check") return 0;
        if (mode == "restore")
        {
            var device = KeyProbe.Select(WindowsHid.Discover());
            if (!Session.NeedsRecovery) throw new InvalidOperationException("No receipt");
            await ReturnAsync(device);
            return 0;
        }
        int code = 1;
        var thread = new Thread(() =>
        {
            var window = new SuperASeries(1, mode == "power" ? 1 : 4, true, mode == "power");
            window.ShowDialog();
            code = window.result;
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return code;
    }

    private static void CheckApps()
    {
        foreach (var app in new[] { "8BitDoManager", "8BitDo Ultimate Software V2" })
            if (Process.GetProcessesByName(app).Length != 0) throw new IOException($"Закройте {app}");
    }

    private static async Task ReturnAsync(HidDevice device)
    {
        var current = await WindowsHid.ReadAsync(device, default);
        if (!Session.NeedsRecovery || current.MacroKeys.Count > 0 &&
            !Cases().Append(PowerCase()).Any(c => current.MacroData is [var macro] && c.Macro == macro))
            throw new InvalidDataException("Состояние не совпадает с пробой.");
        try { await Session.RestoreAsync(device, current, default); }
        catch (Exception ex) when (Session.NeedsRecovery)
        {
            Console.WriteLine("Recheck only: " + ex.Message);
            await Task.Delay(500);
            var live = await WindowsHid.ReadAsync(device, default);
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            await Session.RunAsync(device, live, null, stream, WindowsHid.Discover, default, verifyOnly: true);
        }
        Console.WriteLine("RESTORED verified");
    }

    private readonly List<int> edges = [];
    private readonly Stopwatch elapsed = new();
    private Scenario? armed;
    private HidDevice? source;
    private readonly DispatcherTimer quiet = new() { Interval = TimeSpan.FromMilliseconds(800) };

    private sealed class TraceWire(Stream usb) : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
        {
            if (packet.Span is [0x52, 0x74 or 0x76, ..])
                Console.WriteLine($"SEND {packet.Span[1]:X2} {packet.Span[2]:X2}");
            return usb.WriteAsync(packet, token);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> data, CancellationToken token = default) =>
            usb.ReadAsync(data, token);
    }

    private static async Task<bool> InstallAsync(HidDevice device, KeyboardState baseline, HardwareMacro macro)
    {
        var change = new UsbChange(macro.Key, null) { Macro = macro };
        try
        {
            using var wire = WindowsHid.OpenVerified(device, FileShare.Read);
            using var trace = new TraceWire(wire);
            await Session.RunAsync(device, baseline, change, trace, WindowsHid.Discover, default, temporary: true);
            return true;
        }
        catch (Exception ex) when (Session.NeedsRecovery && ex is TimeoutException or InvalidDataException or IOException)
        {
            Console.WriteLine("Recheck only: " + ex.Message);
            await Task.Delay(600);
            if (KeyProbe.Select(WindowsHid.Discover()) != device) throw;
            var live = await WindowsHid.ReadAsync(device, default);
            if (!UsbSettings.MacroSupported(device, live)) throw;
            if (!BackupComparison.Differences(change.Target(baseline), live).Any()) return true;
            if (BackupComparison.Differences(baseline, live).Any()) throw;
            using var check = WindowsHid.OpenVerified(device, FileShare.Read);
            await Session.RunAsync(device, baseline, null, check, WindowsHid.Discover, default, verifyOnly: true);
            return false;
        }
    }

    private async Task<bool> CycleAsync(HidDevice device, KeyboardState baseline, HardwareMacro macro)
    {
        stop.Content = "Вернуть без пробы";
        next.Content = "USB отключён";
        do
        {
            Present("Выключите клавиатуру", "Макрос прочитан. Поставьте переключатель в OFF, отсоедините USB и убедитесь, что индикаторы погасли. Нажмите «USB отключён» мышью до подключения кабеля.");
            if (!await WaitAsync(true)) return false;
        } while (WindowsHid.Discover().Contains(device));

        Present("USB отключён", "Оставьте клавиатуру выключенной на 5 секунд. Дождитесь подсказки.");
        await Task.Delay(5000);
        if (WindowsHid.Discover().Contains(device)) throw new IOException("USB подключён слишком рано.");
        Console.WriteLine("USB absent at both checks");
        next.Content = "♥ погашен · проверить";
        stop.Content = "♥ погашен · вернуть";
        bool proceed;
        do
        {
            Present("Подключите USB", "Подключите ту же клавиатуру в тот же порт. Оставьте переключатель в OFF для работы по кабелю. Погасите ♥ и нажмите «проверить» мышью.");
            proceed = await WaitAsync(true);
        } while (!WindowsHid.Discover().Contains(device));

        CheckApps();
        if (KeyProbe.Select(WindowsHid.Discover()) != device) throw new IOException("USB изменился.");
        var live = await WindowsHid.ReadAsync(device, default);
        if (!UsbSettings.MacroSupported(device, live) || live.Firmware != baseline.Firmware)
            throw new InvalidDataException("Проверьте прошивку и профиль.");
        if (!BackupComparison.Differences(baseline, live).Any())
        {
            Console.WriteLine("MACRO LOST");
            return false;
        }
        var expected = new UsbChange(macro.Key, null) { Macro = macro }.Target(baseline);
        if (live.MacroData is not [var saved] || saved != macro || BackupComparison.Differences(expected, live).Any())
            throw new InvalidDataException("После включения профиль отличается от ожидаемого.");
        Console.WriteLine($"PERSISTED {saved.Hex.Length / 2} bytes");
        return proceed;
    }

    private async Task PlaybackAsync(bool power)
    {
        Scenario[] tests = power ? [PowerCase()] : Cases();
        var key = tests[0].Macro.Key;
        var button = Keys108.Name(key);
        position.Text = $"RETRO 108   /   {button}   /   USB";
        if (power)
            Present("Макрос после выключения", "Закройте Manager и Ultimate Software. Погасите ♥. Запишем временный F16–F19 на Super B. Дождитесь разрешения отключить USB. Управляйте окном мышью.");
        else
            Present("Проверка макросов", "Закройте Manager и Ultimate Software. Погасите ♥.\nЧетыре временных макроса с возвратом после каждого. Управляйте окном мышью.");
        if (!await WaitAsync(true)) { Close(); return; }
        running = true;
        try
        {
            CheckApps();
            if (new[] { "Backups", "artifacts" }.Any(root => Directory.Exists(root) &&
                Directory.EnumerateFiles(root, "*.pending", SearchOption.AllDirectories).Any()))
                throw new IOException("Есть незавершённая операция.");
            var device = source = KeyProbe.Select(WindowsHid.Discover());
            handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle).AddHook(OnRaw);
            Register(handle);
            quiet.Tick += (_, _) => FinishSample();
            var baseline = await WindowsHid.ReadAsync(device, default);
            if (!UsbSettings.Supported(device, baseline) || baseline.Assignments.Any(a => a.Key == key))
                throw new InvalidDataException($"Проверьте профиль и {button}.");
            int passed = 0;
            foreach (var test in tests)
            {
                CheckApps();
                position.Text = $"{button}   /   {++current} ИЗ {tests.Length}   /   {test.Macro.Count} ШАГОВ";
                Present(test.Macro.Name, "Проверяем копию и записываем макрос. Не нажимайте клавиши.");
                if (!await InstallAsync(device, baseline, test.Macro))
                {
                    Console.WriteLine("NOT STORED " + test.Macro.Name);
                    Present("Макрос не записан", "Исходный профиль проверен. Оставьте ♥ погашенным.");
                    stop.Content = "Остановить";
                    next.Content = current == tests.Length ? "Завершить" : "Дальше";
                    if (!await WaitAsync(true)) break;
                    continue;
                }
                Console.WriteLine("READBACK " + test.Macro.Name);
                if (power && !await CycleAsync(device, baseline, test.Macro))
                {
                    CheckApps();
                    await ReturnAsync(device);
                    break;
                }
                edges.Clear();
                elapsed.Reset();
                armed = test;
                stop.Content = "♥ погашен · остановить";
                next.Content = current == tests.Length ? "♥ погашен · завершить" : "♥ погашен · дальше";
                Present(test.Macro.Name, $"1. Включите ♥.\n2. Один раз нажмите и отпустите {button}.\nОставьте это окно активным. Если событий нет, погасите ♥ и нажмите «остановить».");
                bool advance = await WaitAsync(false);
                quiet.Stop();
                armed = null;
                bool match = edges.SequenceEqual(test.Expected);
                try { CheckApps(); }
                catch (IOException ex) { Console.WriteLine(ex.Message); match = advance = false; }
                if (match) passed++;
                Console.WriteLine($"PLAY {test.Macro.Name} {match} {edges.Count}/{test.Expected.Length}");
                Present($"Возвращаем {button}", "Не нажимайте клавиши.");
                await ReturnAsync(device);
                var actual = await WindowsHid.ReadAsync(device, default);
                if (actual.Firmware != baseline.Firmware || BackupComparison.Differences(baseline, actual).Any())
                    throw new InvalidDataException("Исходный профиль изменился.");
                progress.Value = current;
                if (!advance) break;
            }
            result = passed == tests.Length ? 0 : 1;
            Present($"Совпало {passed} из {tests.Length}", "Исходный профиль проверен. Закройте окно.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Present("Проверка остановлена", ex.Message + (Session.NeedsRecovery ?
                "\nПогасите ♥, оставьте USB подключённым и сообщите в чат." : ""));
        }
        finally
        {
            armed = null;
            quiet.Stop();
            if (handle != 0) Register(0);
            running = false;
            next.Visibility = Visibility.Collapsed;
            stop.Content = "Закрыть";
            stop.IsEnabled = true;
            Topmost = false;
        }
    }

    private void FinishSample()
    {
        quiet.Stop();
        if (armed == null) return;
        if (elapsed.ElapsedMilliseconds < armed.Duration) { quiet.Start(); return; }
        bool ok = edges.SequenceEqual(armed.Expected);
        Present(ok ? "Последовательность совпала" : "Есть расхождение",
            $"Получено {edges.Count} из {armed.Expected.Length} событий.\n3. Погасите ♥.\n4. Нажмите кнопку справа для возврата и продолжения.");
        next.IsEnabled = stop.IsEnabled = true;
    }

    // Foreground Raw Input only. Never convert input to text or record other keys.
    private nint OnRaw(nint hwnd, int message, nint w, nint data, ref bool handled)
    {
        if (message != 0xFF || armed == null || !IsActive || source == null || edges.Count >= 202) return 0;
        uint size = (uint)Marshal.SizeOf<Packet>();
        if (GetRawInputData(data, 0x10000003, out var p, ref size, (uint)Marshal.SizeOf<Header>()) != size ||
            p.Info.Type != 1 || p.Info.Device == 0) return 0;
        int vk = p.Key == 162 ? 17 : p.Key;
        if (vk is not (>= 124 and <= 130) && !(vk == 17 && armed.Expected[0] == 17)) return 0;
        uint length = 512;
        var path = new StringBuilder(512);
        if (GetRawInputDeviceInfoW(p.Info.Device, 0x20000007, path, ref length) == uint.MaxValue ||
            !source.MatchesKeyboard(path.ToString())) return 0;
        if (edges.Count == 0) elapsed.Start();
        edges.Add((p.Flags & 1) == 0 ? vk : -vk);
        Console.WriteLine($"EDGE {edges[^1]} {elapsed.ElapsedMilliseconds}");
        steps.Text = $"События Windows · {edges.Count} / {armed.Expected.Length}\nДождитесь результата. Не нажимайте кнопку повторно.";
        next.IsEnabled = stop.IsEnabled = false;
        quiet.Stop();
        quiet.Start();
        return 0;
    }

    private static void Register(nint hwnd)
    {
        var registration = new Registration { Page = 1, Usage = 6, Window = hwnd, Flags = hwnd == 0 ? 1u : 0 };
        if (!RegisterRawInputDevices(ref registration, 1, (uint)Marshal.SizeOf<Registration>()) && hwnd != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Packet { public Header Info; public ushort Scan, Flags, Reserved, Key; public uint Message, Extra; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(ref Registration device, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint raw, uint command, out Packet packet, ref uint size, uint headerSize);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfoW(nint handle, uint command, StringBuilder data, ref uint size);
}
#endif
