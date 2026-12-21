using BitDo.Devices;
using System.Text;

internal static partial class Offline
{
    private static int passed;
    private static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine($"PASS {name}");
        passed++;
    }

    private static byte[] Packet(params byte[] data) => [0x54, .. data, .. new byte[32 - data.Length]];
    private static readonly byte[] Profile = Packet(0x80);
    private static readonly byte[] Locks = Packet(0x88);
    private static readonly byte[] Macros = Packet(0x82);
    private static readonly byte[] Index = Packet(0x81);
    private static readonly HidDevice Usb = new(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
    private static readonly byte[] Version = Convert.FromHexString("B1AA5528D702A3016000544C20384269446F00000503312E312E35720000000031");
    private static readonly byte[] VersionTail = Convert.FromHexString("B12E312E3000000000000100B60500000000000000000000000000000000000000");

    private static async Task Reject<T>(string name, params byte[][] packets) where T : Exception
    {
        using var fake = new Reports(packets);
        try { await Retro108.ReadAsync(fake, default); }
        catch (T) { Check(true, name); return; }
        throw new Exception(name);
    }

    public static async Task RunAsync()
    {
        await CheckMacroReading();
        var usb = Usb;
        Check(usb.CanRead && usb.UsbRevision == "1.14" && !new HidDevice[]
        {
            usb with { Path = usb.Path.Replace("02#", "01#") }, usb with { Vendor = 1 },
            usb with { Product = 0x520a }, usb with { UsagePage = 1 }, usb with { Usage = 2 },
            usb with { InputLength = 32 }, usb with { OutputLength = 64 }
        }.Any(d => d.CanRead), "strict interface allowlist");
        var bluetooth = new HidDevice(
            @"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&022dc8_PID&5209_REV&0114_1020304050AB&Col08#test",
            0x2dc8, 0x5209, 0x114, 0xff01, 1, 0, 0);
        var input = bluetooth with { UsagePage = 1, Usage = 6, Path = bluetooth.Path.Replace("Col08", "Col01") };
        var receiver = usb with { Product = 0x520a };
        Check(bluetooth.IsBluetooth && !bluetooth.CanRead && !bluetooth.IsUsb && !input.IsBluetooth &&
            bluetooth.BluetoothAddress == 0x1020304050AB && bluetooth.MatchesKeyboard(input.Path.ToUpperInvariant()) &&
            !bluetooth.MatchesKeyboard(input.Path.Replace("50AB", "50AC")) && !bluetooth.MatchesKeyboard(usb.Path) &&
            !usb.MatchesKeyboard(input.Path), "Bluetooth service and keyboard collections match one address");
        Check(!new HidDevice[]
        {
            bluetooth with { Path = bluetooth.Path.Replace("1020304050AB", "1020304050AZ") },
            bluetooth with { Path = bluetooth.Path.Replace("5209", "520A") },
            bluetooth with { Product = 0x520a }, bluetooth with { Vendor = 1 }, bluetooth with { Usage = 2 },
            bluetooth with { OutputLength = 33 }, bluetooth with { Path = usb.Path }
        }.Any(d => d.IsBluetooth), "only the Retro 108 Bluetooth service can trigger GATT reads");
        Check(WindowsHid.OrderDevices([input, receiver, bluetooth]).First() == bluetooth &&
            WindowsHid.OrderDevices([input, bluetooth, usb, receiver]).First() == usb, "USB profile before Bluetooth before detection");
        Check(BluetoothReader.Parse(bluetooth, [2, 0xC8, 0x2D, 9, 0x52, 0x14, 1], "1.1.5r"u8, [100]) ==
            new BluetoothInfo("1.1.5r", 100), "observed Bluetooth GATT values");
        Check(BluetoothReader.Parse(bluetooth, [2, 0xC8, 0x2D, 9, 0x52, 0x14, 1], [], [0]) ==
            new BluetoothInfo(null, 0) &&
            BluetoothReader.Parse(bluetooth, [2, 0xC8, 0x2D, 9, 0x52, 0x14, 1], "bad\n"u8, [101]) ==
            new BluetoothInfo(null, null), "missing or invalid Bluetooth data is not a zero battery");
        try { BluetoothReader.Parse(bluetooth, [2, 0xC8, 0x2D, 10, 0x52, 0x14, 1], [], []); throw new Exception("wrong PnP ID"); }
        catch (InvalidDataException) { Check(true, "reject a different Bluetooth product"); }
        try { await WindowsHid.ReadAsync(bluetooth, default); throw new Exception("USB on BLE"); }
        catch (NotSupportedException) { Check(true, "no USB commands on Bluetooth"); }
        try { await BluetoothReader.ReadAsync(usb, default); throw new Exception("BLE on USB"); }
        catch (NotSupportedException) { Check(true, "no GATT calls on USB"); }
        Check(Enumerable.Range(0, 256).Count(i => Keys108.IsKnown((byte)i)) == 111 &&
            Keys108.Buttons.Count == 10 && Keys108.Name(233) == "Super A" &&
            Keys108.Name(241) == "K2" && Keys108.Usage(104) == "F13", "key identifiers");

        byte[][] buttons = Keys108.Buttons.Select(key => Packet(0x83, key)).ToArray();
        byte[] version = Version;
        byte[] tail = VersionTail;
        byte[] battery = Packet(6, 26, 0, 0xC8, 0x2D, 9, 0x52, 20, 1, 0, 100, 2);
        using var poll = new Reports(battery);
        Check(await new Retro108(poll, default, false).BatteryAsync() == (100, 2) && poll.Sent is ["520600"],
            "battery poll sends just query 06");
        var missing = new BluetoothInfo(null, null);
        Check(BluetoothReader.WithStatus(missing, [0, 0x21, 0]).Charge == ChargeState.Charging &&
            BluetoothReader.WithStatus(missing, [2, 0x41, 0, 41]) is { Charge: ChargeState.Discharging, BatteryLevel: 41 } &&
            BluetoothReader.WithStatus(missing, [2, 0x41, 0]) == missing &&
            BluetoothReader.WithStatus(missing, [0, 0x20, 0]) == missing, "optional Battery Level Status");
        Check(BluetoothReader.WithStatus(missing, [7, 0x61, 0, 17, 0, 73, 1]) is
                { BatteryLevel: 73, Charge: ChargeState.Inactive } &&
            BluetoothReader.WithStatus(missing, [2, 0x21, 0, 255]).BatteryLevel == null &&
            BluetoothReader.WithStatus(new(null, 0), [2, 0x21, 0, 54]).BatteryLevel == 0,
            "2BED fallback respects identifier, invalid levels and measured zero");
        foreach (byte value in new byte[] { 0, 20, 50, 99, 100, 101, 255 })
        {
            var frame = (byte[])battery.Clone();
            frame[11] = value;
            frame[12] = 1;
            using var reading = new Reports(frame);
            var result = await new Retro108(reading, default, false).BatteryAsync();
            Check(result.Level == (value <= 100 ? value : (byte?)null) && result.Flag == 1,
                $"USB battery level {value} independent of unverified byte 12");
        }
        using var empty = new Reports([Profile, Locks, Macros, Index, .. buttons, version, tail, battery]);
        var state = await Retro108.ReadAsync(empty, default);
        Check(state.Profile == "" && state.Locks == 0 && state.Assignments.Count == 0 &&
            state.MacroKeys.Count == 0 && empty.Sent.Count == 16, "unconfigured profile and all accessory buttons");
        Check(state.Firmware == "1.1.5r" && state.BatteryEstimate == 100, "observed USB telemetry");
        var emptyState = state;
        Check(state.Responses.Count == 17 && state.Responses[0] == Convert.ToHexString(Profile) &&
            state.Responses[^1] == Convert.ToHexString(battery), "all original HID responses in order");
        byte[] corrupt = (byte[])version.Clone();
        corrupt[23] ^= 1;
        using var bad = new Reports([Profile, Locks, Macros, Index, .. buttons, corrupt, tail]);
        state = await Retro108.ReadAsync(bad, default);
        Check(state.Firmware == null && state.BatteryEstimate == null && bad.Sent.Count == 15, "bad checksum stops optional reads");

        var name = Encoding.BigEndianUnicode.GetBytes("Основной");
        using var mock = new Reports([Packet([0x80, (byte)name.Length, 0, .. name]), Packet(0x88, 5),
            Packet(0x82, 240), Packet(0x81, 233, 7, 4, 12), Packet(0x83, 233, 7, 0xE0, 6),
            Packet(0x83, 4, 12, 0xE9), .. buttons.Skip(1), Packet(0x80)]);
        state = await Retro108.ReadAsync(mock, default);
        Check(state.Profile == "Основной" && state.Locks == 5 && state.MacroKeys.SequenceEqual(new byte[] {240})
            && state.Assignments[0].Hex == "07 E0 06 00 00" && state.Assignments[1].Value == 0xE9,
            "profile, locks, macro list, shortcut and media key");
        Check(mock.Sent.Take(6).SequenceEqual(new[] {"528000", "528800", "528200", "528100", "5283E9", "528304"}),
            "only confirmed read requests");
        var populated = state;

        byte[] list = Packet(0x82), mapped = Packet(0x81);
        for (byte i = 0; i < 7; i++) list[2 + 4*i] = (byte)(4 + i);
        list[30] = 1;
        for (byte i = 0; i < 15; i++) { mapped[2 + 2*i] = (byte)(4+i); mapped[3 + 2*i] = 7; }
        mapped[32] = 1;
        using var multi = new Reports([Packet(0x80, 2, 0, 65, 0), Locks, list, Packet(0x82, 11),
            mapped, Packet(0x81, 19, 7), .. Enumerable.Range(4, 16).Select(k => Packet(0x83, (byte)k, 7, 0, 104)),
            .. buttons, version, tail, Packet(6)]);
        state = await Retro108.ReadAsync(multi, default);
        Check(state.Profile == "A" && state.MacroKeys.Count == 8 && state.Assignments.Count == 16 &&
            multi.Sent.Count == 32 && state.BatteryEstimate == null, "continuation reports and legacy name");
        await CheckBackupsAsync(usb, emptyState, populated, state);
        await CheckSuperAAsync();
        await CheckKeysAsync();
        await CheckProfileNameAsync();
        await CheckReceiverAsync(usb, bluetooth, buttons);

        await Reject<InvalidDataException>("short frame", [0x54, 0x80]);
        await Reject<InvalidDataException>("wrong report", new byte[33]);
        await Reject<InvalidDataException>("unrelated reply", Locks);
        await Reject<InvalidDataException>("odd name size", Packet(0x80, 3));
        await Reject<InvalidDataException>("unknown ID", Profile, Locks, Macros, Packet(0x81, 255, 7));
        await Reject<InvalidDataException>("duplicate ID", Profile, Locks, Macros, Packet(0x81, 4, 7, 4, 7));
        await Reject<InvalidDataException>("wrong key", Profile, Locks, Macros, Packet(0x81, 4, 7), Packet(0x83, 5, 7));
        await Reject<InvalidDataException>("wrong type", Profile, Locks, Macros, Packet(0x81, 4, 7), Packet(0x83, 4, 1));
        await Reject<IOException>("disconnect mid-read", Profile, Locks, Macros, Packet(0x81, 4, 7));
        await Reject<TimeoutException>("missing response", Profile, []);
        using var cancelled = new Reports(Profile);
        try { await Retro108.ReadAsync(cancelled, new CancellationToken(true)); throw new Exception("cancel"); }
        catch (OperationCanceledException) { Check(cancelled.Sent.Count == 0, "cancel before send"); }
        Console.WriteLine($"{passed} checks passed");
    }

    private static async Task CheckReceiverAsync(HidDevice usb, HidDevice bluetooth, byte[][] buttons)
    {
        var radio = usb with { Product = 0x520a, Revision = 0x108, Path = @"\\?\hid#vid_2dc8&pid_520a&mi_01#test" };
        Check(radio.CanRead && radio.IsReceiver && !usb.IsReceiver &&
            !new HidDevice[] { radio with { Path = radio.Path.Replace("01#", "02#") },
                radio with { Product = 0x5209 }, radio with { OutputLength = 32 }, radio with { UsagePage = 1 }
            }.Any(d => d.CanRead), "receiver requires 520A MI_01 and the complete 33-byte interface");
        Check(WindowsHid.OrderDevices([radio, bluetooth, usb]).SequenceEqual([usb, bluetooth, radio]) &&
            radio.MatchesKeyboard(@"\\?\HID#VID_2DC8&PID_520A&MI_02&Col05#test") &&
            !radio.MatchesKeyboard(usb.Path), "a plugged receiver cannot hide Bluetooth or capture wired input");
        var ack = Packet(0xe4, 8);
        var battery = Packet(6, 26, 0, 0xC8, 0x2D, 9, 0x52, 20, 1, 9, 100, 2);
        byte[][] data = [battery, Profile, Locks, Packet(0x82, 240), Packet(0x81, 233, 7),
            Packet(0x83, 233, 7, 0xe0, 6), .. buttons.Skip(1)];
        var packets = data.SelectMany((report, i) => i == 0 ? new[] { report } : [ack, report]).ToArray();
        using var stream = new Reports(packets);
        var profile = await Retro108.ReadAsync(stream, default, receiver: true);
        Check(profile.BatteryEstimate == 100 && profile.Firmware == null && !stream.Sent.Contains("version") &&
            profile.Assignments.Single().Key == 233 && profile.MacroKeys.Single() == 240 &&
            profile.Responses.Count == packets.Length, "receiver profile, macros and battery without adapter firmware");
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.8bd.json");
        try
        {
            var backup = Backup.Capture(radio, profile, DateTimeOffset.UtcNow, false);
            await BackupFile.SaveAsync(file, backup);
            var copy = await BackupFile.OpenAsync(file);
            Check(copy.Device.Product == 0x520a && copy.State.Responses.SequenceEqual(profile.Responses) &&
                new BackupComparison(backup, copy).Status == Compatibility.MissingFirmware,
                "replay 2.4 GHz reports but never infer keyboard firmware from the adapter");
        }
        finally { File.Delete(file); }
        await Reject<InvalidDataException>("USB still rejects radio packets", Profile, ack, Locks);
        using var offline = new Reports(Packet(0xe4, 2));
        await ExpectAsync<ReceiverOfflineException>("unpaired radio does not produce a profile",
            () => Retro108.ReadAsync(offline, default, receiver: true));
        Check(offline.Sent.SequenceEqual(["520600"]), "only identification when keyboard is on Bluetooth");
        foreach (var reports in new byte[][][] { [Packet(6)], [battery, Packet(0xe4, 9)], [battery, ack, ack] })
        {
            using var invalid = new Reports(reports);
            await ExpectAsync<InvalidDataException>("reject unknown receiver or unexpected status",
                () => Retro108.ReadAsync(invalid, default, receiver: true));
        }
    }

    private sealed class Reports(params byte[][] packets) : MemoryStream
    {
        private int index;
        public List<string> Sent { get; } = [];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
        {
            var bytes = packet.Span;
            if (bytes.SequenceEqual(Convert.FromHexString("B2AA5503FC016060" + new string('0', 50))))
            {
                Sent.Add("version");
                return ValueTask.CompletedTask;
            }
            if (bytes.Length != 33 || bytes[0] != 0x52 || bytes[3..].ContainsAnyExcept((byte)0) ||
                bytes[1] is not (0x06 or 0x80 or 0x81 or 0x82 or 0x83 or 0x84 or 0x86 or 0x88) ||
                (bytes[1] is 0x83 or 0x84 or 0x86 ? !Keys108.IsKnown(bytes[2]) : bytes[2] != 0))
                throw new Exception("Unsafe request");
            Sent.Add(Convert.ToHexString(bytes[..3]));
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (index >= packets.Length) throw new IOException("Unplugged");
            var frame = packets[index++];
            if (frame.Length == 0) await Task.Delay(Timeout.Infinite, token);
            frame.CopyTo(buffer);
            return frame.Length;
        }
    }
}
