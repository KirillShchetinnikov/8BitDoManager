using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BitDo.Manager;

internal sealed record AppRelease(Version Version, string Page);

internal sealed record FirmwareFile(Version Version, string Date, string Notes, Uri Url, int Size, string Digest)
{
    public override string ToString() => $"Retro 108   ·   {Version}   ·   {Date}";
}

internal sealed class Updates(HttpClient client)
{
    private const string Repository = "KirillShchetinnikov/8BitDoManager";
    private const string Catalog = "https://support.8bitdo.com/restapi/link/v1/client/firmware/select?firmware_type=82&beta=0";
    private const string Known113 = "D8B73C01F0E6EBD20D18E974941F72D97CD3B71E8478E84EADF19C38441F59A2";
    private const string Known115 = "4516F9CBA6474408EE7E9DE5ECC667BF06A4E7D1A4A5E8323FE3F6D33187D99C";
    internal static readonly Version Current = new(typeof(Updates).Assembly.GetName().Version!.ToString(3));

    internal static readonly string DisplayVersion = typeof(Updates).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];

    internal static bool Available(Version? release) =>
        release > Current || release == Current && DisplayVersion.Contains('-');

    internal static Version? DeviceVersion(string? text)
    {
        if (text == null) return null;
        var match = Regex.Match(text, @"^([0-9]+)\.([0-9])\.([0-9])r$");
        return Version.TryParse(match.Success ? match.Result("$1.$2$3") : text, out var version) ? version : null;
    }

    internal async Task<AppRelease?> LatestAsync(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd($"8BitDoManager/{Current}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await client.SendAsync(request, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean() ||
            root.TryGetProperty("prerelease", out var preview) && preview.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString();
        if (tag == null || !Regex.IsMatch(tag, @"\A[vV]?[0-9]+\.[0-9]+\.[0-9]+\z") ||
            !Version.TryParse(tag.TrimStart('v', 'V'), out var version)) throw new InvalidDataException();
        if (!root.TryGetProperty("assets", out var assets)) return null;
        var files = new HashSet<string?>(StringComparer.Ordinal);
        foreach (var asset in assets.EnumerateArray())
            if (asset.GetProperty("state").GetString() == "uploaded")
                files.Add(asset.GetProperty("name").GetString());
        var package = $"8BitDoManager-{version}-win-x64";
        if (!files.Contains($"{package}.msi") || !files.Contains($"{package}-portable.zip") ||
            !files.Contains("SHA256SUMS.txt")) return null;
        return new(version, $"https://github.com/{Repository}/releases/tag/{tag}");
    }

    internal async Task<FirmwareFile[]> CatalogAsync(CancellationToken token)
    {
        using var response = await client.PostAsync(Catalog, null, token);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        if (doc.RootElement.GetProperty("code").GetInt32() != 200) throw new InvalidDataException();
        var files = new List<FirmwareFile>();
        foreach (var row in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            string Field(string key) => row.GetProperty(key).GetString() ?? "";
            if (row.GetProperty("firmware_type").GetInt32() != 82 || row.GetProperty("beta").GetInt32() != 0 ||
                !row.GetProperty("exists").GetBoolean() || Field("fileName") != "Retro Keyboard 108") continue;
            int size = row.GetProperty("fileSize").GetInt32();
            if (size is < 1 or > 4194304 || !Version.TryParse(Field("file_version"), out var version) ||
                !Uri.TryCreate(Field("fileURL"), UriKind.Absolute, out var url) || url.Scheme != "https" ||
                url.Host != "support.8bitdo.com" || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                !url.AbsolutePath.StartsWith("/bd-uploads/files/", StringComparison.Ordinal) ||
                !url.AbsolutePath.EndsWith(".dat", StringComparison.OrdinalIgnoreCase) ||
                !Regex.IsMatch(Field("md5"), @"\A[0-9a-fA-F]{32}\z")) continue;
            var notes = row.TryGetProperty("readme_en", out var en) ? en.GetString() : null;
            files.Add(new(version, Field("created_at"), string.IsNullOrWhiteSpace(notes) ? Field("readme") : notes,
                url, size, Field("md5")));
        }
        if (files.Count == 0) throw new InvalidDataException();
        return files.OrderByDescending(f => f.Version).ToArray();
    }

    internal async Task<(string Path, bool Mismatch)> ArchiveAsync(FirmwareFile file, string folder, CancellationToken token)
    {
        var bytes = await client.GetByteArrayAsync(file.Url, token);
        if (bytes.Length != file.Size) throw new InvalidDataException();
        string sha = Convert.ToHexString(SHA256.HashData(bytes));
        bool mismatch = !Convert.ToHexString(MD5.HashData(bytes)).Equals(file.Digest, StringComparison.OrdinalIgnoreCase);
        // Both vendor catalog MD5 values differ from the downloaded .dat files. See README.
        var known = file.Version.ToString() switch { "1.13" => Known113, "1.15" => Known115, _ => null };
        if (known != null ? sha != known : mismatch)
            throw new InvalidDataException();
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, $"Retro108-{file.Version}-{sha}.dat");
        if (File.Exists(path))
        {
            using var stream = File.OpenRead(path);
            if (Convert.ToHexString(await SHA256.HashDataAsync(stream, token)) != sha) throw new InvalidDataException();
            return (path, mismatch);
        }
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, token);
            token.ThrowIfCancellationRequested();
            File.Move(temp, path);
        }
        finally { File.Delete(temp); }
        return (path, mismatch);
    }
}
