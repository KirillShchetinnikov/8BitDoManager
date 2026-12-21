using System.Windows;

namespace BitDo.Manager;

public partial class App : Application
{
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? listener;

    private void StartManager(object sender, StartupEventArgs e)
    {
        activate = new(false, EventResetMode.AutoReset, @"Local\8BitDoManager.Show", out bool first);
        if (!first)
        {
            activate.Set();
            Shutdown();
            return;
        }
        var window = new MainWindow();
        MainWindow = window;
        listener = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => Dispatcher.InvokeAsync(window.RestoreManager), null, Timeout.Infinite, false);
        SessionEnding += (_, _) => window.Exiting = true;
        if (window.StartHidden)
        {
            window.WindowState = WindowState.Minimized;
            void HideOnce(object sender, RoutedEventArgs args)
            {
                window.Loaded -= HideOnce;
                window.Hide();
            }
            window.Loaded += HideOnce;
        }
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        listener?.Unregister(null);
        activate?.Dispose();
        base.OnExit(e);
    }
}
