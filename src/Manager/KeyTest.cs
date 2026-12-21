using BitDo.Devices;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BitDo.Manager;

// Keep only per-key totals and the latest transition, never a sequence of typed keys.
internal sealed class KeyTest
{
    internal readonly HashSet<int> Held = [], Seen = [];
    internal readonly Dictionary<int, int> Bounce = [];
    private readonly Dictionary<int, double> released = [];
    private double? previous;
    internal int Peak { get; private set; }
    internal double? Interval { get; private set; }
    internal string Last { get; private set; } = "";

    internal void Pause()
    {
        Held.Clear();
        released.Clear();
        previous = null;
    }

    internal bool Input(int id, ushort scan, ushort flags, ushort vk, double now)
    {
        bool down = (flags & 1) == 0;
        // Print Screen can send only a break. Do not invent a press or a held key.
        if (down ? !Held.Add(id) : !Held.Remove(id) && id != 70) return false;
        Seen.Add(id);
        if (down)
        {
            if (released.TryGetValue(id, out double up) && now - up is >= 0 and < 20)
                Bounce[id] = Bounce.GetValueOrDefault(id) + 1;
            Peak = Math.Max(Peak, Held.Count);
        }
        else if (!KeyLighting.Special(id)) released[id] = now;
        Interval = now - previous;
        previous = now;
        string prefix = (flags & 4) != 0 ? "E1 " : (flags & 2) != 0 ? "E0 " : "";
        int usage = KeyLighting.Usage(scan, flags, vk);
        string hid = usage is > 0 and < 256 ? $"   HID {usage:X2}" : "";
        if (vk == 0 && id is RetroLayout.Mute or RetroLayout.Calculator)
        {
            Last = $"{(down ? "↓" : "↑")} {Name(id)}   HID 0C / {(id == RetroLayout.Mute ? "00E2" : "0192")}";
            return true;
        }
        Last = $"{(down ? "↓" : "↑")} {Name(id)}   VK {vk:X2}   Scan {prefix}{scan:X2}{hid}";
        return true;
    }

    internal static string Name(int id) => RetroLayout.Board.Concat(RetroLayout.External)
        .FirstOrDefault(k => k.Id == id)?.Name ?? (id is >= 104 and <= 115 ? $"F{id - 91}" : $"VK {id - 512:X2}");
}

public partial class MainWindow
{
    private static readonly Brush IdleColor = RetroArt.Paint("#505461"), HeldColor = RetroArt.Paint("#226AC4"),
        BounceColor = RetroArt.Paint("#B34830"), SeenColor = RetroArt.Paint("#19745B");
    private KeyTest test = new();
    private readonly Dictionary<int, Border> tiles = [];
    private bool testing;
    // Allow only the system key that may arrive after Calculator or the screenshot UI takes focus.
    private readonly System.Windows.Threading.DispatcherTimer finishTest = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private long finishUntil;
    private Dictionary<int, int> testRoutes = [];

