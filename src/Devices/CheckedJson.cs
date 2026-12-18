using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BitDo.Devices;

// The format-1 envelope is shared. Each type validates its own contents independently.
internal static class CheckedJson
{
    private const int Version = 1;
    private const int MaxBytes = 128 * 1024;
    private sealed record Document<T>(int Format, T Data, string Sha256);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 10
    };

    internal static string Digest<T>(T data) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    internal static async Task<T> OpenAsync<T>(string path, CancellationToken token) where T : class
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Size");
        byte[] bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        try
        {
            var document = JsonSerializer.Deserialize<Document<T>>(bytes, Options) ?? throw new InvalidDataException("JSON");
            if (document.Format != Version || document.Data == null) throw new InvalidDataException("Format");
            if (!string.Equals(document.Sha256, Digest(document.Data), StringComparison.Ordinal))
                throw new InvalidDataException("SHA-256");
            return document.Data;
        }
        catch (JsonException ex) { throw new InvalidDataException("JSON", ex); }
    }

    internal static async Task SaveAsync<T>(string path, T data, CancellationToken token, bool overwrite = false)
    {
        var document = new Document<T>(Version, data, Digest(data));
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
}
