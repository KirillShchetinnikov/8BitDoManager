using System.Buffers.Binary;

namespace BitDo.Devices;

internal static class UsbReport
{
    // DOS-5209-JP108-HID framing. In the 1.1.5r handler at 0xF820 the self-mapping
    // with no modifier clears the entire slot. Type 07 with zero value can leave a type byte.
    internal static byte[] Report(byte key, Assignment? mapping)
    {
        if (!KeyMappingTrial.CanEncode(key, mapping))
            throw new InvalidDataException($"Unsupported mapping for {Keys108.Name(key)}.");
        var report = new byte[33];
        ReadOnlySpan<byte> prefix = [0x52, 0xFA, 0x03, 0x0C, 0, 0xAA, 0x09, 0x71, key];
        prefix.CopyTo(report);
        report[9] = mapping?.Type ?? 7;
        BinaryPrimitives.WriteUInt32LittleEndian(report.AsSpan(10), mapping?.Value ?? (uint)key << 8);
        return report;
    }

    internal static async Task ExchangeAsync(Stream stream, byte[] report, string name, CancellationToken token)
    {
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
                throw new InvalidDataException($"Неожиданный ответ на изменение {name} ({Convert.ToHexString(reply.AsSpan(0, length))}). Требуется перечитать профиль.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException($"Нет подтверждения {name}. Требуется перечитать профиль.");
        }
    }
}
