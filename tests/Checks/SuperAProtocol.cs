using BitDo.Devices;
using System.Buffers.Binary;

// Only the probe knows the mapping report. The Manager and its HID reader never build it.
internal static class SuperAProtocol
{
    internal const ushort F13 = 0x6800;
    internal static readonly Assignment Target = new(Keys108.SuperA, 7, F13);

    // Called after BackupFile has validated the full capture. A mapping on its own must
    // never require creating, renaming or clearing the keyboard's profile.
    internal static string? BlockReason(Backup snapshot)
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
        if (state.Assignments.Any(a => a.Key == Keys108.SuperA && !CanEncode(a)))
            return "В исходном назначении Super A есть байт FF. Точный возврат не подтверждён.";
        return null;
    }

    // Firmware 1.1.5r skips FF bytes when merging slots (0x885C).
    private static bool CanEncode(Assignment mapping) => mapping.Key == Keys108.SuperA &&
        SuperATrial.KnownAction(mapping) && !BitConverter.GetBytes(mapping.Value).Contains((byte)0xFF);

    // DOS-5209-JP108-HID framing. In the 1.1.5r handler at 0xF820 the self-mapping
    // with no modifier clears the entire slot. Type 07 with zero value can leave a type byte.
    internal static byte[] Report(Assignment? mapping)
    {
        if (mapping != null && !CanEncode(mapping))
            throw new InvalidDataException("Unsupported Super A mapping.");
        var report = new byte[33];
        ReadOnlySpan<byte> prefix = [0x52, 0xFA, 0x03, 0x0C, 0, 0xAA, 0x09, 0x71, Keys108.SuperA];
        prefix.CopyTo(report);
        report[9] = mapping?.Type ?? 7;
        BinaryPrimitives.WriteUInt32LittleEndian(report.AsSpan(10), mapping?.Value ?? (uint)Keys108.SuperA << 8);
        return report;
    }

    internal static async Task ExchangeAsync(Stream stream, Assignment? mapping, CancellationToken token)
    {
        var report = Report(mapping);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            token.ThrowIfCancellationRequested();
            await stream.WriteAsync(report, limit.Token);
            var reply = new byte[33];
            int length = await stream.ReadAsync(reply, limit.Token);
            if (length != reply.Length || reply is not [0x54, 0xE4, 8, ..] ||
                reply.AsSpan(3).ContainsAnyExcept((byte)0))
                throw new InvalidDataException("Неожиданный ответ на изменение Super A. Требуется перечитать профиль.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Нет подтверждения Super A. Требуется перечитать профиль.");
        }
    }

    internal static string Describe(Backup snapshot)
    {
        var reason = BlockReason(snapshot);
        if (reason != null) return $"Только просмотр. {reason}";
        var previous = snapshot.State.Assignments.SingleOrDefault(a => a.Key == Keys108.SuperA);
        if (previous == Target) return "Super A уже назначена на F13. Изменений нет.";
        return $"Super A · {previous?.Hex ?? "не назначено"} → F13 → исходное назначение" +
            $"\nПроба   {Convert.ToHexString(Report(Target))}\nВозврат {Convert.ToHexString(Report(previous))}";
    }
}
