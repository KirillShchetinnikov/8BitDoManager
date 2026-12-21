using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

// Opt-in interactive check. No vendor HID commands, shortcuts or profile changes.
internal static class WheelProbe
{
    internal static async Task RunAsync()
    {
        var device = WindowsHid.Discover().Single(d => d.CanRead && !d.IsReceiver);
        var input = new KeyLighting(null) { Foreground = false };
        var wheel = new VolumeWheel();
        using var silence = Silence();
        using var player = new SoundPlayer(silence);
        var info = new TextBlock { FontSize = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 15, 0, 15) };
        var counter = new TextBlock { FontSize = 16, Margin = new Thickness(0, 0, 0, 16) };
        var button = new Button { Height = 44, Content = "Начать проверку", FontSize = 16 };
        var window = new Window
        {
            Title = "Retro 108  ·  Проверка колеса", Width = 580, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = true,
            Content = new StackPanel
            {
                Margin = new Thickness(24), Children =
                {
                    new TextBlock { Text = "Колесо громкости  ·  шаг 3%", FontSize = 23, FontWeight = FontWeights.Bold },
                    info, counter, button
                }
            }
        };
        var pulses = new List<(uint Time, bool Paired)>();
        wheel.Pulse += (time, paired) => pulses.Add((time, paired));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        int reports = 0, steps = 0;
        bool started = false;
        uint self = (uint)Environment.ProcessId;
        void Count() => counter.Text = $"Отчётов Retro 108 — {reports}     Шагов — {steps}";
        input.WheelReport += report =>
        {
            reports++;
            Console.WriteLine($"RAW {report}");
            Count();
        };
        info.Text = "На время проверки перехватываются клавиши громкости всех устройств. Колесо меняет общую громкость, с Ctrl — громкость беззвучного теста. Оставьте это окно активным.";
        void Turn(WheelTarget target, int delta, uint pid)
        {
            if (!window.IsActive || pid != self) return;
            uint channel = target == WheelTarget.Master ? 0 : self;
            try
            {
                int before = SystemAudio.Volume(channel, 0);
                int after = SystemAudio.Volume(channel, delta);
                int master = SystemAudio.Volume(0, 0);
                Console.WriteLine($"STEP {++steps} {target} {delta} {before} -> {after} master={master}");
                Count();
                wheel.Show((channel == 0 ? "Общая" : "Приложение") + $"  {after}%");
            }
            catch (Exception ex)
            {
                Console.WriteLine(ex);
                info.Text = ex.Message;
            }
        }
        var options = new WheelOptions { Step = 3, Targets =
            [WheelTarget.Master, WheelTarget.Application, WheelTarget.Native, WheelTarget.Native] };
        window.Deactivated += (_, _) => { if (started) wheel.Stop(); };
        window.Activated += (_, _) =>
        {
            if (started && !wheel.Start(options, Turn)) info.Text = "Не удалось подключить перехват.";
        };
        button.Click += (_, _) =>
        {
            if (started) { window.Close(); return; }
            player.PlayLooping();
            started = true;
            if (!wheel.Start(options, Turn))
            {
                started = false;
                player.Stop();
                info.Text = "Не удалось подключить перехват.";
                return;
            }
            button.Content = "Завершить";
            info.Text = "1. Один щелчок тише, пауза, один громче.\n2. Повторите с зажатым Ctrl.\n3. Проверьте появление индикатора и нажмите «Завершить».";
            Console.WriteLine($"START master={SystemAudio.Volume(0, 0)}");
            Count();
        };
        window.Closed += (_, _) => done.TrySetResult();
        timeout.Tick += (_, _) => window.Close();
        window.Show();
        var handle = new WindowInteropHelper(window).Handle;
        HwndSource.FromHwnd(handle).AddHook((nint h, int message, nint w, nint l, ref bool handled) =>
        {
            if (message == 255) input.Receive(l);
            return 0;
        });
        try
        {
            if (!input.Enable(handle, device, true)) throw new IOException("Raw Input");
            timeout.Start();
            Console.WriteLine("READY");
            await done.Task;
        }
        finally
        {
            timeout.Stop();
            wheel.Stop();
            input.Disable();
            if (started) player.Stop();
        }
        foreach (var pulse in pulses) Console.WriteLine($"PULSE {pulse.Time} paired={pulse.Paired}");
        Console.WriteLine($"END reports={reports} steps={steps} master={SystemAudio.Volume(0, 0)}");
    }

    private static MemoryStream Silence()
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(16036);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(16000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(16000);
        writer.Write(new byte[16000]);
        stream.Position = 0;
        return stream;
    }
}
