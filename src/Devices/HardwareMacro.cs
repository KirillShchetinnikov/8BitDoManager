namespace BitDo.Devices;

public readonly record struct MacroEvent(byte Code, ushort Value)
{
    public static MacroEvent Key(byte usage, bool down) =>
        new((byte)((down ? 0x80 : 0) | (usage >= 0xE0 ? 3 : 1)), usage);
}

public sealed record HardwareMacro(byte Key, string Name, string Hex)
{
    public int Count => (Hex.Length / 2 - 4) / 3;
    public static HardwareMacro Create(byte key, string name, int repeats, IEnumerable<MacroEvent> events)
    {
        if (repeats is < 1 or > 99) throw new InvalidDataException("Repeat 1–99");
        var steps = events.Take(201).ToArray();
        if (steps.Length is < 1 or > 200) throw new InvalidDataException("1–200 HID");
        List<byte> data = [1, (byte)repeats, 0, (byte)steps.Length];
        foreach (var step in steps) data.AddRange([step.Code, (byte)step.Value, (byte)(step.Value >> 8)]);
        var macro = new HardwareMacro(key, name, Convert.ToHexString(data.ToArray()));
        macro.ValidateWrite();
        return macro;
    }

    public MacroEvent[] Decode()
    {
        if (Hex.Length is < 14 or > 1208 || !Hex.All(char.IsAsciiHexDigit) || Hex.Length != 8 + Count * 6)
            throw new InvalidDataException("Macro bytes");
        var data = Convert.FromHexString(Hex);
        if (data[3] != Count) throw new InvalidDataException("Macro size");
        var result = new MacroEvent[Count];
        for (int i = 0, p = 4; i < Count; i++, p += 3)
            result[i] = new(data[p], (ushort)(data[p + 1] | data[p + 2] << 8));
        return result;
    }

    public void ValidateWrite()
    {
        var events = Decode();
        try { new System.Text.UnicodeEncoding(true, false, true).GetByteCount(Name); }
        catch (System.Text.EncoderFallbackException ex) { throw new InvalidDataException("Macro name", ex); }
        if (!Keys108.IsKnown(Key) || string.IsNullOrWhiteSpace(Name) || Name.Length > 14 ||
            Name.Any(char.IsControl) || Convert.FromHexString(Hex) is not [1, >= 1 and <= 99, 0, ..])
            throw new InvalidDataException("Macro header / name (1–14)");
        HashSet<ushort> held = [];
        bool hasKey = false;
        foreach (var (code, value) in events)
        {
            if (code == 15 && value <= 60000) continue;
            bool valid = code switch
            {
                1 or 0x81 => value is >= 4 and <= 0x73,
                3 or 0x83 => value is >= 0xE0 and <= 0xE7,
                _ => false
            };
            if (!valid || !(code >= 128 ? held.Add(value) : held.Remove(value)))
                throw new InvalidDataException("HID / Wait 0–60000");
            hasKey = true;
        }
        if (!hasKey || held.Count != 0) throw new InvalidDataException("Unbalanced macro");
    }
}
