using System.Text;

namespace BitDo.Devices;

// The USB path can identify the computer and may change between ports. Never persist it.
public sealed record BackupDevice(ushort Vendor, ushort Product, ushort Revision, ushort UsagePage, ushort Usage)
{
    internal static BackupDevice From(HidDevice d) => new(d.Vendor, d.Product, d.Revision, d.UsagePage, d.Usage);
}

public sealed record Backup(DateTimeOffset CapturedAt, bool Automatic, BackupDevice Device, KeyboardState State)
{
    public static Backup Capture(HidDevice device, KeyboardState state, DateTimeOffset capturedAt, bool automatic)
    {
        if (!device.CanRead) throw new NotSupportedException(device.Model);
        return new(capturedAt.ToUniversalTime(), automatic, BackupDevice.From(device), state);
    }
}

public static class BackupFile
{
    internal static string Digest(Backup backup) => CheckedJson.Digest(backup);

    internal static async Task<Backup> OpenVerifiedAsync(string path, Backup expected, CancellationToken token = default)
    {
        var copy = await OpenAsync(path, token).ConfigureAwait(false);
        // A different, valid file could pass its own checksum. Include the capture time and raw reports.
        if (Digest(copy) != Digest(expected)) throw new InvalidDataException("Backup does not match the capture.");
        return copy;
    }

    public static async Task<Backup> OpenAsync(string path, CancellationToken token = default)
    {
        var backup = await CheckedJson.OpenAsync<Backup>(path, token).ConfigureAwait(false);
        await ValidateAsync(backup, token).ConfigureAwait(false);
        return backup;
    }

    public static Task SaveAsync(string path, Backup backup, CancellationToken token = default) =>
        SaveAsync(path, backup, token, overwrite: false);

    internal static async Task SaveAsync(string path, Backup backup, CancellationToken token, bool overwrite)
    {
        await ValidateAsync(backup, token).ConfigureAwait(false);
        await CheckedJson.SaveAsync(path, backup, token, overwrite).ConfigureAwait(false);
    }

    internal static Task WriteAtomicAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token) =>
        CheckedJson.WriteAtomicAsync(path, bytes, token);

    internal static async Task ValidateAsync(Backup backup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = backup.State;
        bool receiver = backup.Device is { Product: 0x520A };
        if (backup.CapturedAt == default || backup.Device is not { Vendor: 0x2DC8, Product: 0x5209 or 0x520A, UsagePage: 140, Usage: 1 } ||
            state.Responses.Count < 14 || state.Responses.Count > (receiver ? 268 : state.MacroData == null ? 134 : 350) || state.Responses.Any(s =>
                s is null || s.Length is 0 or > 66 || s.Length % 2 != 0 || !s.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("Retro 108");

        // Parse again, including continuation packets, using only an in-memory stream.
        // A syntactically valid JSON file or a matching digest alone cannot establish completeness.
        using var replay = new Replay(state.Responses);
        KeyboardState decoded;
        try { decoded = await Retro108.ReadAsync(replay, token, receiver, state.DirectKey, state.MacroData != null).ConfigureAwait(false); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("UTF-16", ex); }
        if (!state.Responses.SequenceEqual(decoded.Responses) || state.Profile != decoded.Profile ||
            state.Locks != decoded.Locks || !state.Assignments.SequenceEqual(decoded.Assignments) ||
            !state.MacroKeys.SequenceEqual(decoded.MacroKeys) || state.Firmware != decoded.Firmware ||
            (state.MacroData != null && (decoded.MacroData == null || !state.MacroData.SequenceEqual(decoded.MacroData))) ||
            state.BatteryEstimate != decoded.BatteryEstimate)
            throw new InvalidDataException("HID");
    }

    private sealed class Replay(IReadOnlyList<string> reports) : MemoryStream
    {
        private int index;

        // Discard the reader's requests. Backup files contain no commands.
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (index >= reports.Count) return ValueTask.FromResult(0);
            var bytes = Convert.FromHexString(reports[index++]);
            bytes.CopyTo(buffer);
            return ValueTask.FromResult(bytes.Length);
        }
    }
}
