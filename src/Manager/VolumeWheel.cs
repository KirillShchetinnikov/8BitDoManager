using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace BitDo.Manager;

internal enum WheelTarget { Native, Master, Application, Tracks }

internal sealed record WheelOptions
{
    public int Step { get; init; } = 2;
    public bool Reverse { get; init; }
    public WheelTarget[] Targets { get; init; } = [WheelTarget.Master, WheelTarget.Application, WheelTarget.Native, WheelTarget.Tracks];

    internal (WheelTarget Target, int Delta) Resolve(int modifiers, bool up) =>
        (modifiers is 0 or 1 or 2 or 4 ? Targets[modifiers == 4 ? 3 : modifiers] : WheelTarget.Native,
            up != Reverse ? Step : -Step);
}

// WH_KEYBOARD_LL has no source handle. Only installed with explicit session consent.
internal sealed class VolumeWheel
{
    private delegate nint Callback(int code, nint message, nint data);
    private readonly Callback callback;
    private nint hook;
    private WheelOptions options = new();
    private Action<WheelTarget, int, uint>? turn;
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer hide = new() { Interval = TimeSpan.FromSeconds(1.3) };
    private Window? indicator;

    internal VolumeWheel()
    {
        callback = Receive;
        hide.Tick += (_, _) => { hide.Stop(); indicator?.Close(); indicator = null; };
    }

    private Func<int, bool>? layer;
    private readonly Dictionary<int, bool> held = [];

    internal bool FilterLayer(int key, int scan, int flags, Func<int, bool> capture)
    {
        if ((flags & 0x10) != 0) return false;
        int usage = KeyLighting.Usage(scan, (flags & 1) << 1, key);
        if (usage is <= 0 or >= 224) return false;
        if ((flags & 0x80) != 0) return held.Remove(usage, out bool blocked) && blocked;
        if (!held.TryGetValue(usage, out bool consume)) held[usage] = consume = capture(usage);
        return consume;
    }

    internal bool Start(WheelOptions settings, Action<WheelTarget, int, uint>? action,
        Func<int, bool>? capture = null)
    {
        options = settings;
        turn = action;
        layer = capture;
        if (hook == 0) hook = SetWindowsHookExW(13, callback, GetModuleHandleW(null), 0);
        return hook != 0;
    }

    internal void Stop()
    {
        generation++;
        turn = null;
        layer = null;
        held.Clear();
        pendingKey = 0;
        if (hook != 0 && UnhookWindowsHookEx(hook)) hook = 0;
        hide.Stop();
        indicator?.Close();
        indicator = null;
    }

    // Windows translates the 5209 Consumer reports to extended injected keys with
    // scan 0. Exclude our own SendInput commands even when they have that shape.
    internal static bool Accept(int flags, int scan, nint extra) =>
        extra != ActionRunner.VolumeTag && ((flags & 0x10) == 0 || (flags & ~0x20) == 0x11 && scan == 0);

    internal event Action<uint, bool>? Pulse;
    private const int PairWindowMs = 32;
    private int generation;
    private int pendingKey, pendingModifiers;
    private uint pendingTime;

    internal bool IsSecondPulse(int key, int flags, int modifiers, uint time)
    {
        // At the tested wheel level each detent generates two down/up sequences
        // a few ms apart. Consume only the second pulse, not a stream of fast turns.
        bool paired = (flags & 0x10) != 0 && key == pendingKey && modifiers == pendingModifiers &&
            unchecked(time - pendingTime) <= PairWindowMs;
        pendingKey = paired || (flags & 0x10) == 0 ? 0 : key;
        pendingTime = time;
        pendingModifiers = modifiers;
        Pulse?.Invoke(time, paired);
        return paired;
    }

    private nint Receive(int code, nint message, nint data)
    {
        if (code == 0 && layer != null &&
            FilterLayer(Marshal.ReadInt32(data), Marshal.ReadInt32(data, 4), Marshal.ReadInt32(data, 8), layer))
            return 1;
        if (code == 0 && turn is { } action && Marshal.ReadInt32(data) is 0xAE or 0xAF &&
            message is 0x100 or 0x104 &&
            Accept(Marshal.ReadInt32(data, 8), Marshal.ReadInt32(data, 4), Marshal.ReadIntPtr(data, 16)))
        {
            int modifiers = (GetAsyncKeyState(17) < 0 ? 1 : 0) | (GetAsyncKeyState(16) < 0 ? 2 : 0) |
                (GetAsyncKeyState(18) < 0 ? 4 : 0);
            int key = Marshal.ReadInt32(data);
            bool second = IsSecondPulse(key, Marshal.ReadInt32(data, 8), modifiers, (uint)Marshal.ReadInt32(data, 12));
            var (target, delta) = options.Resolve(modifiers, key == 0xAF);
            if (target != WheelTarget.Native)
            {
                if (second) return 1;
                GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                int session = generation;
                dispatcher.InvokeAsync(async () =>
                {
                    // Let the HID pair reach the hook before Core Audio or the first
                    // indicator window can block the dispatcher.
                    await Task.Delay(PairWindowMs);
                    if (session == generation && turn == action) action(target, delta, pid);
                });
                return 1;
            }
        }
        return CallNextHookEx(0, code, message, data);
    }

    internal void Show(string value)
    {
        indicator ??= new Window
        {
            WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false, Topmost = true,
            ResizeMode = ResizeMode.NoResize, Width = 240, Height = 56,
            Left = SystemParameters.WorkArea.Left + 24, Top = SystemParameters.WorkArea.Bottom - 88,
            Background = System.Windows.Media.Brushes.Black, Foreground = System.Windows.Media.Brushes.White
        };
        indicator.Content = new TextBlock { Text = value, FontSize = 19, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center };
        indicator.Show();
        hide.Stop();
        hide.Start();
    }

    [DllImport("user32.dll")] private static extern nint SetWindowsHookExW(int id, Callback proc, nint module, uint thread);
    [DllImport("kernel32.dll")] private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint pid);
}
