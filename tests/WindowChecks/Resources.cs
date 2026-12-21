using BitDo.Manager;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

internal static partial class Program
{
    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint process, uint flags);

    private static async Task ResourceChecks(bool defaultRenderer)
    {
        if (!defaultRenderer) App.ConfigureRendering();
        int warmHandles = 0;
        using var process = Process.GetCurrentProcess();
        var windows = new List<WeakReference>();
        var timer = Stopwatch.StartNew();
        var shared = CreateWindow(0);
        for (int i = 0; i < 144; i++)
        {
            if (i == 96)
            {
                shared.Close();
                Console.WriteLine("Recreating the window for each cycle");
            }
            if (i < 96) await ExerciseAsync(shared);
            else windows.Add(await Cycle(i));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (i % 24 != 23) continue;
            await Task.Delay(1200);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            process.Refresh();
            if (i == 119) warmHandles = process.HandleCount;
            Console.WriteLine($"cycles={i+1} live={windows.Count(w => w.IsAlive)} " +
                $"managed={GC.GetTotalMemory(false)} private={process.PrivateMemorySize64} " +
                $"handles={process.HandleCount} GDI={GetGuiResources(process.Handle, 0)} " +
                $"USER={GetGuiResources(process.Handle, 1)} elapsed={timer.ElapsedMilliseconds}ms " +
                $"cpu={process.TotalProcessorTime.TotalMilliseconds:F0}ms");
        }
        // Allow one extra handle per window for runtime noise. The regression
        // retained two pairs of mutex/section handles per window after warm-up.
        if (!defaultRenderer)
            Verify(process.HandleCount - warmHandles <= 24, "no sustained handle growth after warm-up");
        Verify(windows.Take(12).All(w => !w.IsAlive), "closed windows released after repeated layout");
    }

    private static MainWindow CreateWindow(int i)
    {
        var window = new MainWindow(new(Dark: i % 2 == 0, English: i % 4 < 2),
            () => [], (_, _) => throw new Exception("Unexpected HID access"), save: _ => { });
        new WindowInteropHelper(window).EnsureHandle();
        return window;
    }

    private static async Task<WeakReference> Cycle(int i)
    {
        var window = CreateWindow(i);
        await ExerciseAsync(window);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Close();
        return new WeakReference(window);
    }

    private static async Task ExerciseAsync(MainWindow window)
    {
        await window.LoadAsync(true);
        var view = (FrameworkElement)window.Content;
        foreach (var size in new[] { new Size(1340, 778), new Size(820, 570) })
        {
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }
        for (byte level = 0; level <= 100; level += 10)
        {
            using var icon = MainWindow.LevelIcon(level);
        }
    }
}
