using BitDo.Devices;
using BitDo.Manager;
using System.Windows;
using System.Windows.Controls;

internal static partial class Program
{
    // Observe only the test arrow in our foreground window. No SendInput.
    private static async Task LayerTestAsync()
    {
        App.ConfigureRendering();
        var usb = WindowsHid.Discover().Single(d => d.CanRead && !d.IsReceiver);
        var state = await WindowsHid.ReadAsync(usb, default);
        if (SoftwareSession.Routes(state, false).GetValueOrDefault(13) != 13)
            throw new InvalidOperationException("Super A -> F13 required.");
        int executed = 0, arrows = 0;
        bool closed = false, down = false, leaked = false;
        var runtime = new SoftwareSession((_, _) => { executed++; return Task.CompletedTask; });
        var window = new MainWindow(new(), () => [usb], (_, _) => Task.FromResult(state),
            actions: runtime, save: _ => { });
        window.Closed += (_, _) => closed = true;
        window.InputSource.FunctionKey += (number, held) => { if (number == 13) down = held; };
        window.PreviewKeyUp += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Left) return;
            if (down) leaked = true;
            else arrows++;
        };
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Left) return;
            if (down) leaked = true;
            e.Handled = true;
        };
        window.Show();
        window.Activate();
        window.DiagnosticsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            window.ApplyActions(ActionSettings.Empty.Edit(new(13, Press.Layer, 80),
                new(ActionKind.Keys, "Right")), true, true);
            long deadline = Environment.TickCount64 + 90000;
            while (!closed && Environment.TickCount64 < deadline)
            {
                if (window.IsActive && !down && executed == 1 && arrows == 2 && !leaked)
                {
                    Verify(true, "physical layer action once, arrow suppressed and released");
                    return;
                }
                if (leaked || executed > 1 || arrows > 2 || executed == 1 && arrows == 0)
                    throw new System.IO.InvalidDataException("Unexpected layer sequence");
                window.TestTitle.Text = arrows == 0 ? "1. Нажмите и отпустите ←" :
                    executed == 0 ? "2. Удерживая Super A, нажмите и отпустите ←" :
                    down ? "Отпустите Super A" : "3. Снова нажмите и отпустите ←";
                await Task.Delay(60);
            }
            throw new TimeoutException("Layer test incomplete");
        }
        finally { if (!closed) window.Close(); }
    }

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
