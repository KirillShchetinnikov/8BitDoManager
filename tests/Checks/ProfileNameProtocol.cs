using BitDo.Devices;
using System.Text;

// Only the standalone checks know the wire format. There is deliberately no clear operation.
internal static class ProfileNameProtocol
{
    internal static IReadOnlyList<byte[]> Reports(string name)
    {
        if (LocalProfile.ValidName(name) != name) throw new InvalidDataException("Недопустимое имя профиля.");
        var bytes = Encoding.BigEndianUnicode.GetBytes(name);
        List<byte[]> reports = [];
        for (int offset = 0; offset < bytes.Length; offset += 29)
        {
            int length = Math.Min(29, bytes.Length - offset);
            var report = new byte[33];
            report[0] = 0x52;
            report[1] = 0x70;
            report[2] = (byte)length;
            report[3] = (byte)(offset + length < bytes.Length ? 1 : 0);
            bytes.AsSpan(offset, length).CopyTo(report.AsSpan(4));
            reports.Add(report);
        }
        return reports;
    }

    internal static string Describe(LocalProfile profile, Backup current)
    {
        var status = ProfileNamePlan.Compare(profile, current);
        if (status != ProfileNameStatus.Ready) return Reason(status);
        var packets = Reports(profile.Name).Select(report => Convert.ToHexString(report));
        return $"Только имя · без имени → {profile.Name}\n" +
            $"Назначений {current.State.Assignments.Count} · блокировки {current.State.Locks:X2} · без изменений\n" +
            string.Join("\n", packets);
    }

    internal static string Reason(ProfileNameStatus status) => status switch
    {
        ProfileNameStatus.Matches => "Имя и настройки уже совпадают.",
        ProfileNameStatus.WiredOnly => "Нужны данные проводной Retro 108.",
        ProfileNameStatus.UnsupportedVersion => "Требуются USB-ревизия 0114 и прошивка 1.1.5r.",
        ProfileNameStatus.Macros => "Не прочитаны шаги макросов.",
        ProfileNameStatus.UnknownSettings => "Есть неизвестные назначения, блокировки или данные клавиш.",
        ProfileNameStatus.SettingsChanged => "Назначения или блокировки отличаются от исходных.",
        ProfileNameStatus.AlreadyNamed => "У профиля уже есть имя. Переименование и сброс исключены.",
        ProfileNameStatus.InvalidName => "Не удалось подтвердить точную кодировку имени.",
        _ => "Не удалось подтвердить все ответы проводной Retro 108."
    };
}
