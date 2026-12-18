using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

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
    private const int Version = 1;
    private const int MaxBytes = 128 * 1024;
    private sealed record Document(int Format, Backup Data, string Sha256);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 10
    };

    internal static string Digest(Backup backup) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(backup)));

    internal static async Task<Backup> OpenVerifiedAsync(string path, Backup expected, CancellationToken token = default)
    {
        var copy = await OpenAsync(path, token).ConfigureAwait(false);
        // A different, valid file could pass its own checksum. Include the capture time and raw reports.
        if (Digest(copy) != Digest(expected)) throw new InvalidDataException("Backup does not match the capture.");
        return copy;
    }

    public static async Task<Backup> OpenAsync(string path, CancellationToken token = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Size");
        byte[] bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(bytes, Options) ?? throw new InvalidDataException("JSON");
            if (document.Format != Version) throw new InvalidDataException("Format");
            if (!string.Equals(document.Sha256, Digest(document.Data), StringComparison.Ordinal))
                throw new InvalidDataException("SHA-256");
            await ValidateAsync(document.Data, token).ConfigureAwait(false);
            return document.Data;
        }
        catch (JsonException ex) { throw new InvalidDataException("JSON", ex); }
    }

    public static Task SaveAsync(string path, Backup backup, CancellationToken token = default) =>
        SaveAsync(path, backup, token, overwrite: false);

    internal static async Task SaveAsync(string path, Backup backup, CancellationToken token, bool overwrite)
    {
        await ValidateAsync(backup, token).ConfigureAwait(false);
        var document = new Document(Version, backup, Digest(backup));
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(document, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Size");
        await WriteAtomicAsync(path, bytes, token, overwrite).ConfigureAwait(false);
    }

    // Both the checkpoint and its recovery receipt must be complete before they become visible.
    // Only the rolling profile cache can replace a file.
    internal static async Task WriteAtomicAsync(string path, ReadOnlyMemory<byte> bytes, CancellationToken token,
        bool overwrite = false)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true))
            {
                await file.WriteAsync(bytes, token).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }

    internal static async Task ValidateAsync(Backup backup, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var state = backup.State;
        bool receiver = backup.Device is { Product: 0x520A };
        if (backup.CapturedAt == default || backup.Device is not { Vendor: 0x2DC8, Product: 0x5209 or 0x520A, UsagePage: 140, Usage: 1 } ||
            state.Responses.Count < 14 || state.Responses.Count > (receiver ? 268 : 134) || state.Responses.Any(s =>
                s is null || s.Length is 0 or > 66 || s.Length % 2 != 0 || !s.All(char.IsAsciiHexDigit)))
            throw new InvalidDataException("Retro 108");

        // Parse again, including continuation packets, using only an in-memory stream.
        // A syntactically valid JSON file or a matching digest alone cannot establish completeness.
        using var replay = new Replay(state.Responses);
        KeyboardState decoded;
        try { decoded = await Retro108.ReadAsync(replay, token, receiver).ConfigureAwait(false); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("UTF-16", ex); }
        if (!state.Responses.SequenceEqual(decoded.Responses) || state.Profile != decoded.Profile ||
            state.Locks != decoded.Locks || !state.Assignments.SequenceEqual(decoded.Assignments) ||
            !state.MacroKeys.SequenceEqual(decoded.MacroKeys) || state.Firmware != decoded.Firmware ||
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
