using BitDo.Devices;

internal static partial class Offline
{
    private static async Task CheckHistoryAsync(string folder, Backup snapshot, KeyboardState populated,
        KeyboardState multi)
    {
        await CheckProfileCacheAsync(folder, snapshot, populated);
        var history = new BackupHistory(Path.Combine(folder, "Backups"));
        var first = snapshot with { Automatic = true };
        var firstPath = await history.AddAsync(first);
        Check(firstPath != null && File.Exists(firstPath), "initial automatic backup");
        Check(await new BackupHistory(history.Folder).AddAsync(first) == null, "automatic deduplication after restart");
        var frames = first.State.Responses.ToArray();
        var battery = Convert.FromHexString(frames[^1]);
        battery[11] = 45;
        frames[^1] = Convert.ToHexString(battery);
        var discharged = first with { State = first.State with { BatteryEstimate = 45, Responses = frames } };
        Check(await history.AddAsync(discharged) == null, "battery and raw telemetry do not create history");
        var manual = await history.AddAsync(discharged with { Automatic = false });
        Check(manual != null && manual != firstPath, "manual backup is always kept");
        var results = await Task.WhenAll(history.AddAsync(first with { State = multi }),
            history.AddAsync(first with { State = multi }));
        Check(results.Count(path => path != null) == 1, "concurrent identical changes saved once");
        var reverted = await history.AddAsync(first);
        var records = await history.ListAsync();
        Check(records.Count == 4 && records[0].Path == reverted && records[1].Copy!.State.Assignments.Count == 16 &&
            records[^1].Path == firstPath, "most recent first and preserve reversion");
        await File.WriteAllTextAsync(reverted!, "bad data");
        Check((await history.ListAsync())[0].Copy == null && await history.AddAsync(first) != null &&
            await File.ReadAllTextAsync(reverted!) == "bad data", "damaged copy does not hide others or get overwritten");
        await ExpectAsync<IOException>("unwritable history directory", () => new BackupHistory(manual!).AddAsync(first));

        var checkpoint = await history.SaveCheckpointAsync(snapshot);
        var repeat = await history.SaveCheckpointAsync(snapshot);
        Check(checkpoint.Path != firstPath && repeat.Path != checkpoint.Path && File.Exists(repeat.Path) &&
            checkpoint.Copy.Automatic && checkpoint.Copy.CapturedAt == snapshot.CapturedAt &&
            !ReferenceEquals(checkpoint.Copy.State, snapshot.State) &&
            checkpoint.Copy.State.Responses.SequenceEqual(snapshot.State.Responses) &&
            await history.AddAsync(first) == null, "fresh verified copies bypass only automatic deduplication");
        await ExpectAsync<InvalidDataException>("reject a valid file from another capture with identical settings",
            () => BackupFile.OpenVerifiedAsync(checkpoint.Path, discharged));
        await File.WriteAllTextAsync(checkpoint.Path, "{}");
        await ExpectAsync<InvalidDataException>("reject a damaged checkpoint",
            () => BackupFile.OpenVerifiedAsync(checkpoint.Path, first));
        await ExpectAsync<OperationCanceledException>("cancel before creating a checkpoint",
            () => history.SaveCheckpointAsync(first, new CancellationToken(true)));

        var diff = new BackupComparison(first, first with { State = populated });
        Check(diff.Status == Compatibility.MissingFirmware && diff.HasMacros && !diff.CanPreview &&
            diff.Changes.Count == 6, "profile, two locks, two keys and macro list differ");
        Check(new BackupComparison(first, first with { State = multi }).CanPreview == false,
            "macros without steps block preview");
        Check(new BackupComparison(null, first).Status == Compatibility.Offline &&
            new BackupComparison(first, first with { Device = first.Device with { Revision = 999 } }).Status == Compatibility.DeviceMismatch &&
            new BackupComparison(first, first with { State = first.State with { Firmware = "other" } }).Status == Compatibility.FirmwareMismatch,
            "offline, different revision and different firmware are distinct");
        Check(!new BackupComparison(first, first with { State = first.State with { Locks = 128 } }).CanPreview &&
            !new BackupComparison(first, first with { State = first.State with { Assignments = [new(4, 99, 1)] } }).CanPreview,
            "unsupported lock bits and unknown action types block preview");
        var live = first with { State = first.State with { Assignments = [new(232, 7, 0x400), new(233, 7, 0x500)] } };
        var saved = first with { State = first.State with { Profile = "Work", Locks = 5, Assignments = populated.Assignments } };
        var verified = new BackupComparison(live, saved);
        var partial = verified.Preview([new(Field.Assignment, 232), new(Field.Lock, 1)]);
        Check(partial.Locks == 1 && partial.Profile == "" && partial.Assignments.Single().Key == 233 &&
            live.State.Locks == 0 && live.State.Assignments.Count == 2, "isolated preview removes one mapping and changes one lock");
        var full = verified.Preview(verified.Changes);
        Check(full.Locks == 5 && full.Profile == "Work" && full.Assignments.SequenceEqual(populated.Assignments.OrderBy(a => a.Key)),
            "full preview adds, removes and replaces mappings");
        await ExpectAsync<InvalidOperationException>("incomplete preview denied", () => Task.FromResult(diff.Preview(diff.Changes)));
        Check(!BackupComparison.Differences(multi, multi with { Assignments = multi.Assignments.Reverse().ToArray(),
            MacroKeys = multi.MacroKeys.Reverse().ToArray() }).Any(), "order independent diff");
    }

    private static async Task CheckProfileCacheAsync(string folder, Backup snapshot, KeyboardState populated)
    {
        var history = new BackupHistory(Path.Combine(folder, "Cache"));
        Check(await history.LatestProfileAsync() == null, "no profile before first reading");
        var first = snapshot with { State = populated, CapturedAt = snapshot.CapturedAt.AddMinutes(-1) };
        var newer = snapshot with { State = populated, Automatic = true };
        await history.AddAsync(newer);
        await history.AddAsync(first);
        Check((await history.LatestProfileAsync())?.CapturedAt == newer.CapturedAt,
            "existing history uses the time of capture, not the order of files");

        await history.CacheProfileAsync(snapshot);
        var repeated = newer with { CapturedAt = newer.CapturedAt.AddMinutes(1) };
        await history.CacheProfileAsync(repeated);
        var reopened = new BackupHistory(history.Folder);
        var cached = await reopened.LatestProfileAsync();
        Check(await history.AddAsync(repeated) == null && (await reopened.ListAsync()).Count == 2 &&
            cached?.CapturedAt == repeated.CapturedAt && cached.State.MacroKeys.SequenceEqual(populated.MacroKeys),
            "a repeated reading refreshes the cached profile without duplicating history");
        await ExpectAsync<InvalidDataException>("refuse inconsistent cache data", () => history.CacheProfileAsync(
            snapshot with { State = snapshot.State with { Profile = "invalid" } }));
        await ExpectAsync<OperationCanceledException>("cancel profile cache update",
            () => history.CacheProfileAsync(first, new CancellationToken(true)));
        Check((await reopened.LatestProfileAsync())?.CapturedAt == repeated.CapturedAt,
            "failed cache saves leave the previous reading intact");
        await File.WriteAllTextAsync(Path.Combine(history.Folder, "LastProfile.json"), "{}");
        Check((await reopened.LatestProfileAsync())?.CapturedAt == newer.CapturedAt,
            "corrupt cache falls back to the latest valid backup");
    }
}
