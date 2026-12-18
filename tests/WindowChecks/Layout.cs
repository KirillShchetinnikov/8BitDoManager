using BitDo.Devices;
using BitDo.Manager;

internal static partial class Program
{
    private static void LayoutChecks()
    {
        var board = RetroLayout.Board;
        var all = board.Concat(RetroLayout.External).ToArray();
        Verify(board.Count == 108 && all.Select(k => k.Id).Distinct().Count() == 116 &&
            all.Count(k => k.Editable) == 111 && RetroLayout.External.Select(k => k.Name)
                .SequenceEqual(Enumerable.Range(1, 8).Select(i => $"K{i}")), "complete Retro 108 and K1-K8 layout");
        Verify(board.All(a => !board.Any(b => b.Id != a.Id && a.X < b.X + b.Width && b.X < a.X + a.Width &&
            a.Y < b.Y + b.Height && b.Y < a.Y + a.Height)), "non-overlapping keys including numeric keypad");
        Verify(board.Single(k => k.Id == 232).X == 11.25 && board.Single(k => k.Id == 233).X == 12.5 &&
            board.Single(k => k.Id == 88).Height == 2, "Super B, Super A and numeric Enter positions");

        var device = new HidDevice("test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
        var state = Sample(true);
        var draft = new KeyboardDraft();
        var copy = DraftAction.Choices.First(a => a.Shortcut == "Ctrl+C");
        draft.Set(233, copy);
        Verify(draft.Changes.Count == 0, "offline preview cannot acquire edits");
        draft.Update(device, state);
        draft.Set(233, copy);
        draft.Set(83, copy);
        Verify(draft.Changes.Count == 0, "identical and fixed key assignments are ignored");
        draft.Set(4, copy);
        draft.Set(240, copy);
        draft.Set(4, null);
        Verify(!draft.Update(device, state with { BatteryEstimate = 50 }) && draft.Changes.Keys.Single() == 240 &&
            state.Assignments.Count == 2, "selective undo and refresh preserve original settings");
        Verify(draft.Update(device, Sample(false)) && draft.Changes.Count == 0, "changed profile clears draft");
        draft.Set(233, copy);
        Verify(draft.Update(device with { Path = "other" }, Sample(false)), "draft cannot cross devices");
    }
}
