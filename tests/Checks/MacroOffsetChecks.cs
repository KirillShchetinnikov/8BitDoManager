using BitDo.Devices;
using System.Buffers.Binary;

internal static partial class Offline
{
    // Retro 108 1.15: F370 filters a duplicate offset before the copy and ACK.
    // 885C merges only non-FF staging bytes up to the total accepted length.
    private sealed class MacroReceiver : MemoryStream
    {
        private int lastOffset; // offset retained after a previous single-frame F13
        private int accepted;
        private readonly byte[] staging = new byte[1024];
        private readonly byte[] slot = new byte[1024];
        private bool ack;
        internal bool DropResetAck;
        internal int Names, Resets;
        internal byte[] Stored = [];

        internal MacroReceiver() => Convert.FromHexString("01010002816800016800").CopyTo(slot, 0);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var p = packet.Span;
            if (ack || p.Length != 33) throw new Exception("Missing handshake or malformed packet");
            if (p is [0x52, 0x76, 0xFF, ..] && !p[3..].ContainsAnyExcept((byte)0))
            {
                Resets++;
                lastOffset = ushort.MaxValue;
                ack = !DropResetAck;
            }
            else if (p is [0x52, 0x74, 233, ..])
            {
                Names++;
                ack = true;
            }
            else if (p is [0x52, 0x76, 233, ..])
            {
                int offset = BinaryPrimitives.ReadUInt16LittleEndian(p[4..]);
                if (offset == lastOffset) return ValueTask.CompletedTask;
                lastOffset = offset;
                if (accepted == 0) Array.Fill(staging, (byte)0xFF);
                p.Slice(7, p[6]).CopyTo(staging.AsSpan(offset));
                accepted += p[6];
                if (p[3] == 0)
                {
                    for (int i = 0; i < accepted; i++)
                        if (staging[i] != 255) slot[i] = staging[i];
                    Stored = slot[..accepted];
                    accepted = 0;
                    ack = true;
                }
            }
            else throw new Exception("Unexpected macro command");
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!ack) throw new TimeoutException("No macro ACK");
            ack = false;
            Packet(0xE4, 8).CopyTo(buffer);
            return ValueTask.FromResult(33);
        }
    }

    private static async Task CheckMacroOffsetsAsync()
    {
        var sequence = Enumerable.Range(0, 50).SelectMany(i =>
        {
            byte key = (byte)(107 + i % 4);
            return new MacroEvent[] { new(129, key), new(15, 40), new(1, key), new(15, 60) };
        });
        var large = HardwareMacro.Create(233, "F16-F19", 1, sequence);
        var expected = Convert.FromHexString(large.Hex);
        using var legacy = new MacroReceiver();
        foreach (var packet in MacroWire.Frames(large))
        {
            if (packet[1] == 0x74 || packet[3] == 0)
                await UsbReport.ExchangeAsync(legacy, packet, "legacy", default);
            else await legacy.WriteAsync(packet);
        }
        Check(legacy.Stored.Length == 579 &&
            legacy.Stored[..25].SequenceEqual(Convert.FromHexString("01010002816800016800" + new string('0', 30))) &&
            legacy.Stored[25..].SequenceEqual(expected[25..579]), "legacy offset zero reproduces truncated F16-F19 and stale F13");

        using var wire = new MacroReceiver();
        await MacroWire.SendAsync(wire, large, false, () => { }, default);
        Check(wire.Stored.SequenceEqual(expected), $"all 604 macro bytes after single-frame F13, got {wire.Stored.Length}");
        var singles = new[]
        {
            HardwareMacro.Create(233, "F13", 1, [new(129, 104), new(15, 60), new(1, 104)]),
            HardwareMacro.Create(233, "Ctrl F14", 1, [new(131, 224), new(15, 60), new(129, 105),
                new(15, 60), new(1, 105), new(15, 60), new(3, 224)]),
            HardwareMacro.Create(233, "F15 x3", 3, [new(129, 106), new(15, 60), new(1, 106), new(15, 200)])
        };
        foreach (var single in singles)
        {
            var bytes = Convert.FromHexString(single.Hex);
            await MacroWire.SendAsync(wire, single, false, () => { }, default);
            Check(wire.Stored.Length == 26 && wire.Stored[..bytes.Length].SequenceEqual(bytes) &&
                !wire.Stored.AsSpan(bytes.Length).ContainsAnyExcept((byte)0),
                $"offset zero accepted and acknowledged for {single.Name}");
        }
        Check(wire.Resets == 4 && wire.Names == 4, "one offset reset per macro, not per fragment");
        using var lost = new MacroReceiver { DropResetAck = true };
        try
        {
            await MacroWire.SendAsync(lost, large, false, () => { }, default);
            throw new Exception("Missing reset ACK accepted");
        }
        catch (TimeoutException)
        {
            Check(lost.Resets == 1 && lost.Names == 0 && lost.Stored.Length == 0, "missing reset ACK stops before name and data");
        }
    }
}
