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
                if (args is ["--chrome"]) await ChromeAsync();
                else if (args is ["--preview", var folder]) await PreviewAsync(folder);
                else
                {
                    LayoutChecks();
                    await KeyboardAsync(args is ["--keyboard-preview", var output] ? output : null);
                    await OfflineAsync();
                    await BackupsAsync(args is ["--backup-preview", var location] ? location : null);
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
        Verify(window.Alert.Visibility == Visibility.Visible && reads == 0, "receiver is detect-only");
        Verify(window.Keyboard.Visibility == Visibility.Hidden, "other products do not show the USB Retro 108 illustration");
        devices = [keyboard];
        await window.LoadAsync(false);
        Verify(window.Mappings.Items.Count == 10 && window.Profile.Text == "Игры" &&
            window.Macros.Text == "K1" && window.Locks.Text == "Win, Alt+F4", "connect and read summary");
        await window.LoadAsync(false);
        Verify(reads == 1, "no polling reads for unchanged keyboard");
        window.All.IsChecked = true;
        Verify(window.Mappings.Items.Count == 11 && ((Row)window.Mappings.Items[0]).Action == "L Ctrl + C",
            "all mappings include ordinary keys and extra buttons");
        fail = true;
        await window.LoadAsync(true);
        Verify(window.Alert.Visibility == Visibility.Visible && window.Mappings.Items.Count == 0 &&
            window.Profile.Text == "—" && window.RefreshButton.IsEnabled, "failed refresh discards stale state");
        devices = [];
        await DeviceChangedAsync(hwnd, () => window.Status.Text == "Устройство не найдено");
        Verify(window.Mappings.Items.Count == 0 && window.Alert.Visibility == Visibility.Collapsed, "unplug");
        devices = [keyboard];
        fail = false;
        await DeviceChangedAsync(hwnd, () => window.Mappings.Items.Count == 11);
        Verify(reads == 3 && window.Mappings.Items.Count == 11, "reconnect");
        window.Close();

        var english = new MainWindow(new(Dark: true, English: true), () => devices, Read);
        await english.LoadAsync(true);
        Verify(english.ProfileLabel.Text == "Stored profile" && english.Mappings.Items.Count == 10,
            "English dark mode");
        english.Close();
    }

    // Explicit, local visual check. Reads the actual device once and renders both palettes offscreen.
    private static async Task PreviewAsync(string folder)
    {
        var devices = WindowsHid.Discover();
        var state = await WindowsHid.ReadAsync(devices.First(d => d.CanRead), default);
        foreach (bool dark in new[] { false, true })
        {
            var window = new MainWindow(new(Dark: dark), () => devices, (_, _) => Task.FromResult(state));
            await window.LoadAsync(true);
            await RenderWindowAsync(window, folder, dark ? "usb-dark" : "usb-light", 1340, 778);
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
