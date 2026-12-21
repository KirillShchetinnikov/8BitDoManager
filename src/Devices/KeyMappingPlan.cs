namespace BitDo.Devices;

// The expected profile contains settings only. Raw reports always belong to an actual reading.
public class KeyMappingPlan
{
    public HidDevice Device { get; }
    public KeyboardState Original { get; }
    public Assignment? Before { get; }
    public byte Key { get; }
    public Assignment? After { get; }
    public bool HasChange => Before != After;
    // Only transitions from the default slot that were physically tested on Retro 108.
    public bool UsbTested => Before == null && !Original.MacroKeys.Contains(Key) &&
        After is { Type: 7, Value: var value } && (value & 255) == 0 && Key switch
        {
            Keys108.SuperA => value is >= 0x6800 and <= 0x7300,
            Keys108.SuperB or 0x04 or 0x58 or 0xE4 => value == 0x6800,
            _ => false
        };
    public bool ReadbackTested => Key == Keys108.SuperA && Before == null && !Original.MacroKeys.Contains(Key) &&
        After is { Type: 7, Value: 0x06E0 } or { Type: 12, Value: 0xCD } or { Type: 1, Value: 1 };
    public ProfilePreview Expected { get; }

    public KeyMappingPlan(HidDevice device, KeyboardState original, byte key, ushort usage)
        : this(device, original, key, usage == key << 8 ? null : new Assignment(key, 7, usage)) { }

    public KeyMappingPlan(HidDevice device, KeyboardState original, byte key, Assignment? action)
    {
        if (!Keys108.IsKnown(key)) throw new ArgumentOutOfRangeException(nameof(key));
        if (action != null && action.Key != key) throw new ArgumentException(nameof(action));
        Key = key;
        Device = device;
        Original = original with
        {
            Assignments = Array.AsReadOnly(original.Assignments.ToArray()),
            MacroKeys = Array.AsReadOnly(original.MacroKeys.ToArray()),
            Responses = Array.AsReadOnly(original.Responses.ToArray())
        };
        Before = Original.Assignments.SingleOrDefault(a => a.Key == key);
        // The firmware clears the slot when a key maps to itself without a modifier.
        After = action;
        var mappings = Original.Assignments.ToList();
        if (After == null) mappings.RemoveAll(a => a.Key == key);
        else if (Before == null) mappings.Add(After);
        else mappings[mappings.IndexOf(Before)] = After;
        Expected = new(Original.Profile, Original.Locks, mappings.AsReadOnly()) { MacroKeys = Original.MacroKeys };
    }
}

// Preserve the original public entry point.
public sealed class SuperAPlan(HidDevice device, KeyboardState original, ushort usage)
    : KeyMappingPlan(device, original, Keys108.SuperA, usage);
