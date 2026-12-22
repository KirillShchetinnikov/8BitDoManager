using BitDo.Manager;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

internal static partial class Program
{
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, int message, nint wParam, nint lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int name, ref int value, int size);

    // Explicit Windows integration test. Address only this window, with no keyboard connected to the test.
    private static async Task ChromeAsync()
    {
        App.ConfigureRendering();
        var window = new MainWindow(new(), () => [], (_, _) => throw new InvalidOperationException(), save: _ => { })
        {
            ShowInTaskbar = false, ShowActivated = false, Width = 900, Height = 650,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = SystemParameters.WorkArea.Left + 20, Top = SystemParameters.WorkArea.Top + 20
        };
        var hwnd = new WindowInteropHelper(window).EnsureHandle();
        int cloak = 1;
        Marshal.ThrowExceptionForHR(DwmSetWindowAttribute(hwnd, 13, ref cloak, sizeof(int))); // DWMWA_CLOAK
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        nint Position(FrameworkElement element, double? x = null, double? y = null)
        {
            var p = element.PointToScreen(new Point(x ?? element.ActualWidth / 2, y ?? element.ActualHeight / 2));
            return ((int)p.Y << 16) | ((int)p.X & 0xFFFF);
        }
        int Hit(FrameworkElement element, double? x = null, double? y = null) =>
            (int)SendMessage(hwnd, 0x0084, 0, Position(element, x, y)); // WM_NCHITTEST
        async Task WaitFor(Func<bool> ready)
        {
            for (int i = 0; i < 80 && !ready(); i++) await Task.Delay(20);
            if (!ready()) throw new TimeoutException($"Window state {window.WindowState}");
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        }

        try
        {
            window.Show();
            await WaitFor(() => window.IsLoaded);
            Verify(Hit(window.TitleBar) == 2 && Hit(window.TitleBar, 2, 2) == 13 &&
                Hit(window.Root, 2) == 10, "caption and resize borders return native Windows hit codes");
            Verify(Hit(window.MinimizeButton) == 1 && Hit(window.MaximizeButton) == 1 &&
                Hit(window.CloseButton) == 1, "caption buttons receive pointer input");
            Click(window.DeviceButton);
            window.UpdateLayout();
            Click(window.KeyboardButton);
            window.UpdateLayout();
            var key = window.LayoutView.Keys[233];
            var point = key.TranslatePoint(new Point(key.Width / 2, key.Height / 2), window);
            Verify(window.InputHitTest(point) == key, "real window hit test after switching back from Device");
            Click(window.MaximizeButton);
            await WaitFor(() => window.WindowState == WindowState.Maximized);
            var origin = window.Root.PointToScreen(new Point());
            var work = SystemParameters.WorkArea;
            var expected = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.Transform(work.TopLeft);
            Verify((origin - expected).Length <= 2 && Math.Abs(work.Width - window.Root.ActualWidth) <= 2 &&
                Math.Abs(work.Height - window.Root.ActualHeight) <= 2, "maximized content fits the work area");
            Verify((string)window.MaximizeButton.ToolTip == "Восстановить", "maximize changes to restore");
            Click(window.MaximizeButton);
            await WaitFor(() => window.WindowState == WindowState.Normal);
            window.ShowSettings();
            window.maintenance!.LanguageChoice.SelectedIndex = 1 - window.maintenance.LanguageChoice.SelectedIndex;
            Verify(window.Root.Margin == default && (string)window.MaximizeButton.ToolTip == "Maximize" &&
                (string)window.CloseButton.ToolTip == "Close", "English caption and restore");
            // Exercise a negative monitor origin too when a display sits to the left of the primary.
            if (SystemParameters.VirtualScreenLeft <= -window.Width)
                window.Left = SystemParameters.VirtualScreenLeft + 20;
            PostMessage(hwnd, 0x00A3, 2, Position(window.TitleBar)); // WM_NCLBUTTONDBLCLK
            await WaitFor(() => window.WindowState == WindowState.Maximized);
            Verify((string)window.MaximizeButton.ToolTip == "Restore", "double-click maximizes");
            Verify(window.Root.PointToScreen(new Point()).X >=
                SystemParameters.VirtualScreenLeft * HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11 - 1 &&
                Hit(window.CloseButton) == 1, "maximized caption stays inside the desktop");
            Click(window.MinimizeButton);
            await WaitFor(() => window.WindowState == WindowState.Minimized);
            Verify(window.WindowState == WindowState.Minimized, "minimize from maximized");
            SystemCommands.RestoreWindow(window);
            await WaitFor(() => window.WindowState != WindowState.Minimized);
            Click(window.CloseButton);
            await WaitFor(() => closed);
            Verify(closed, "close the test window");
        }
        finally { if (!closed) window.Close(); }
    }
}
