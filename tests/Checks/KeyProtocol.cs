using BitDo.Devices;

// The probe and Manager share the verified USB framing.
internal sealed class KeyProtocol
{
    internal static readonly KeyProtocol SuperA = new(Keys108.SuperA);
    internal byte Key { get; }
    internal int Function { get; }
    internal string Name => Keys108.Name(Key);
    internal string Shortcut => $"F{Function}";
    internal Assignment Target { get; }
    internal byte? DirectKey => Keys108.Buttons.Contains(Key) ? null : Key;

    internal KeyProtocol(byte key, int function = 13)
    {
        if (!Keys108.IsKnown(key)) throw new ArgumentOutOfRangeException(nameof(key));
        if (function is < 13 or > 24) throw new ArgumentOutOfRangeException(nameof(function));
        Key = key;
        Function = function;
        Target = new(key, 7, (uint)(function + 91) << 8);
    }

    internal static KeyProtocol Parse(string source, string action)
    {
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var key = Keys108.Remappable.SingleOrDefault(id => Same(source, Keys108.Name(id)) ||
            Same(source, $"0x{id:X2}") || Same(source, Keys108.Name(id).Replace(' ', '-')));
        var fn = Enumerable.Range(13, 12).SingleOrDefault(i => Same(action, $"F{i}"));
        if (key == 0 || fn == 0)
            throw new ArgumentException("Нужны клавиша из --key-list и действие F13–F24.");
        return new(key, fn);
    }

    // Called after BackupFile has validated the full capture. A mapping on its own must
    // never require creating, renaming or clearing the keyboard's profile.
    internal string? BlockReason(Backup snapshot)
    {
        var state = snapshot.State;
        var reason = ProfileNamePlan.CheckUsb(snapshot);
        if (reason != null) return reason switch
        {
            ProfileNameStatus.WiredOnly => "Для пробы нужна проводная Retro 108 (5209).",
            ProfileNameStatus.UnsupportedVersion => "Проба рассчитана на USB-ревизию 0114 и прошивку 1.1.5r.",
            ProfileNameStatus.Macros => "Не прочитаны шаги макросов.",
            ProfileNameStatus.UnknownSettings => "Есть неизвестные назначения, блокировки или дополнительные данные клавиш.",
            _ => "Не удалось подтвердить ответы проводной Retro 108 и индекс назначений."
        };
        if (state.Assignments.Any(a => a.Key == Key && !KeyMappingTrial.CanEncode(Key, a)))
            return $"Нельзя точно восстановить исходное назначение {Name} из-за FF или команды очистки.";
        return null;
    }

    internal byte[] Report(Assignment? mapping) => UsbReport.Report(Key, mapping);

    internal Task ExchangeAsync(Stream stream, Assignment? mapping, CancellationToken token) =>
        UsbReport.ExchangeAsync(stream, Report(mapping), Name, token);

    internal string Describe(Backup snapshot)
    {
        var reason = BlockReason(snapshot);
        if (reason != null) return $"Только просмотр. {reason}";
        var previous = snapshot.State.Assignments.SingleOrDefault(a => a.Key == Key);
        if (previous == Target) return $"{Name} → {Shortcut} уже задано. Изменений нет.";
        string warning = string.IsNullOrWhiteSpace(snapshot.State.Profile)
            ? "Без имени кнопка Profile не включится.\n" : "";
        if (DirectKey.HasValue && previous == null && snapshot.State.DirectKey != Key)
            warning += $"Перед пробой потребуется прямое чтение 83 {Key:X2}.\n";
        string empty = DirectKey.HasValue ? "стандартное действие" : "не назначено";
        return $"{warning}{Name} (0x{Key:X2}) · {previous?.Hex ?? empty} → {Shortcut} → исходное назначение" +
            $"\nПроба   {Convert.ToHexString(Report(Target))}\nВозврат {Convert.ToHexString(Report(previous))}";
    }
}