    private void SetupTest()
    {
        foreach (var cap in RetroLayout.Board.Concat(RetroLayout.External))
        {
            var tile = new Border
            {
                Width = cap.Width * 50 - 4, Height = cap.Height * 50 - 4, CornerRadius = new(6),
                ToolTip = cap.Name, Child = new TextBlock
                {
                    Text = cap.External ? cap.Name : cap.Legend, HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = Brushes.White, FontSize = 14, FontWeight = FontWeights.SemiBold
                }
            };
            Canvas.SetLeft(tile, (cap.External ? cap.X + 7.4 : cap.X) * 50);
            Canvas.SetTop(tile, (cap.External ? 6.25 : cap.Y) * 50);
            TestBoard.Children.Add(tile);
            tiles.Add(cap.Id, tile);
        }
        finishTest.Tick += (_, _) => { finishTest.Stop(); UpdateLighting(); };
        Closed += (_, _) => finishTest.Stop();
        TestToggle.Click += (_, _) =>
        {
            testing = !testing;
            if (testing)
            {
                StopActions();
                testRoutes = SoftwareSession.Routes(state, bluetooth != null, diagnostics: true);
                TestBoard.Focus();
            }
            UpdateLighting();
        };
        TestReset.Click += (_, _) => { test = new(); RenderTest(); };
        PreviewKeyDown += (_, e) =>
        {
            if (!testing) return;
            if (e.Key == System.Windows.Input.Key.Enter && System.Windows.Input.Keyboard.Modifiers == System.Windows.Input.ModifierKeys.Control)
            {
                testing = false;
                UpdateLighting();
            }
            e.Handled = true;
        };
        InputSource.MediaKey += (id, down) => Observe(id, 0, (ushort)(down ? 0 : 1), 0);
        InputSource.Observed += (scan, flags, vk) =>
        {
            int id = KeyLighting.Usage(scan, flags, vk);
            if (vk is >= 0x7C and <= 0x87 && testRoutes.TryGetValue(vk - 0x70 + 1, out int slot))
                id = Keys108.Buttons[slot - 13];
            if (id == 0) id = 512 + vk;
            Observe(id, scan, flags, vk);
        };

        void Observe(int id, ushort scan, ushort flags, ushort vk)
        {
            bool finishing = finishTest.IsEnabled && Environment.TickCount64 <= finishUntil && KeyLighting.Special(id);
            if (!finishing && (!testing || !IsActive)) return;
            if (!test.Input(id, scan, flags, vk, Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency)) return;
            if (finishing) test.Pause();
            RenderTest();
        }
    }

    private void RenderTest()
    {
        if (Diagnostics.Visibility != Visibility.Visible) return;
        TestTitle.Text = T("Проверка клавиш", "Key test");
        TestToggle.Content = testing ? T("Остановить", "Stop") : T("Начать тест", "Start test");
        TestReset.Content = T("Сбросить", "Reset");
        TestHint.Text = testing
            ? T("Действия Manager приостановлены. Системные сочетания работают. Ctrl+Enter завершает тест.",
                "Manager actions paused. System shortcuts still work. Ctrl+Enter ends the test.")
            : busy ? T("Чтение устройства…", "Reading device…")
            : !TestToggle.IsEnabled ? T("Подключите одну доступную Retro 108.", "Connect one readable Retro 108.")
            : !IsActive ? T("Вернитесь в окно и нажмите «Начать тест». Результаты сохранены до сброса или отключения.",
                "Return to this window and click Start test. Results are kept until reset or disconnect.")
            : T("Нажимайте клавиши по одной или вместе. Видны только события Windows. Fn и Lock могут не передаваться.",
                "Press keys individually or together. Only Windows events are visible. Fn and Lock may send none.");
        if (testing && bluetooth != null)
            TestHint.Text += T(" По Bluetooth Super и K1–K8 показаны условно по F13–F22.",
                " Bluetooth assumes F13–F22 for Super and K1–K8.");
        TestSummary.Text = T("Проверено", "Seen") + $"  {test.Seen.Count(i => tiles.ContainsKey(i) && i is not (>= 234 and <= 241))}/108   ·   K {test.Seen.Count(i => i is >= 234 and <= 241)}/8     " +
            T("Удерживается", "Held") + $"  {test.Held.Count}     " + T("Максимум", "Peak") + $"  {test.Peak}";
        TestEvent.Text = test.Last.Length == 0 ? "—" : test.Last +
            (test.Interval is double ms ? $"    Δ {ms:F1} " + T("мс", "ms") : "");
        TestHeld.Text = string.Join(" + ", test.Held.Select(KeyTest.Name));
        TestBounce.Text = T("Возможный дребезг (<20 мс)", "Possible chatter (<20 ms)") + "   " +
            (test.Bounce.Count == 0 ? "—" : string.Join(", ", test.Bounce.Select(p => $"{KeyTest.Name(p.Key)} ×{p.Value}")));
        foreach (var (id, tile) in tiles)
            tile.Background = test.Held.Contains(id) ? HeldColor : test.Bounce.ContainsKey(id)
                ? BounceColor : test.Seen.Contains(id) ? SeenColor : IdleColor;
    }
}
