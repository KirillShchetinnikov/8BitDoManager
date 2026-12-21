using System.Buffers.Binary;
using System.Text;

namespace BitDo.Devices;

internal static class MacroWire
{
    internal static IEnumerable<byte[]> Frames(HardwareMacro macro)
    {
        macro.ValidateWrite();
        byte[] label = new UnicodeEncoding(true, false, true).GetBytes(macro.Name);
        yield return [0x52, 0x74, macro.Key, (byte)label.Length, 0, .. label, .. new byte[28 - label.Length]];
        byte[] data = Convert.FromHexString(macro.Hex);
        for (int offset = 0; offset < data.Length;)
        {
            int length = Math.Min(offset == 0 ? 25 : 24, data.Length - offset);
            var report = new byte[33];
            report[0] = 0x52;
            report[1] = 0x76;
            report[2] = macro.Key;
            report[3] = (byte)(offset + length < data.Length ? 1 : 0);
            BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(4), (ushort)offset);
            report[6] = (byte)(data.Length <= 25 ? 26 : length);
            data.AsSpan(offset, length).CopyTo(report.AsSpan(7));
            yield return report;
            offset += length;
        }
    }

    internal static async Task SendAsync(Stream stream, HardwareMacro macro, bool remove, Action check, CancellationToken token)
    {
        macro.ValidateWrite();
        string key = Keys108.Name(macro.Key);
        if (remove)
        {
            await UsbReport.ExchangeAsync(stream, [0x52, 0x77, macro.Key, (byte)macro.Count, .. new byte[29]], key, token);
            return;
        }
        // Only the name and the final data report have an ACK.
        foreach (var frame in Frames(macro))
        {
            check();
            if (frame[1] == 0x74 || frame[3] == 0)
                await UsbReport.ExchangeAsync(stream, frame, key, token);
            else
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(1000);
                await stream.WriteAsync(frame, limit.Token);
            }
        }
    }
}
