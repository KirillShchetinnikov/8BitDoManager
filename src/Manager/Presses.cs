namespace BitDo.Manager;

internal enum Press { Single, Double, Long, Hold, Release, Chord, Layer }
internal readonly record struct ButtonGesture(int Key, Press Press, int Other = 0)
{
    internal static ButtonGesture Pair(int a, int b) => new(Math.Min(a, b), Press.Chord, Math.Max(a, b));
}

// All input and timer ticks run on the window dispatcher. Times are monotonic milliseconds.
internal sealed class Presses(Func<ButtonGesture, bool> bound, Action<ButtonGesture> emit)
{
    internal const int DoubleMs = 300, HoldMs = 350, LongMs = 700;
    private sealed class Down(long start, bool second)
    {
        internal readonly long Start = start;
        internal bool Second = second, Chord, Held, Long;
    }

    private readonly Dictionary<int, Down> down = [];
    private readonly Dictionary<int, long> waiting = [];
    internal bool Pending => down.Count != 0 || waiting.Count != 0;
    internal bool Tracking(int slot) => down.ContainsKey(slot) || waiting.ContainsKey(slot);
    internal void Reset() { down.Clear(); waiting.Clear(); }

    private void Fire(ButtonGesture trigger)
    {
        if (bound(trigger)) emit(trigger);
    }

    internal bool IsDown(int slot) => down.ContainsKey(slot);

    internal ButtonGesture? TakeLayer(int usage)
    {
        foreach (var (slot, state) in down.Reverse())
        {
            var gesture = new ButtonGesture(slot, Press.Layer, usage);
            if (state.Chord || !bound(gesture)) continue;
            state.Held = state.Long = true;
            return gesture;
        }
        return null;
    }

    internal void Tick(long now)
    {
        if (!Pending) return;
        foreach (var (key, deadline) in waiting.ToArray())
            if (now >= deadline && waiting.Remove(key)) Fire(new(key, Press.Single));
        foreach (var (key, state) in down.ToArray())
        {
            if (state.Chord || !down.ContainsKey(key)) continue;
            if (!state.Held && now - state.Start >= HoldMs && bound(new(key, Press.Hold)))
            {
                state.Held = true;
                Fire(new(key, Press.Hold));
            }
            if (!state.Long && now - state.Start >= LongMs && bound(new(key, Press.Long)))
            {
                state.Long = true;
                Fire(new(key, Press.Long));
            }
        }
    }

    internal void Input(int key, bool pressed, long now)
    {
        Tick(now);
        if (pressed)
        {
            if (down.ContainsKey(key)) return;
            var state = new Down(now, waiting.Remove(key));
            down.Add(key, state);
            foreach (var (other, previous) in down)
            {
                if (key == other || previous.Chord || previous.Held || previous.Long) continue;
                var pair = ButtonGesture.Pair(key, other);
                if (!bound(pair)) continue;
                state.Chord = previous.Chord = true;
                Fire(pair);
                break;
            }
        }
        else if (down.Remove(key, out var released))
        {
            if (released.Chord) return;
            if (!released.Held && !released.Long)
            {
                if (released.Second) Fire(new(key, Press.Double));
                else if (bound(new(key, Press.Double))) waiting[key] = now + DoubleMs;
                else Fire(new(key, Press.Single));
            }
            Fire(new(key, Press.Release));
        }
    }
}
