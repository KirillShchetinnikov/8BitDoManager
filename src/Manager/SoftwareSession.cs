using BitDo.Devices;

namespace BitDo.Manager;

// Gesture IDs 13–22 are stable logical slots for Super A, Super B and K1–K8.
// Resolve the actual F-key from the current hardware profile, not from a draft.
internal sealed class SoftwareSession
{
    internal static string Name(int slot) => Keys108.Name(Keys108.Buttons[slot - 13]);
    internal static Dictionary<int, int> Routes(KeyboardState? state, bool bluetooth, bool diagnostics = false)
    {
        Dictionary<int, int> result = [];
        for (int slot = 13; slot <= 22; slot++)
        {
            if (bluetooth) { result.Add(slot, slot); continue; }
            if (state == null) continue;
            var key = Keys108.Buttons[slot - 13];
            var mapping = state.Assignments.FirstOrDefault(a => a.Key == key);
            if (mapping is not { Type: 7, Value: >= 0x6800 and <= 0x7300 } ||
                !diagnostics && mapping.Value > 0x7100 || (mapping.Value & 255) != 0 ||
                state.MacroKeys.Contains(key) || state.Assignments.Count(a => a.Type == 7 && a.Value == mapping.Value) != 1)
                continue;
            result.Add((int)(mapping.Value >> 8) - 91, slot);
        }
        return result;
    }

    private readonly Presses detector;
    private readonly ActionRunner runner;
    private CancellationTokenSource lifetime = new();
    // Keep a press tied to its starting profile, including a delayed single tap and
    // the release of a key that switched profiles on hold.
    private readonly Dictionary<int, ActionSettings> sources = [];
    private readonly HashSet<int> ordinary = [];
    internal void Key(int usage, bool down)
    {
        if (!down) ordinary.Remove(usage);
        else if (ordinary.Add(usage) && detector.TakeLayer(usage) is { } gesture) Fire(gesture);
    }

    // Resolve now, run outside the low-level hook. Stop() invalidates queued work.
    internal bool CaptureLayer(int usage)
    {
        if (detector.TakeLayer(usage) is not { } gesture || Lookup(gesture) is not { } action) return false;
        var token = lifetime.Token;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeAsync(() =>
        {
            if (!token.IsCancellationRequested) Execute(action);
        });
        return true;
    }

    private int queued;
    internal ActionSettings Settings { get; private set; } = ActionSettings.Empty;
    internal bool Pending => detector.Pending;
    internal event Action<string>? ProfileChanged;
    internal event Action<Exception?>? Finished;

    internal SoftwareSession(Func<SoftwareAction, CancellationToken, Task>? execute = null)
    {
        detector = new(g => Lookup(g) != null, Fire);
        runner = new(Switch, execute);
    }

    internal void Switch(string name)
    {
        if (!Settings.Profiles.Contains(name) || Settings.Active == name) return;
        Settings = Settings with { Active = name };
        ProfileChanged?.Invoke(name);
    }

    internal void Configure(ActionSettings settings)
    {
        settings.Validate();
        Stop();
        Settings = settings;
    }

    internal void Stop()
    {
        lifetime.Cancel();
        lifetime.Dispose();
        lifetime = new();
        detector.Reset();
        ordinary.Clear();
        sources.Clear();
    }

    internal void Tick(long now)
    {
        detector.Tick(now);
        if (!detector.Pending) sources.Clear();
    }
    internal void Input(int slot, bool down, long now)
    {
        Tick(now);
        if (down && !detector.Tracking(slot)) sources[slot] = Settings;
        detector.Input(slot, down, now);
        if (!detector.Tracking(slot)) sources.Remove(slot);
    }

    private SoftwareAction? Lookup(ButtonGesture gesture) =>
        sources.GetValueOrDefault(gesture.Key, Settings).Find(gesture);

    private void Fire(ButtonGesture gesture)
    {
        var action = Lookup(gesture);
        if (action == null) return;
        Execute(action);
    }

    internal async void Execute(SoftwareAction action)
    {
        if (queued >= 32) { Finished?.Invoke(new InvalidOperationException("Queue full")); return; }
        var token = lifetime.Token;
        queued++;
        try
        {
            await runner.RunAsync(action, token);
            if (!token.IsCancellationRequested) Finished?.Invoke(null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Finished?.Invoke(ex); }
        finally { queued--; }
    }
}
