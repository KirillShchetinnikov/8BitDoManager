using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace BitDo.Manager;

internal sealed partial class KeyLighting
{
    internal event Action<int, bool>? MediaKey;
    private readonly Dictionary<(nint Device, byte Report), (bool Mute, bool Calc)> mediaState = [];

    // RAWINPUTHID may carry multiple reports. The report ID and layout vary by transport.
    private void ReadMedia(nint device, ReadOnlySpan<byte> raw)
    {
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(raw);
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(raw[4..]);
        if (size < 2 || count == 0 || (ulong)size * count > (ulong)(raw.Length - 8)) return;
        byte[]? descriptor = null;
        if (diagnostic)
        {
            const uint preparsedData = 0x20000005;
            uint length = 0;
            if (GetDescriptor(device, preparsedData, null, ref length) != 0 || length is 0 or > 65536) return;
            descriptor = new byte[length];
            if (GetDescriptor(device, preparsedData, descriptor, ref length) != descriptor.Length) return;
        }
        var usages = new ushort[64];
        for (int i = 0; i < count; i++)
        {
            var report = raw.Slice(8 + i * (int)size, (int)size);
            if (sink && report[1..].ContainsAnyExcept((byte)0))
                WheelReport?.Invoke("Consumer HID · " + Convert.ToHexString(report[..Math.Min(16, report.Length)]));
            if (descriptor == null) continue;
            uint used = (uint)usages.Length;
            if (HidP_GetUsages(0, 12, 0, usages, ref used, descriptor, report.ToArray(), size) == 0x00110000 &&
                used <= usages.Length)
                DispatchMedia(device, report[0], usages.AsSpan(0, (int)used));
        }
    }

    internal void DispatchMedia(nint device, byte report, ReadOnlySpan<ushort> usages)
    {
        var before = mediaState.GetValueOrDefault((device, report));
        bool mute = usages.Contains((ushort)0xE2), calc = usages.Contains((ushort)0x192);
        mediaState[(device, report)] = (mute, calc);
        if (mute != before.Mute) MediaKey?.Invoke(RetroLayout.Mute, mute);
        if (calc != before.Calc) MediaKey?.Invoke(RetroLayout.Calculator, calc);
    }

    [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfoW", ExactSpelling = true)]
    private static extern uint GetDescriptor(nint device, uint command, [Out] byte[]? data, ref uint size);

    [DllImport("hid.dll", ExactSpelling = true)]
    private static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages,
        ref uint length, byte[] descriptor, byte[] report, uint reportLength);
}
