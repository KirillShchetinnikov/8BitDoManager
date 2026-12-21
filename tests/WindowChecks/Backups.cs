using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static partial class Program
{
    // One populated profile and one factory state with a valid sequence of HID responses.
    private static KeyboardState Sample(bool configured, ushort superA = 0x06E0)
    {
        static string Frame(params byte[] data) => Convert.ToHexString([0x54, .. data, .. new byte[32 - data.Length]]);
        byte locks = configured ? (byte)5 : (byte)0;
        var frames = new List<string>
        {
            configured ? Frame(0x80, 8, 0, 0, 87, 0, 111, 0, 114, 0, 107) : Frame(0x80),
            Frame(0x88, locks), Frame(0x82),
            configured ? Frame(0x81, 233, 7, 4, 12) : Frame(0x81)
        };
        if (configured)
        {
            frames.Add(Frame(0x83, 233, 7, (byte)superA, (byte)(superA >> 8)));
            frames.Add(Frame(0x83, 4, 12, 0xCD));
        }
        foreach (var key in Keys108.Buttons.Skip(configured ? 1 : 0)) frames.Add(Frame(0x83, key));
        frames.Add("B1AA5528D702A3016000544C20384269446F00000503312E312E35720000000031");
        frames.Add("B12E312E3000000000000100B60500000000000000000000000000000000000000");
        frames.Add(Frame(6, 26, 0, 0xC8, 0x2D, 9, 0x52, 20, 1, 0, 100, 2));
        return new KeyboardState(configured ? "Work" : "", locks,
            configured ? [new(233, 7, superA), new(4, 12, 0xCD)] : [], [], "1.1.5r", 100) { Responses = frames };
    }

    private static async Task BackupsAsync(string? previewFolder)
    {
        var temp = Directory.CreateTempSubdirectory("8bd-window-");
        try
        {
            var device = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
            HidDevice[] devices = [device];
            var history = new BackupHistory(Path.Combine(temp.FullName, "Backups"));
            var state = Sample(true);
            int reads = 0;
            Task<KeyboardState> Read(HidDevice _, CancellationToken token)
            {
                reads++;
                return Task.FromResult(state);
            }

            var window = new MainWindow(new(), () => devices, Read, history);
            var view = window.Backups;
            await window.LoadAsync(true);
            var first = (await history.ListAsync()).Single();
            Verify(first.Copy!.Automatic && first.Copy.State.Profile == "Work", "auto backup after a live read");
            state = Sample(false);
            window.BackupsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 100 && view.History.Items.Count == 0; i++) await Task.Delay(20);
            Verify(view.Visibility == Visibility.Visible && view.History.Items.Count == 1, "open history from main window");
            await window.LoadAsync(true, manual: true);
            Verify(view.History.Items.Count == 2 && view.History.SelectedIndex == 0 &&
                (await history.ListAsync())[0].Copy is { Automatic: false, State.Profile: "" },
                "fresh manual backup selected");
            view.History.SelectedIndex = 1;
            Verify(view.SelectAll.Visibility == Visibility.Visible && view.Summary.Text.Contains("5"),
                "comparison displays five differences");
            Verify(!view.RestoreSelected.IsEnabled, "empty selection cannot write");
            view.SelectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(!view.RestoreSelected.IsEnabled, "unnamed live profile blocks restore");
            Verify(view.SelectedSettings.Length == 4 && view.SelectedSettings.All(c => c.Field != Field.Profile),
                "restore excludes preview-only name");
            Verify(view.Summary.Text.Contains("Выбрано 5") && window.Profile.Text == "Нет имени" && reads == 2,
                "preview affects neither live data nor transport");
            if (previewFolder != null)
            {
                await RenderWindowAsync(window, previewFolder, "backups-light", 1000, 770);
                var dark = new MainWindow(new(Dark: true, English: true), () => devices, Read, history);
                await dark.LoadAsync(true);
                dark.BackupsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                for (int i = 0; i < 100 && dark.Backups.History.Items.Count == 0; i++) await Task.Delay(20);
                dark.Backups.History.SelectedIndex = 1;
                await RenderWindowAsync(dark, previewFolder, "backups-dark", 800, 570);
                dark.Close();
            }

            var writable = new MainWindow(new(), () => devices, (_, _) => Task.FromResult(Sample(true)), history);
            await writable.LoadAsync(true);
            var restoreView = writable.Backups;
            await restoreView.ReloadAsync(history, default);
            await restoreView.OpenAsync(((await history.ListAsync()).First(e => e.Copy?.State.Profile == "")).Path);
            restoreView.SelectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(restoreView.RestoreSelected.IsEnabled && restoreView.SelectedSettings.Length == 4,
                "named USB profile permits restoring selected locks and mappings");
            restoreView.SelectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(!restoreView.RestoreSelected.IsEnabled, "clear selection disables restore");
            writable.Close();

            var export = Path.Combine(temp.FullName, "export.8bd.json");
            await view.ExportAsync(first.Copy, export);
            int beforeOpen = reads;
            await view.OpenAsync(export);
            Verify(view.History.Items.Count == 3 && view.History.SelectedIndex == 0 &&
                view.ExportButton.IsEnabled && reads == beforeOpen, "open external copy offline");
            await view.ExportAsync(first.Copy, export);
            Verify(view.Feedback.Text.Contains("уже есть"), "warn on export collision");
            await File.WriteAllTextAsync(export, "{}");
            await view.OpenAsync(export);
            Verify(!view.ExportButton.IsEnabled && view.Feedback.Visibility == Visibility.Visible &&
                view.ComparisonPanel.Visibility == Visibility.Collapsed, "bad file clears preview");
            devices = [];
            await window.LoadAsync(false);
            view.History.SelectedIndex = view.History.Items.Count - 1;
            Verify(!view.CreateButton.IsEnabled && view.ExportButton.IsEnabled && view.SelectAll.Visibility == Visibility.Collapsed &&
                view.Status.Text.Contains("Нет текущих"), "history remains readable after disconnect");
            window.Close();
            devices = [device];
            var blocked = new MainWindow(new(), () => devices, Read, new BackupHistory(export));
            await blocked.LoadAsync(true);
            Verify(blocked.Alert.Text.Contains("Копия не сохранена") && blocked.Mappings.Items.Count == 10,
                "archive I/O errors leave live settings intact");
            blocked.Close();
        }
        finally { temp.Delete(recursive: true); }
    }

    private static async Task RenderWindowAsync(Window window, string folder, string mode, int width, int height)
    {
        var view = (FrameworkElement)window.Content;
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
        view.UpdateLayout();
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(folder);
        using var output = File.Create(Path.Combine(folder, $"{mode}.png"));
        encoder.Save(output);
    }
}
