using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace BitDo.Devices;

// The capture remains valid evidence of the original name and all raw reports.
// Only the local settings carry the new name. They cannot masquerade as a reading.
public sealed record LocalProfile(string Name, DateTimeOffset CreatedAt, Backup Source)
{
    [JsonIgnore]
    public ProfilePreview Settings => new(Name, Source.State.Locks, Source.State.Assignments)
    {
        MacroKeys = Source.State.MacroKeys
    };

    public const int MaxNameLength = 30; // 61 bytes in the firmware, whole UTF-16 code units only.

    public static string? ValidName(string input)
    {
        if (input.Any(char.IsControl)) return null;
        string name;
        try { name = input.Trim().Normalize(); }
        catch (ArgumentException) { return null; }
        if (name.Length is 0 or > MaxNameLength) return null;
        // The 1.1.5r merge skips FF. A final zero byte is dropped by Ultimate's length scan.
        if (Encoding.BigEndianUnicode.GetBytes(name).Contains((byte)0xFF) || (byte)name[^1] == 0) return null;
        return name;
    }
}

public sealed record ProfileEntry(string Path, LocalProfile? Profile);

public sealed class LocalProfiles(string folder)
{
    public string Folder { get; } = Path.GetFullPath(folder);
    private const string Extension = ".profile.json";

    // A display name is never part of a path. Concurrent saves of the same name compete
    // for the same destination, with no overwrite even across application instances.
    private string PathFor(string name) => Path.Combine(Folder,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant()))) + Extension);

    public async Task<ProfileEntry> CreateFromBackupAsync(string input, HistoryEntry entry, CancellationToken token = default)
    {
        if (entry.Copy == null) throw new InvalidDataException("Missing backup.");
        var source = await BackupFile.OpenVerifiedAsync(entry.Path, entry.Copy, token).ConfigureAwait(false);
        return await CreateAsync(input, source, token).ConfigureAwait(false);
    }

    public async Task<ProfileEntry> CreateAsync(string input, Backup source, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var name = LocalProfile.ValidName(input) ?? throw new ArgumentException("Profile name", nameof(input));
        var state = source.State;
        var copy = source with { State = state with
        {
            Assignments = state.Assignments.ToArray(),
            MacroKeys = state.MacroKeys.ToArray(),
            Responses = state.Responses.ToArray()
        }};
        await BackupFile.ValidateAsync(copy, token).ConfigureAwait(false);
        var profile = new LocalProfile(name, DateTimeOffset.UtcNow, copy);
        var path = PathFor(name);
        Directory.CreateDirectory(Folder);
        try { await CheckedJson.SaveAsync(path, profile, token).ConfigureAwait(false); }
        catch (IOException) when (File.Exists(path)) { throw new ProfileExistsException(); }

        // After publication, finish verification even if the caller is closing the window.
        var saved = await OpenAsync(path, CancellationToken.None).ConfigureAwait(false);
        if (CheckedJson.Digest(saved) != CheckedJson.Digest(profile))
            throw new InvalidDataException("Profile changed during save.");
        return new(path, saved);
    }

    public async Task<LocalProfile> VerifyAsync(ProfileEntry entry, CancellationToken token)
    {
        if (entry.Profile == null || entry.Path != PathFor(entry.Profile.Name))
            throw new InvalidDataException("Profile path.");
        var saved = await OpenAsync(entry.Path, token).ConfigureAwait(false);
        if (CheckedJson.Digest(saved) != CheckedJson.Digest(entry.Profile))
            throw new InvalidDataException("Profile changed.");
        return saved;
    }

    public async Task<ProfileEntry> DuplicateAsync(ProfileEntry entry, string name, bool rename, CancellationToken token)
    {
        var original = await VerifyAsync(entry, token).ConfigureAwait(false);
        var created = await CreateAsync(name, original.Source, token).ConfigureAwait(false);
        if (rename)
        {
            // Publish and verify first. On interruption both copies may remain.
            await VerifyAsync(entry, token).ConfigureAwait(false);
            File.Delete(entry.Path);
        }
        return created;
    }

    public async Task ExportAsync(ProfileEntry entry, string path, CancellationToken token)
    {
        var profile = await VerifyAsync(entry, token).ConfigureAwait(false);
        await CheckedJson.SaveAsync(path, profile, token).ConfigureAwait(false);
    }

    public async Task<ProfileEntry> ImportAsync(string path, CancellationToken token)
    {
        var profile = await CheckedJson.OpenAsync<LocalProfile>(path, token).ConfigureAwait(false);
        if (profile.CreatedAt == default || LocalProfile.ValidName(profile.Name) != profile.Name)
            throw new InvalidDataException("Invalid profile.");
        return await CreateAsync(profile.Name, profile.Source, token).ConfigureAwait(false);
    }

    internal static Task<LocalProfile> OpenFileAsync(string path, CancellationToken token = default)
    {
        var full = Path.GetFullPath(path);
        return new LocalProfiles(Path.GetDirectoryName(full)!).OpenAsync(full, token);
    }

    private async Task<LocalProfile> OpenAsync(string path, CancellationToken token)
    {
        var profile = await CheckedJson.OpenAsync<LocalProfile>(path, token).ConfigureAwait(false);
        if (profile.CreatedAt == default || LocalProfile.ValidName(profile.Name) != profile.Name ||
            !PathFor(profile.Name).Equals(path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid profile.");
        await BackupFile.ValidateAsync(profile.Source, token).ConfigureAwait(false);
        return profile;
    }

    public async Task<IReadOnlyList<ProfileEntry>> ListAsync(CancellationToken token = default)
    {
        if (!Directory.Exists(Folder)) return [];
        List<ProfileEntry> entries = [];
        foreach (var path in Directory.EnumerateFiles(Folder, "*" + Extension))
        {
            token.ThrowIfCancellationRequested();
            try { entries.Add(new(path, await OpenAsync(path, token).ConfigureAwait(false))); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                entries.Add(new(path, null));
            }
        }
        return entries.OrderByDescending(e => e.Profile?.CreatedAt).ToArray();
    }
}

public sealed class ProfileExistsException : IOException;
