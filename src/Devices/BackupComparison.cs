namespace BitDo.Devices;

public enum Compatibility { Match, Offline, DeviceMismatch, MissingFirmware, FirmwareMismatch }
public enum Field { Profile, Lock, Assignment, Macros }
public readonly record struct Change(Field Field, byte Id = 0);
public sealed record ProfilePreview(string Profile, byte Locks, IReadOnlyList<Assignment> Assignments)
{
    public IReadOnlyList<byte> MacroKeys { get; init; } = [];
}

public sealed class BackupComparison
{
    private readonly Backup? current;
    private readonly Backup saved;

    public Compatibility Status { get; }
    public bool HasMacros { get; }
    public bool HasUnknownSettings { get; }
    public IReadOnlyList<Change> Changes { get; }
    public bool CanPreview => Status == Compatibility.Match && !HasMacros && !HasUnknownSettings;

    public BackupComparison(Backup? current, Backup saved)
    {
        this.current = current;
        this.saved = saved;
        var source = saved.State;
        var live = current?.State;
        Status = current == null ? Compatibility.Offline :
            current.Device != saved.Device ? Compatibility.DeviceMismatch :
            live!.Firmware == null || source.Firmware == null ? Compatibility.MissingFirmware :
            live.Firmware != source.Firmware ? Compatibility.FirmwareMismatch : Compatibility.Match;
        HasMacros = source.MacroKeys.Count > 0 || live?.MacroKeys.Count > 0;
        HasUnknownSettings = Unknown(source) || live != null && Unknown(live);
        Changes = live == null ? [] : Differences(live, source).ToArray();
    }

    private static bool Unknown(KeyboardState state) => state.Locks > 7 || state.Assignments.Any(a => a.Type switch
    {
        7 => a.Value > 0xFFFF || (byte)a.Value is not (0 or >= 0xE0 and <= 0xE7),
        12 => a.Value > 0xFFFF,
        1 => (a.Value & 0x00FFFF00) != 0,
        _ => true
    });

    internal static IEnumerable<Change> Differences(KeyboardState live, KeyboardState saved)
    {
        if (live.Profile != saved.Profile) yield return new(Field.Profile);
        for (int bit = 1; bit <= 128; bit <<= 1)
            if (((live.Locks ^ saved.Locks) & bit) != 0) yield return new(Field.Lock, (byte)bit);
        var left = live.Assignments.ToDictionary(a => a.Key);
        var right = saved.Assignments.ToDictionary(a => a.Key);
        foreach (var key in left.Keys.Union(right.Keys).Order())
            if (left.GetValueOrDefault(key) != right.GetValueOrDefault(key))
                yield return new(Field.Assignment, key);
        if (!live.MacroKeys.Order().SequenceEqual(saved.MacroKeys.Order()) ||
            !(live.MacroData ?? []).OrderBy(m => m.Key).SequenceEqual((saved.MacroData ?? []).OrderBy(m => m.Key)))
            yield return new(Field.Macros);
    }

    // No transport, commands, firmware or HID reports are part of the preview.
    public ProfilePreview Preview(IEnumerable<Change> selected)
    {
        if (!CanPreview) throw new InvalidOperationException("Preview unavailable");
        var live = current!.State;
        var source = saved.State;
        var name = live.Profile;
        var locks = live.Locks;
        var mappings = live.Assignments.ToDictionary(a => a.Key);
        foreach (var change in selected.Distinct())
        {
            if (!Changes.Contains(change)) throw new ArgumentException(nameof(selected));
            switch (change.Field)
            {
                case Field.Profile:
                    name = source.Profile;
                    break;
                case Field.Lock:
                    locks = (byte)((locks & ~change.Id) | (source.Locks & change.Id));
                    break;
                case Field.Assignment:
                    var replacement = source.Assignments.SingleOrDefault(a => a.Key == change.Id);
                    if (replacement == null) mappings.Remove(change.Id);
                    else mappings[change.Id] = replacement;
                    break;
            }
        }
        return new(name, locks, mappings.Values.OrderBy(a => a.Key).ToArray());
    }
}
