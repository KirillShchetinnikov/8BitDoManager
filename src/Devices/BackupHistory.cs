namespace BitDo.Devices;

public sealed record HistoryEntry(string Path, Backup? Copy);

public sealed class BackupHistory(string directory)
{
    public string Folder { get; } = Path.GetFullPath(directory);
    private readonly SemaphoreSlim gate = new(1, 1);

    // Names order by the time the file was saved, including manual copies of an earlier reading.
    private IEnumerable<string> Paths()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "*.8bd.json").OrderDescending(StringComparer.OrdinalIgnoreCase);
    }

    private static async Task<HistoryEntry> ReadEntryAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return new(path, await BackupFile.OpenAsync(path, token).ConfigureAwait(false)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            // Keep a bad file visible in history without hiding older copies.
            return new(path, null);
        }
    }

    public async Task<IReadOnlyList<HistoryEntry>> ListAsync(CancellationToken token = default)
    {
        List<HistoryEntry> entries = [];
        foreach (var path in Paths())
            entries.Add(await ReadEntryAsync(path, token).ConfigureAwait(false));
        return entries;
    }

    public async Task<string?> AddAsync(Backup snapshot, CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(Folder);
            if (snapshot.Automatic)
            {
                foreach (string path in Paths())
                {
                    var previous = (await ReadEntryAsync(path, token).ConfigureAwait(false)).Copy;
                    if (previous == null || previous.Device != snapshot.Device) continue;
                    if (previous.State.Firmware == snapshot.State.Firmware &&
                        !BackupComparison.Differences(previous.State, snapshot.State).Any())
                        return null;
                    break;
                }
            }

            var name = FormattableString.Invariant($"{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.8bd.json");
            var destination = Path.Combine(Folder, name);
            await BackupFile.SaveAsync(destination, snapshot, token).ConfigureAwait(false);
            return destination;
        }
        finally { gate.Release(); }
    }
}
