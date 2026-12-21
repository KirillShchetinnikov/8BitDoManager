using BitDo.Devices;

internal static partial class Offline
{
    private static async Task CheckSuperAProtocolAsync(KeyboardState baseline)
    {
        static string Bytes(Assignment? mapping) => Convert.ToHexString(KeyProtocol.SuperA.Report(mapping));
        string padding = new('0', 38);
        Check(Bytes(F13) == "52FA030C00AA0971E90700680000" + padding &&
            Bytes(null) == "52FA030C00AA0971E90700E90000" + padding &&
            Bytes(CopyAction) == "52FA030C00AA0971E907E0060000" + padding,
            "33-byte USB Super A reports for F13, clear and Ctrl+C");
        Check(Bytes(new(233, 12, 0xCD)) == "52FA030C00AA0971E90CCD000000" + padding &&
            Bytes(new(233, 1, 0x01000000)) == "52FA030C00AA0971E90100000001" + padding,
            "recovery preserves media and mouse type and all four value bytes");
        await ExpectAsync<InvalidDataException>("firmware skips FF bytes during the merge",
            () => Task.FromResult(Bytes(new(233, 1, 0xFF000000))));
        var snapshot = Backup.Capture(Usb, baseline, DateTimeOffset.UtcNow, true);
        Check(KeyProtocol.SuperA.Describe(snapshot).Contains(Bytes(null)) &&
            KeyProtocol.SuperA.BlockReason(snapshot with { State = baseline with { Profile = "" } }) == null &&
            KeyProtocol.SuperA.BlockReason(snapshot with { Device = snapshot.Device with { Product = 0x520A } }) != null &&
            KeyProtocol.SuperA.BlockReason(snapshot with { Device = snapshot.Device with { Revision = 0x113 } }) != null &&
            KeyProtocol.SuperA.BlockReason(snapshot with { State = baseline with { Firmware = null } }) != null &&
            KeyProtocol.SuperA.BlockReason(snapshot with { State = baseline with { MacroKeys = [233] } }) != null,
            "preflight needs matching USB firmware and no macros, never a profile name change");
        var wheel = await new SimulatedKeyboard { SuperA = new(233, 1, 0xFF000000) }.ProfileAsync();
        Check(KeyProtocol.SuperA.BlockReason(snapshot with { State = wheel }) != null,
            "reject a trial before changing a Super A action that cannot be restored exactly");
        var frames = baseline.Responses.Select(Convert.FromHexString).ToArray();
        frames.Single(r => r[1] == 0x83 && r[2] == 233)[10] = 1;
        using var extra = new Reports(frames);
        var extended = await Retro108.ReadAsync(extra, default);
        Check(KeyProtocol.SuperA.BlockReason(snapshot with { State = extended }) != null,
            "unparsed bytes of the eight-byte mapping prevent a lossy restore");
        frames.Single(r => r[1] == 0x83 && r[2] == 233)[10] = 0;
        frames[^1] = frames[^1][..8];
        using var incomplete = new Reports(frames);
        var partial = await Retro108.ReadAsync(incomplete, default);
        Check(partial.Firmware != null && KeyProtocol.SuperA.BlockReason(snapshot with { State = partial }) != null,
            "a truncated final USB response blocks the probe even when firmware was read");
        var missing = baseline with { Assignments = [.. baseline.Assignments, F13] };
        Check(KeyProtocol.SuperA.BlockReason(snapshot with { State = missing }) != null,
            "reject a button absent from the mapping index");
        using var valid = new ProbeStream(Packet(0xE4, 8));
        await KeyProtocol.SuperA.ExchangeAsync(valid, F13, default);
        Check(valid.Sent.Single() == Bytes(F13), "exactly one report on a valid acknowledgement");
        foreach (var mapping in new Assignment[] { new(4, 7, 0x6800), new(232, 7, 0x6800), new(233, 99, 1) })
            await ExpectAsync<InvalidDataException>("reject wrong key or action before sending",
                () => KeyProtocol.SuperA.ExchangeAsync(valid, mapping, default));
        await ExpectAsync<OperationCanceledException>("cancel before the probe",
            () => KeyProtocol.SuperA.ExchangeAsync(valid, F13, new CancellationToken(true)));
        Check(valid.Sent.Count == 1, "invalid or cancelled requests never reach the stream");

        foreach (var reply in new byte[][] { [0x54, 0xE4, 8], Packet(0xE4, 2), Packet(0xE4, 8, 1),
                     Packet(0x83, 233), new byte[33] })
        {
            using var invalid = new ProbeStream(reply);
            await ExpectAsync<InvalidDataException>("unexpected ACK stops after one attempt",
                () => KeyProtocol.SuperA.ExchangeAsync(invalid, F13, default));
            Check(invalid.Sent.Count == 1, "no automatic retry after a bad acknowledgement");
        }
        using var silent = new ProbeStream([]);
        await ExpectAsync<TimeoutException>("missing ACK times out", () => KeyProtocol.SuperA.ExchangeAsync(silent, F13, default));
        Check(silent.Sent.Count == 1, "no automatic retry on timeout");
    }

    private sealed class ProbeStream(byte[] reply) : MemoryStream
    {
        internal List<string> Sent { get; } = [];

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
        {
            Sent.Add(Convert.ToHexString(packet.Span));
            return ValueTask.CompletedTask;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (reply.Length == 0) await Task.Delay(Timeout.Infinite, token);
            reply.CopyTo(buffer);
            return reply.Length;
        }
    }
}
