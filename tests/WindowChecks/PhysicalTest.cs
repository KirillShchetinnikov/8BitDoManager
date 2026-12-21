using BitDo.Devices;
using BitDo.Manager;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    // Only check the three requested tiles. Never save events or typed text.
    private static async Task PhysicalTestAsync()
    {
        var usb = WindowsHid.Discover().Single(d => d.CanRead && !d.IsReceiver);
        var window = new MainWindow(new(), () => [usb], WindowsHid.ReadAsync, save: _ => { });
        bool closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        window.Activate();
        window.DiagnosticsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            var deadline = Environment.TickCount64 + 60000;
            var tiles = window.TestBoard.Children.OfType<Border>().ToArray();
            int[] targets = [225, 80, 79];
            var expected = RetroLayout.Board.Select((cap, index) => (cap.Id, index))
                .Where(entry => targets.Contains(entry.Id)).Select(entry => tiles[entry.index]).ToArray();
            Verify(expected.Length == 3, "three test tiles");
            bool started = false;
            while (!closed && Environment.TickCount64 < deadline)
            {
                if (!started && window.TestToggle.IsEnabled && window.IsActive)
                {
                    window.TestToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    started = true;
                }
                if (started && window.IsActive && window.TestToggle.Content is "Остановить" &&
                    expected.All(tile => tile.Background?.ToString() == "#FF19745B"))
                {
                    Verify(true, "physical left Shift and both arrows pressed and released");
                    return;
                }
                window.TestTitle.Text = "Нажмите и отпустите левую Shift, ← и →";
                await Task.Delay(100);
            }
            throw new TimeoutException("Test closed or incomplete");
        }
        finally { if (!closed) window.Close(); }
    }
}
