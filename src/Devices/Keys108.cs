namespace BitDo.Devices;

public static class Keys108
{
    public const byte SuperA = 0xE9;
    public const byte SuperB = 0xE8;
    private static readonly byte[] Extra = [SuperA, SuperB, 240, 241, 238, 239, 236, 237, 234, 235];
    public static IReadOnlyList<byte> Buttons { get; } = Array.AsReadOnly(Extra);
    public static IReadOnlyList<byte> Remappable { get; } = Array.AsReadOnly(Enumerable.Range(0, 256)
        .Select(id => (byte)id).Where(IsKnown).ToArray());

    // Standard keyboard usages except non-US #, Num Lock and Right Win.
    public static bool IsKnown(byte key) => key is >= 4 and <= 0x63 and not (0x32 or 0x53)
        or >= 0xE0 and <= 0xE6 or >= 232 and <= 241;

    public static string Name(byte key) => Array.IndexOf(Extra, key) switch
    {
        0 => "Super A", 1 => "Super B", -1 => Usage(key),
        int index => $"K{index - 1}"
    };

    private static readonly string[] Editing =
        ["Enter", "Esc", "Backspace", "Tab", "Space", "-", "=", "[", "]", "\\", "#", ";", "'", "~", ",", ".", "/", "Caps Lock"];
    private static readonly string[] Navigation =
        ["Print Screen", "Scroll Lock", "Pause", "Insert", "Home", "Page Up", "Delete", "End", "Page Down",
         "Right", "Left", "Down", "Up", "Num Lock", "Num /", "Num *", "Num -", "Num +", "Num Enter"];
    private static readonly string[] Modifiers =
        ["L Ctrl", "L Shift", "L Alt", "L Win", "R Ctrl", "R Shift", "R Alt", "R Win"];

    public static string Usage(byte key) => key switch
    {
        >= 4 and <= 29 => ((char)('A' + key - 4)).ToString(),
        >= 30 and <= 39 => ((key - 29) % 10).ToString(),
        >= 0x28 and <= 0x39 => Editing[key - 0x28],
        >= 0x3A and <= 0x45 => $"F{key - 0x3A + 1}",
        >= 0x46 and <= 0x58 => Navigation[key - 0x46],
        >= 0x59 and <= 0x62 => $"Num {(key - 0x58) % 10}",
        0x63 => "Num .", 0x65 => "Menu",
        >= 0x68 and <= 0x73 => $"F{key - 0x68 + 13}",
        >= 0xE0 and <= 0xE7 => Modifiers[key - 0xE0],
        _ => $"HID 0x{key:X2}"
    };
}
