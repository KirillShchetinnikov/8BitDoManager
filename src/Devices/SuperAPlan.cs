namespace BitDo.Devices;

// The expected profile contains settings only. Raw reports always belong to an actual reading.
public sealed class SuperAPlan
{
    public HidDevice Device { get; }
    public KeyboardState Original { get; }
    public Assignment? Before { get; }
    public Assignment After { get; }
    public bool HasChange => Before != After;
    public ProfilePreview Expected { get; }

    public SuperAPlan(HidDevice device, KeyboardState original, ushort usage)
    {
        Device = device;
        Original = original with
        {
            Assignments = Array.AsReadOnly(original.Assignments.ToArray()),
            MacroKeys = Array.AsReadOnly(original.MacroKeys.ToArray()),
            Responses = Array.AsReadOnly(original.Responses.ToArray())
        };
        Before = Original.Assignments.SingleOrDefault(a => a.Key == Keys108.SuperA);
        After = new(Keys108.SuperA, 7, usage);
        var mappings = Original.Assignments.ToList();
        if (Before == null) mappings.Add(After);
        else mappings[mappings.IndexOf(Before)] = After;
        Expected = new(Original.Profile, Original.Locks, mappings.AsReadOnly()) { MacroKeys = Original.MacroKeys };
    }
}
