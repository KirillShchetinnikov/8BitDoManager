using BitDo.Devices;
using System.IO;
using System.Text.Json;

namespace BitDo.Manager;

internal sealed record Preferences(bool Dark = false, bool English = false, bool ExternalCollapsed = false,
    bool ToTray = false, bool StartHidden = false, int LogLevel = 0, bool UseAppIcon = false)
{
    private static readonly string FileName = Path.Combine(ManagerPaths.Data, "8BitDoManager.settings.json");

    public static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FileName)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }

    public void Save()
    {
        var temp = FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(ManagerPaths.Data);
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, FileName, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}

internal sealed record Row(byte Id, string Key, string Action, string Code);

internal sealed class Presentation(bool english)
{
    public string T(string ru, string en) => english ? en : ru;
    public string Locks(byte bits)
    {
        var labels = new List<string>();
        if ((bits & 1) != 0) labels.Add("Win");
        if ((bits & 2) != 0) labels.Add("Alt+Tab");
        if ((bits & 4) != 0) labels.Add("Alt+F4");
        if (bits > 7) labels.Add($"0x{bits & 0xF8:X2}");
        return bits == 0 ? T("Отключены", "Off") : string.Join(", ", labels);
    }

    public IEnumerable<Row> Rows(KeyboardState state, bool extraOnly)
    {
        var mappings = state.Assignments.ToDictionary(a => a.Key);
        var keys = Keys108.Buttons.AsEnumerable();
        if (!extraOnly)
            keys = keys.Union(mappings.Keys.Concat(state.MacroKeys).Order());
        foreach (byte key in keys)
        {
            mappings.TryGetValue(key, out var assignment);
            string action = Describe(assignment);
            if (state.MacroKeys.Contains(key))
                action = T("Макрос", "Macro") + (assignment == null ? "" : $" · {action}");
            yield return new(key, Keys108.Name(key), action, assignment?.Hex ?? "—");
        }
    }

    internal string Describe(Assignment? assignment)
    {
        if (assignment == null || assignment.Value == 0 && assignment.Type is 0 or 7)
            return T("Не назначено", "Unassigned");
        uint value = assignment.Value;
        if (assignment.Type == 7 && value <= 0xFFFF)
            return string.Join(" + ", new[] { (byte)value, (byte)(value >> 8) }.Where(v => v != 0).Select(Keys108.Usage));
        if (assignment.Type == 12 && value <= 0xFFFF)
            return value switch
            {
                0xB5 => T("Следующий трек", "Next track"),
                0xB6 => T("Предыдущий трек", "Previous track"),
                0xCD => T("Воспроизведение / пауза", "Play / pause"),
                0xE2 => T("Выключить звук", "Mute"),
                0xE9 => T("Громче", "Volume up"),
                0xEA => T("Тише", "Volume down"),
                _ => T("Мультимедиа", "Consumer") + $" 0x{value:X4}"
            };
        if (assignment.Type == 1)
            return value switch
            {
                1 => T("Левая кнопка мыши", "Left mouse button"),
                2 => T("Правая кнопка мыши", "Right mouse button"),
                4 => T("Средняя кнопка мыши", "Middle mouse button"),
                0x01000000 => T("Прокрутка вверх", "Scroll up"),
                0xFF000000 => T("Прокрутка вниз", "Scroll down"),
                _ => T("Мышь", "Mouse") + $" 0x{value:X8}"
            };
        return T("Неизвестный тип", "Unknown type") + $" 0x{assignment.Type:X2}";
    }
}
