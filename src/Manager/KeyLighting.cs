using BitDo.Devices;
using System.Runtime.InteropServices;
using System.Text;

namespace BitDo.Manager;

// Windows permits one registration per usage in a process. Share it with the editor.
internal sealed partial class KeyLighting(KeyboardView? view)
{
    internal event Action<int, bool>? FunctionKey, OrdinaryKey;
    internal event Action<ushort, ushort, ushort>? Observed;
    internal bool Layers { get; set; }
    internal bool Foreground { get; set; } = true;
    internal event Action<string>? WheelReport;
    private bool consumer;
    private bool sink;
    private bool diagnostic;
    private nint target;
    private nint source;
    private HidDevice? keyboard;

    internal bool Enable(nint hwnd, HidDevice device, bool background = false, bool testKeys = false)
    {
        if (hwnd == target && keyboard == device && sink == background && diagnostic == testKeys) return true;
        if (target != 0) Disable();
        sink = background;
        diagnostic = testKeys;
        var registration = new Device { Page = 1, Usage = 6, Window = hwnd, Flags = background || testKeys ? 0x100u : 0 };
        if (!RegisterRawInputDevices(ref registration, 1, (uint)Marshal.SizeOf<Device>())) return false;
        if (background || testKeys)
        {
            var media = new Device { Page = 12, Usage = 1, Window = hwnd, Flags = 0x100 };
            consumer = RegisterRawInputDevices(ref media, 1, (uint)Marshal.SizeOf<Device>());
        }
        target = hwnd;
        keyboard = device;
        return true;
    }

    internal void Disable()
    {
        if (target != 0)
        {
            var remove = new Device { Page = 1, Usage = 6, Flags = 1 }; // RIDEV_REMOVE
            RegisterRawInputDevices(ref remove, 1, (uint)Marshal.SizeOf<Device>());
        }
        if (consumer)
        {
            var media = new Device { Page = 12, Usage = 1, Flags = 1 };
            RegisterRawInputDevices(ref media, 1, (uint)Marshal.SizeOf<Device>());
            consumer = false;
        }
        mediaState.Clear();
        diagnostic = false;
        target = source = 0;
        keyboard = null;
        view?.ReleaseKeys();
    }

    internal void Receive(nint input)
    {
        if (target == 0 || keyboard == null) return;
        uint header = (uint)Marshal.SizeOf<Header>();
        if (consumer && GetHeader(input, 0x10000005, out var info, ref header, header) == header && info.Type == 2)
        {
            if (info.Size <= header + 8 || info.Size > 4096 || !Matches(info.Device)) return;
            var bytes = new byte[info.Size];
            uint length = info.Size;
            if (GetPacket(input, 0x10000003, bytes, ref length, header) == info.Size)
                ReadMedia(info.Device, bytes.AsSpan((int)header));
            return;
        }
        uint size = (uint)Marshal.SizeOf<KeyboardPacket>();
        const uint ridInput = 0x10000003;
        uint read = GetRawInputData(input, ridInput, out var packet, ref size, (uint)Marshal.SizeOf<Header>());
        if (read != Marshal.SizeOf<KeyboardPacket>() || packet.Info.Type != 1 || packet.Info.Device == 0 ||
            packet.VirtualKey == 255) return;
        if (!Foreground && diagnostic && !Special(Usage(packet.Scan, packet.Flags, packet.VirtualKey))) return;
        if (!Foreground && !diagnostic && !Layers && packet.VirtualKey is not (>= 0x7C and <= 0x85 or 0xAE or 0xAF)) return;
        if (packet.Info.Device != source)
        {
            if (!Matches(packet.Info.Device)) return;
            source = packet.Info.Device;
        }
        Dispatch(packet.Scan, packet.Flags, packet.VirtualKey);
    }

    private bool Matches(nint handle)
    {
        var path = new StringBuilder(512);
        uint length = (uint)path.Capacity;
        return handle != 0 && GetRawInputDeviceInfoW(handle, 0x20000007, path, ref length) != uint.MaxValue &&
            Accepts(path.ToString());
    }

