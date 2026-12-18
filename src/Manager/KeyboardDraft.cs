using BitDo.Devices;

namespace BitDo.Manager;

// Choices are local previews. No requests, profile serialization or device handles.
internal sealed record DraftAction(string Ru, string En, string Shortcut, ushort Usage)
{
    internal string Title(Presentation ui) => ui.T(Ru, En);
    internal static readonly IReadOnlyList<DraftAction> Choices =
    [
        new("Копировать", "Copy", "Ctrl+C", 0x06E0),
        new("Вставить", "Paste", "Ctrl+V", 0x19E0),
        new("Вырезать", "Cut", "Ctrl+X", 0x1BE0),
        new("Отменить действие", "Undo action", "Ctrl+Z", 0x1DE0),
        new("Сохранить", "Save", "Ctrl+S", 0x16E0),
        new("Смена окна", "Switch window", "Alt+Tab", 0x2BE2),
        new("Escape", "Escape", "Esc", 0x2900),
        new("Пауза", "Pause", "Pause", 0x4800),
        .. Enumerable.Range(13, 12).Select(i => new DraftAction("Клавиша", "Key", $"F{i}", (ushort)((i + 91) << 8)))
    ];
}

internal sealed class KeyboardDraft
{
    private HidDevice? device;
    private KeyboardState? original;
    private readonly Dictionary<byte, DraftAction> changes = [];
    internal IReadOnlyDictionary<byte, DraftAction> Changes => changes;

    internal SuperAPlan? SuperA => device != null && original != null &&
        changes.TryGetValue(Keys108.SuperA, out var action)
        ? new(device, original, action.Usage) : null;

    // Keep edits across a refresh of the same settings, including a change in battery level.
    internal bool Update(HidDevice? source, KeyboardState? state)
    {
        bool discard = changes.Count > 0 && (state == null || original == null || device != source ||
            state.Firmware != original.Firmware || state.Profile != original.Profile || state.Locks != original.Locks ||
            !state.Assignments.OrderBy(a => a.Key).SequenceEqual(original.Assignments.OrderBy(a => a.Key)) ||
            !state.MacroKeys.Order().SequenceEqual(original.MacroKeys.Order()));
        if (discard) Clear();
        device = source;
        original = state;
        return discard;
    }

    internal void Set(byte key, DraftAction? value)
    {
        if (original == null || !Keys108.IsKnown(key)) return;
        var assignment = original.Assignments.FirstOrDefault(a => a.Key == key);
        if (value == null || assignment is { Type: 7 } && assignment.Value == value.Usage &&
            !original.MacroKeys.Contains(key))
            changes.Remove(key);
        else
            changes[key] = value;
    }

    internal void Clear() => changes.Clear();
}
