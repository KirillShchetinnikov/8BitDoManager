using System.Globalization;
using System.Text.RegularExpressions;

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
    public bool IsReceiver => Vendor == 0x2DC8 && Product == 0x520A &&
        Path.StartsWith(@"\\?\hid#vid_2dc8&pid_520a&mi_01#", StringComparison.OrdinalIgnoreCase);
    public bool CanRead => Vendor == 0x2DC8 && UsagePage == 0x8C && Usage == 1 &&
        InputLength == 33 && OutputLength == 33 && (IsReceiver || Product == 0x5209 &&
        Path.StartsWith(@"\\?\hid#vid_2dc8&pid_5209&mi_02#", StringComparison.OrdinalIgnoreCase));

    // One vendor collection per connected BLE keyboard. The standard input collections
    // share its address but have other collection numbers and interface GUIDs.
    private static readonly Regex BluetoothPath = new(
        @"^\\\\\?\\HID#\{00001812-0000-1000-8000-00805f9b34fb\}_Dev_VID&022dc8_PID&5209_REV&[0-9a-f]{4}_([0-9a-f]{12})&Col[0-9a-f]{2}#",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static ulong? AddressOf(string path) =>
        ulong.TryParse(BluetoothPath.Match(path).Groups[1].Value, NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var address) && address != 0 ? address : null;

    internal ulong? BluetoothAddress => Vendor == 0x2DC8 && Product == 0x5209 &&
        UsagePage == 0xFF01 && Usage == 1 && InputLength == 0 && OutputLength == 0 ? AddressOf(Path) : null;
    public bool IsBluetooth => BluetoothAddress.HasValue;

    public bool MatchesKeyboard(string path) => BluetoothAddress is ulong address
        ? AddressOf(path) == address
        : CanRead && path.StartsWith(IsReceiver ? @"\\?\HID#VID_2DC8&PID_520A&MI_02&" :
            @"\\?\HID#VID_2DC8&PID_5209&", StringComparison.OrdinalIgnoreCase);
}
