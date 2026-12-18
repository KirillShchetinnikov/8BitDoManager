namespace BitDo.Devices;

public sealed record HidDevice(
    string Path, ushort Vendor, ushort Product, ushort Revision,
    ushort UsagePage, ushort Usage, ushort InputLength, ushort OutputLength)
{
    public string Model => Product switch
    {
        0x5209 => "Retro 108",
        0x520A => "Retro 108 · 2.4 GHz",
        _ => $"8BitDo · PID {Product:X4}"
    };

    public string UsbRevision => $"{Revision >> 8:X}.{Revision & 255:X2}";
    public bool IsUsb => Path.Contains("&mi_", StringComparison.OrdinalIgnoreCase);
    public bool CanRead => Vendor == 0x2DC8 && Product == 0x5209 &&
        Path.StartsWith(@"\\?\hid#vid_2dc8&pid_5209&mi_02#", StringComparison.OrdinalIgnoreCase) &&
        UsagePage == 0x8C && Usage == 1 && InputLength == 33 && OutputLength == 33;
}
