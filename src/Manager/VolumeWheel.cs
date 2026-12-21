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

    internal bool Start(WheelOptions settings, Action<WheelTarget, int, uint> action)
    {
        options = settings;
        turn = action;
        if (hook == 0) hook = SetWindowsHookExW(13, callback, GetModuleHandleW(null), 0);
        return hook != 0;
    }

    internal void Stop()
    {
        turn = null;
        if (hook != 0 && UnhookWindowsHookEx(hook)) hook = 0;
        hide.Stop();
        indicator?.Close();
        indicator = null;
    }

    private nint Receive(int code, nint message, nint data)
    {
        if (code == 0 && turn is { } action && Marshal.ReadInt32(data) is 0xAE or 0xAF &&
            (Marshal.ReadInt32(data, 8) & 0x10) == 0 && message is 0x100 or 0x104)
        {
            int modifiers = (GetAsyncKeyState(17) < 0 ? 1 : 0) | (GetAsyncKeyState(16) < 0 ? 2 : 0) |
                (GetAsyncKeyState(18) < 0 ? 4 : 0);
            var (target, delta) = options.Resolve(modifiers, Marshal.ReadInt32(data) == 0xAF);
            if (target != WheelTarget.Native)
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                dispatcher.InvokeAsync(() => { if (turn == action) action(target, delta, pid); });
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
