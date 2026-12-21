using BitDo.Devices;
using System.Buffers.Binary;

internal static partial class Offline
{
    // Interleave the existing allowlisted reads and independently decoded mapping
    // reports on one simulated connection. Acknowledgement and effect are independent.
    private sealed class ProbeHid(SimulatedKeyboard keyboard) : MemoryStream
    {
        private Reports? reading;
        private bool ack;
        private byte[]? label;
        internal bool LoseAck;
        internal int LoseAckAt;
        private int writes;
        internal bool KeepZeroType;
        internal List<byte> ChangedKeys { get; } = [];
        internal List<Assignment?> Changes { get; } = [];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var bytes = packet.Span;
            if (bytes is [0x52, 0x76, 0xFF, ..] && bytes.Length == 33 &&
                !bytes[3..].ContainsAnyExcept((byte)0))
            {
                ack = true;
                return ValueTask.CompletedTask;
            }
            if (bytes is [0x52, 0x74, 233, 6, 0, 0, 70, 0, 49, 0, 51, ..])
            {
                label = Packet(0x84, 233, 6, 0, 0, 70, 0, 49, 0, 51);
                ack = true;
                return ValueTask.CompletedTask;
            }
            if (bytes is [0x52, 0x76, 233, 0, 0, 0, 26, 1, 1, 0, 2, 129, 104, 0, 1, 104, 0, ..] && label != null)
            {
                keyboard.Macro = 233;
                keyboard.MacroReports = [label, Packet(0x86, 233, 0, 0, 0, 10, 1, 1, 0, 2, 129, 104, 0, 1, 104, 0)];
                ack = true;
                return ValueTask.CompletedTask;
            }
            if (bytes is [0x52, 0x77, 233, 2, ..] && keyboard.Macro == 233)
            {
                keyboard.Macro = 0;
                keyboard.MacroReports = [];
                ack = true;
                return ValueTask.CompletedTask;
            }
            if (bytes is [0x52, 0x78, <= 7, ..] && bytes.Length == 33 &&
                !bytes[3..].ContainsAnyExcept((byte)0))
            {
                keyboard.Flags = bytes[2];
                ack = true;
                return ValueTask.CompletedTask;
            }
            if (bytes is [0x52, 0xFA, 3, 12, 0, 0xAA, 9, 0x71, _, ..] && bytes.Length == 33 &&
                bytes[8] == keyboard.TrialKey &&
                !bytes[14..].ContainsAnyExcept((byte)0))
            {
                var slot = bytes.Slice(9, 8).ToArray();
                if (bytes[8] == slot[2] && slot[1] == 0 && slot[3] == 0)
                {
                    Array.Clear(slot);
                    if (KeepZeroType) slot[0] = 7;
                }
                var value = slot.All(b => b == 0) ? null :
                    new Assignment(bytes[8], slot[0], BinaryPrimitives.ReadUInt32LittleEndian(slot.AsSpan(1)));
                keyboard.SetSlot(bytes[8], value);
                ChangedKeys.Add(bytes[8]);
                Changes.Add(value);
                ack = true;
                return ValueTask.CompletedTask;
            }
            if (bytes is [0x52, 0x80, ..])
            {
                reading?.Dispose();
                reading = keyboard.ProfileReports();
            }
            return reading!.WriteAsync(packet, token);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!ack) return reading!.ReadAsync(buffer, token);
            ack = false;
            if (++writes == LoseAckAt || LoseAck) throw new IOException("lost ACK");
            Packet(0xE4, 8).CopyTo(buffer);
            return ValueTask.FromResult(33);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) reading?.Dispose();
            base.Dispose(disposing);
        }
    }

    private static async Task CheckProbeAsync(Func<BackupHistory> history)
    {
        static bool Yes(string _) => true;
        static void Never() => throw new Exception("Unexpected physical test");
        var keyboard = new SimulatedKeyboard();
        using var wire = new ProbeHid(keyboard);
        var files = history();
        KeyProbe Start() => new(Usb, () => keyboard.Devices, wire, files);
        Check(await Start().RunAsync(false, _ => false, Never) == TrialResult.ViewOnly &&
            !Directory.Exists(files.Folder) && wire.Changes.Count == 0, "declining a probe creates no files or commands");
        keyboard.Devices = [Usb, Usb with { Path = Usb.Path + "2" }];
        await ExpectAsync<InvalidOperationException>("ambiguous USB devices never receive a report",
            () => Start().RunAsync(false, Yes, Never));
        keyboard.Devices = [Usb];
        var competing = history();
        var pending = Path.Combine(competing.Folder, "SuperA.pending");
        await ExpectAsync<IOException>("another probe takes ownership during confirmation",
            () => new KeyProbe(Usb, () => keyboard.Devices, wire, competing).RunAsync(false, _ =>
            {
                Directory.CreateDirectory(competing.Folder);
                File.WriteAllText(pending, "other");
                return true;
            }, Never));
        Check(File.ReadAllText(pending) == "other" && !Directory.EnumerateFiles(competing.Folder, "*.tmp").Any() &&
            wire.Changes.Count == 0, "failed receipt publication preserves the other trial and never sends F13");
        keyboard.Name = "";
        keyboard.Flags = 0;
        keyboard.NoOtherKeys = true;
        int physical = 0;
        void Button()
        {
            if (keyboard.SuperA != F13) throw new Exception("F13 not active at pause");
            physical++;
        }
        Check(await Start().RunAsync(false, Yes, Button) == TrialResult.Restored && physical == 1 &&
            wire.Changes.SequenceEqual([F13, null]) && (await files.ListAsync()).Count == 2 && keyboard.Name == "" &&
            (await keyboard.ProfileAsync()).Assignments.Count == 0,
            "factory profile: F13 at the pause, full clear, no create or rename command");

        keyboard.Name = "Work";
        keyboard.NoOtherKeys = false;
        keyboard.SuperA = CopyAction;
        wire.LoseAck = true;
        await ExpectAsync<IOException>("disconnect after assignment leaves recovery information",
            () => Start().RunAsync(false, Yes, Never));
        wire.LoseAck = false;
        await ExpectAsync<InvalidOperationException>("a pending trial blocks another F13 attempt",
            () => Start().RunAsync(false, Yes, Never));
        var other = Usb with { Path = Usb.Path + "other" };
        await ExpectAsync<InvalidDataException>("recovery is tied to the original USB path",
            () => new KeyProbe(other, () => [other], wire, files).RunAsync(true, Yes, Never));
        keyboard.Flags ^= 1;
        await ExpectAsync<InvalidDataException>("recovery refuses a different profile",
            () => Start().RunAsync(true, Yes, Never));
        keyboard.Flags ^= 1;
        Check(await Start().RunAsync(true, Yes, Never) == TrialResult.Restored &&
            wire.Changes.SequenceEqual([F13, null, F13, CopyAction]), "restart restores only the saved Super A action");

        await ExpectAsync<InvalidDataException>("do not restore over a profile changed during the physical check",
            () => Start().RunAsync(false, Yes, () => keyboard.Name = "Games"));
        keyboard.Name = "Work";
        keyboard.SuperA = CopyAction;
        int count = wire.Changes.Count;
        Check(await Start().RunAsync(true, Yes, Never) == TrialResult.Restored && wire.Changes.Count == count,
            "no command if the original profile is already back");

        await ExpectAsync<IOException>("lost ACK after returning to Ctrl+C",
            () => Start().RunAsync(false, Yes, () => wire.LoseAck = true));
        wire.LoseAck = false;
        count += 2;
        Check(await Start().RunAsync(true, Yes, Never) == TrialResult.Restored && wire.Changes.Count == count &&
            keyboard.SuperA == CopyAction && !File.Exists(Path.Combine(files.Folder, "SuperA.pending")),
            "restart after a lost restore ACK only verifies the original profile");

        keyboard.SuperA = null;
        wire.KeepZeroType = true;
        await ExpectAsync<InvalidDataException>("zero-valued type 07 is not proof of an exact factory restore",
            () => Start().RunAsync(false, Yes, Button));
        var marker = Path.Combine(files.Folder, "SuperA.pending");
        var receipt = await File.ReadAllTextAsync(marker);
        Check(!receipt.Contains(Usb.Path) && wire.Changes.Count == count + 2, "no blind retry or USB path in receipt");
        await File.WriteAllTextAsync(marker, receipt + "!");
        await ExpectAsync<InvalidDataException>("reject damaged recovery metadata", () => Start().RunAsync(true, Yes, Never));
    }
}
