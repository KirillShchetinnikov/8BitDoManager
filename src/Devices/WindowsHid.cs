using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace BitDo.Devices;

public static class WindowsHid
{
    // Enumerate the present HID interface paths without subscribing to keyboard input.
    private static string[] Paths()
    {
        HidD_GetHidGuid(out var guid);
        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint result = CM_Get_Device_Interface_List_SizeW(out int length, ref guid, 0, 0);
            if (result != 0) throw new IOException($"CM_Get_Device_Interface_List_Size 0x{result:X}");
            var names = new char[length];
            result = CM_Get_Device_Interface_ListW(ref guid, 0, names, length, 0);
            if (result == 0x1A) continue; // CR_BUFFER_SMALL if devices changed during enumeration.
            if (result != 0) throw new IOException($"CM_Get_Device_Interface_List 0x{result:X}");
            return new string(names).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }
        throw new IOException("HID enumeration changed repeatedly.");
    }

    public static IReadOnlyList<HidDevice> Discover()
    {
        var devices = new List<HidDevice>();
        foreach (var path in Paths())
        {
            // Ordinary collections also allow a metadata handle with zero desired access.
            using var handle = CreateFileW(path, 0, 3, 0, 3, 0, 0);
            if (handle.IsInvalid) continue;
            var device = Describe(path, handle);
            if (device != null) devices.Add(device);
        }
        return OrderDevices(devices);
    }

    internal static HidDevice[] OrderDevices(IEnumerable<HidDevice> devices) =>
        // A plugged-in receiver stays present even when the keyboard switches to Bluetooth.
        devices.OrderByDescending(d => d.CanRead && !d.IsReceiver).ThenByDescending(d => d.IsBluetooth)
            .ThenByDescending(d => d.CanRead)
            .ThenBy(d => d.Path, StringComparer.OrdinalIgnoreCase).ToArray();

    private static HidDevice? Describe(string path, SafeFileHandle handle)
    {
        var info = new Attributes { Size = Marshal.SizeOf<Attributes>() };
        if (!HidD_GetAttributes(handle, ref info) || info.Vendor != 0x2DC8) return null;
        if (!HidD_GetPreparsedData(handle, out var data)) return null;
        try
        {
            if (HidP_GetCaps(data, out var caps) != 0x00110000) return null;
            return new(path, info.Vendor, info.Product, info.Version,
                caps.UsagePage, caps.Usage, caps.InputLength, caps.OutputLength);
        }
        finally { HidD_FreePreparsedData(data); }
    }

    public static async Task<(byte? Level, byte? Flag)> ReadBatteryAsync(HidDevice device, CancellationToken token)
    {
        if (!device.CanRead || (!device.IsReceiver && device.Revision != 0x114)) return default;
        token.ThrowIfCancellationRequested();
        using var stream = OpenVerified(device, FileShare.ReadWrite);
        return await new Retro108(stream, token, device.IsReceiver).BatteryAsync().ConfigureAwait(false);
    }

    public static async Task<KeyboardState> ReadAsync(HidDevice device, CancellationToken token)
    {
        if (!device.CanRead) throw new NotSupportedException(device.Model);
        token.ThrowIfCancellationRequested();
        using var stream = OpenVerified(device, FileShare.ReadWrite);
        return await Retro108.ReadAsync(stream, token, device.IsReceiver, details: device.Revision == 0x114).ConfigureAwait(false);
    }

    // GENERIC_READ | GENERIC_WRITE is required even for HID queries. Validate the
    // identity on the actual handle and transfer ownership only to a successful stream.
    internal static FileStream OpenVerified(HidDevice device, FileShare share)
    {
        if (!device.CanRead) throw new NotSupportedException(device.Model);
        var handle = CreateFileW(device.Path, 0xC0000000, (int)share, 0, 3, 0x40000000, 0);
        try
        {
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (Describe(device.Path, handle) != device) throw new IOException("HID identity changed.");
            return new FileStream(handle, FileAccess.ReadWrite, 1, isAsync: true);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Attributes
    {
        public int Size;
        public ushort Vendor, Product, Version;
    }

    // HIDP_CAPS is 32 USHORTs. Only its first four fields are needed here.
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct Caps
    {
        public ushort Usage, UsagePage, InputLength, OutputLength;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out int length, ref Guid guid, nint id, int flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, nint id,
        [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)] char[] names, int length, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, int share, nint security,
        int disposition, int flags, nint template);
    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetAttributes(SafeFileHandle handle, ref Attributes attributes);
    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle handle, out nint data);
    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(nint data);
    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(nint data, out Caps caps);
}