    [DllImport("user32.dll", EntryPoint = "GetRawInputData")]
    private static extern uint GetHeader(nint raw, uint command, out Header data, ref uint size, uint headerSize);
    [DllImport("user32.dll", EntryPoint = "GetRawInputData")]
    private static extern uint GetPacket(nint raw, uint command, [Out] byte[] data, ref uint size, uint headerSize);

    internal bool Accepts(string path) => keyboard?.MatchesKeyboard(path) == true;

    internal void Dispatch(ushort scan, ushort flags, ushort virtualKey)
    {
        if (sink && keyboard != null && virtualKey is 0xAE or 0xAF && (flags & 1) == 0)
            WheelReport?.Invoke($"VK {virtualKey:X2} · Scan {scan:X2}");
        if (sink && keyboard != null && virtualKey is >= 0x7C and <= 0x85)
            FunctionKey?.Invoke(virtualKey - 0x70 + 1, (flags & 1) == 0);
        else if (sink && Layers && keyboard != null && Usage(scan, flags, virtualKey) is > 0 and < 224 and var usage)
            OrdinaryKey?.Invoke(usage, (flags & 1) == 0);
        if (Foreground || diagnostic && Special(Usage(scan, flags, virtualKey)))
            Observed?.Invoke(scan, flags, virtualKey);
        if (Foreground && !diagnostic) Show(scan, flags, virtualKey);
    }

    internal void Show(ushort scan, ushort flags, ushort virtualKey)
    {
        int id = Usage(scan, flags, virtualKey);
        if (view != null && view.Keys.TryGetValue(id, out var button)) button.SetHeld((flags & 1) == 0);
    }

    // Set 1 make codes in scan order, translated to the keyboard page IDs used in RetroLayout.
    private static ReadOnlySpan<byte> Standard =>
    [
        0, 41, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 45, 46, 42, 43, // Esc – Tab
        20, 26, 8, 21, 23, 28, 24, 12, 18, 19, 47, 48, 40, 224, 4, 22,
        7, 9, 10, 11, 13, 14, 15, 51, 52, 53, 225, 49, 29, 27, 6, 25,
        5, 17, 16, 54, 55, 56, 229, 85, 226, 44, 57, 58, 59, 60, 61, 62,
        63, 64, 65, 66, 67, 83, 71, 95, 96, 97, 86, 92, 93, 94, 87, 89,
        90, 91, 98, 99, 0, 0, 0, 68, 69
    ];

    internal static bool Special(int id) => id is 70 or RetroLayout.Mute or RetroLayout.Calculator;

    internal static int Usage(int scan, int flags, int virtualKey)
    {
        if (virtualKey == 0x2C) return 70; // VK_SNAPSHOT may arrive without E0.
        if (virtualKey == 0xAD) return RetroLayout.Mute;
        if (virtualKey == 0xB7) return RetroLayout.Calculator;
        if (virtualKey is >= 0x7C and <= 0x87) return virtualKey - 0x7C + 104;
        if (virtualKey == 0x13) return 72; // Pause shares a make code with Num Lock
        if ((flags & 4) != 0) return 0; // E1 prefix
        if ((flags & 2) != 0) return scan switch
        {
            0x1C => 88, 0x1D => 228, 0x35 => 84, 0x37 => 70, 0x38 => 230, 0x45 => 83,
            0x47 => 74, 0x48 => 82, 0x49 => 75, 0x4B => 80, 0x4D => 79, 0x4F => 77,
            0x50 => 81, 0x51 => 78, 0x52 => 73, 0x53 => 76, 0x5B => 227,
            0x20 => RetroLayout.Mute, 0x21 => RetroLayout.Calculator, _ => 0
        };
        return (uint)scan < Standard.Length ? Standard[scan] : 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Device
    {
        public ushort Page, Usage;
        public uint Flags;
        public nint Window;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public uint Type, Size;
        public nint Device, WParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardPacket
    {
        public Header Info;
        public ushort Scan, Flags, Reserved, VirtualKey;
        public uint Message, Extra;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(nint raw, uint command, out KeyboardPacket data, ref uint size, uint headerSize);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetRawInputDeviceInfoW(nint handle, uint command, StringBuilder data, ref uint size);
}
