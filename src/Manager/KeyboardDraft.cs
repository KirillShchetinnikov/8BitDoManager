using BitDo.Devices;

namespace BitDo.Manager;

// Choices are local previews. No requests, profile serialization or device handles.
internal sealed record DraftAction(string Ru, string En, string Shortcut, ushort Usage, byte Type = 7)
{
    internal string Title(Presentation ui) => ui.T(Ru, En);
    internal KeyMappingPlan Plan(HidDevice device, KeyboardState original, byte key) =>
        Type == 7 ? new(device, original, key, Usage) :
        new(device, original, key, Type == 0 ? null : new Assignment(key, Type, Usage));

    internal static DraftAction Combo(byte modifier, byte key) =>
        new("Сочетание", "Shortcut", $"{Keys108.Usage(modifier)}+{Keys108.Usage(key)}",
            (ushort)(key << 8 | modifier));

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
        new("Сбросить назначение", "Reset mapping", "↺", 0, 0),
        new("Воспроизведение / пауза", "Play / pause", "▶Ⅱ", 0xCD, 12),
        new("Предыдущий трек", "Previous track", "Prev", 0xB6, 12),
        new("Следующий трек", "Next track", "Next", 0xB5, 12),
        new("Выключить звук", "Mute", "Mute", 0xE2, 12),
        new("Громче", "Volume up", "Vol+", 0xE9, 12),
        new("Тише", "Volume down", "Vol−", 0xEA, 12),
        new("Левая кнопка мыши", "Left mouse button", "LMB", 1, 1),
        new("Правая кнопка мыши", "Right mouse button", "RMB", 2, 1),
        new("Средняя кнопка мыши", "Middle mouse button", "MMB", 4, 1),
        .. Enumerable.Range(13, 12).Select(i => new DraftAction("Клавиша", "Key", $"F{i}", (ushort)((i + 91) << 8)))
    ];
}

internal sealed class KeyboardDraft
{
    internal bool Local { get; init; }
    internal static Assignment? Resolve(byte key, DraftAction value) =>
        value.Type == 0 || value.Type == 7 && value.Usage == key << 8 ? null : new(key, value.Type, value.Usage);

    internal KeyboardState Preview(KeyboardState source)
    {
        var entries = source.Assignments.Where(a => !changes.ContainsKey(a.Key)).ToList();
        foreach (var (key, value) in changes)
            if (Resolve(key, value) is { } mapping) entries.Add(mapping);
        return source with { Assignments = entries };
    }

    private HidDevice? device;
    private KeyboardState? original;
    private readonly Dictionary<byte, DraftAction> changes = [];
    internal IReadOnlyDictionary<byte, DraftAction> Changes => changes;

    // A trial always starts from the last reading, never from another draft entry.
    internal KeyMappingPlan? PlanFor(byte key) => device != null && original != null &&
        changes.TryGetValue(key, out var action) ? action.Plan(device, original, key) : null;

    // Keep unrelated edits only across a verified write made by this window.
    internal void Accept(KeyboardState verified)
    {
        original = verified;
        foreach (var (key, action) in changes.ToArray()) Set(key, action);
    }

    // Keep edits across a refresh of the same settings, including a change in battery level.
    internal bool Update(HidDevice? source, KeyboardState? state)
    {
        bool discard = changes.Count > 0 && (state == null || original == null || device != source ||
            state.Firmware != original.Firmware || state.Profile != original.Profile || !Local && state.Locks != original.Locks ||
            !state.Assignments.OrderBy(a => a.Key).SequenceEqual(original.Assignments.OrderBy(a => a.Key)) ||
            !Local && !state.MacroKeys.Order().SequenceEqual(original.MacroKeys.Order()));
        if (discard) Clear();
        device = source;
        original = state;
        return discard;
    }

    internal void Set(byte key, DraftAction? value)
    {
        if (original == null || !Local && device == null || !Keys108.IsKnown(key)) return;
        if (value == null || !original.MacroKeys.Contains(key) &&
            (Local ? original.Assignments.SingleOrDefault(a => a.Key == key) == Resolve(key, value) : !value.Plan(device!, original, key).HasChange))
            changes.Remove(key);
        else
            changes[key] = value;
    }

    internal void Clear() => changes.Clear();
}
