using BitDo.Devices;
using System.IO;

namespace BitDo.Manager;

internal static class MacroCompiler
{
    private static byte Usage(int vk) => vk switch
    {
        >= 65 and <= 90 => (byte)(vk - 65 + 4),
        >= 48 and <= 57 => (byte)(vk == 48 ? 39 : vk - 49 + 30),
        >= 112 and <= 135 => (byte)(vk <= 123 ? vk - 112 + 58 : vk - 124 + 104),
        >= 96 and <= 105 => (byte)(vk == 96 ? 98 : vk - 97 + 89),
        17 or 162 => 224, 16 or 160 => 225, 18 or 164 => 226, 91 => 227,
        163 => 228, 161 => 229, 165 => 230, 92 => 231,
        13 => 40, 27 => 41, 8 => 42, 9 => 43, 32 => 44, 20 => 57,
        45 => 73, 36 => 74, 33 => 75, 46 => 76, 35 => 77, 34 => 78,
        39 => 79, 37 => 80, 40 => 81, 38 => 82,
        111 => 84, 106 => 85, 109 => 86, 107 => 87, 110 => 99,
        189 => 45, 187 => 46, 219 => 47, 221 => 48, 220 => 49, 186 => 51,
        222 => 52, 192 => 53, 188 => 54, 190 => 55, 191 => 56,
        _ => throw new InvalidDataException($"USB · VK {vk:X2}")
    };

    internal static HardwareMacro Compile(SoftwareAction macro, byte key, string name)
    {
        int repeats = 1;
        List<MacroEvent> events = [];
        foreach (var step in macro.Steps())
        {
            switch (step.Kind)
            {
                case ActionKind.Repeat: repeats = int.Parse(step.Value); break;
                case ActionKind.Wait when ushort.TryParse(step.Value, out var ms) && ms <= 60000:
                    events.Add(new(15, ms));
                    break;
                case ActionKind.Keys:
                    var keys = SoftwareAction.KeyCodes(step.Value).Select(Usage).ToArray();
                    foreach (var usage in keys) events.Add(MacroEvent.Key(usage, true));
                    foreach (var usage in keys.Reverse()) events.Add(MacroEvent.Key(usage, false));
                    break;
                default: throw new InvalidDataException("USB · Keys / Wait 0–60000");
            }
            if (events.Count > 200) throw new InvalidDataException("USB · > 200 HID");
        }
        return HardwareMacro.Create(key, name, repeats, events);
    }
}
