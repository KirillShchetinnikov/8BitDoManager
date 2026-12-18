using BitDo.Devices;
using System.Text.Json.Nodes;

internal static partial class Offline
{
    private static async Task ExpectAsync<T>(string name, Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { Check(true, name); return; }
        throw new Exception(name);
    }

    private static async Task CheckBackupsAsync(HidDevice usb, KeyboardState empty, KeyboardState populated,
        KeyboardState multi)
    {
        var folder = Directory.CreateTempSubdirectory("8bd-checks-");
        try
        {
            var path = Path.Combine(folder.FullName, "manual.8bd.json");
            var other = Path.Combine(folder.FullName, "test.json");
            var snapshot = Backup.Capture(usb, empty, DateTimeOffset.UtcNow, false);
            await BackupFile.SaveAsync(path, snapshot);
            var original = await File.ReadAllTextAsync(path);
            var loaded = await BackupFile.OpenAsync(path);
            Check(loaded.Device == snapshot.Device && loaded.CapturedAt == snapshot.CapturedAt &&
                loaded.State.Responses.SequenceEqual(empty.Responses) && !original.Contains("vid_2dc8"),
                "round trip includes device and all packets but no Windows path");
            await CheckHistoryAsync(folder.FullName, snapshot, populated, multi);
            await CheckLocalProfilesAsync(folder.FullName, snapshot, populated, multi);

            foreach (var state in new[] { populated, multi })
            {
                var file = Path.Combine(folder.FullName, $"{state.Assignments.Count}.json");
                await BackupFile.SaveAsync(file, snapshot with { State = state });
                var copy = await BackupFile.OpenAsync(file);
                Check(copy.State.Responses.SequenceEqual(state.Responses) && copy.State.Profile == state.Profile &&
                    copy.State.Assignments.SequenceEqual(state.Assignments) && copy.State.MacroKeys.SequenceEqual(state.MacroKeys),
                    $"round trip with {state.Assignments.Count} assignments and incomplete telemetry");
            }

            await ExpectAsync<IOException>("never overwrite an existing backup",
                () => BackupFile.SaveAsync(path, snapshot with { State = populated }));
            await ExpectAsync<OperationCanceledException>("cancelled backup",
                () => BackupFile.SaveAsync(other, snapshot, new CancellationToken(true)));
            Check(!File.Exists(other) && !folder.EnumerateFiles("*.tmp").Any() && original == await File.ReadAllTextAsync(path),
                "no residue or damage after cancellation and collision");

            await ExpectAsync<InvalidDataException>("refuse inconsistent data even before calculating digest",
                () => BackupFile.SaveAsync(other, snapshot with { State = empty with { Locks = 3 } }));
            await ExpectAsync<InvalidDataException>("incomplete configuration report set",
                () => BackupFile.SaveAsync(other, snapshot with { State = empty with { Responses = empty.Responses.Take(13).ToArray() } }));
            await ExpectAsync<InvalidDataException>("unexpected leftover raw report",
                () => BackupFile.SaveAsync(other, snapshot with { State = empty with { Responses = [.. empty.Responses, empty.Responses[0]] } }));
            var json = JsonNode.Parse(original)!;
            json["Data"]!["Device"]!["Revision"] = 42;
            await File.WriteAllTextAsync(other, json.ToJsonString());
            await ExpectAsync<InvalidDataException>("checksum covers device identity", () => BackupFile.OpenAsync(other));
            foreach (string content in new[] { original[..50], original.Replace("\"Format\": 1", "\"Format\": 2"),
                         original.Replace("\"Format\": 1", "\"Format\": 1, \"Format\": 1"),
                         original.Replace("\"Responses\": [", "\"Responses\": null, \"Discarded\": ["),
                         new string(' ', 128 * 1024 + 1) })
            {
                await File.WriteAllTextAsync(other, content);
                await ExpectAsync<InvalidDataException>("reject invalid JSON, schema or size", () => BackupFile.OpenAsync(other));
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
