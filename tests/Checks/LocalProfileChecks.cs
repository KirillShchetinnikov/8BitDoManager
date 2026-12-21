using BitDo.Devices;
using System.Text.Json.Nodes;

internal static partial class Offline
{
    private static async Task CheckLocalProfilesAsync(string folder, Backup source, KeyboardState configured, KeyboardState multi)
    {
        var store = new LocalProfiles(Path.Combine(folder, "Profiles"));
        Check(!Directory.Exists(store.Folder) && (await store.ListAsync()).Count == 0,
            "existing installs start without profiles or automatic profile creation");
        foreach (var name in new[] { "", "   ", "a\0b", "a\nb", "\uD800", "A\u00ff", "\uff01", "A\u0100",
                     new string('я', 31), new string('a', 29) + "🎮" })
            await ExpectAsync<ArgumentException>("reject invalid or lossy profile name", () => store.CreateAsync(name, source));
        Check(!Directory.Exists(store.Folder) && LocalProfile.ValidName(new string('я', 28) + "🎮")?.Length == 30,
            "limit counts whole UTF-16 code units without clipping a surrogate pair");

        var first = await store.CreateAsync("  Основной  ", source);
        Check(first.Profile!.Name == "Основной" && first.Profile.Settings.Profile == "Основной" &&
            first.Profile.Source.State.Profile == "" && first.Profile.Settings.Assignments.Count == 0 &&
            first.Profile.Source.State.Responses.SequenceEqual(source.State.Responses) && source.State.Profile == "",
            "name an empty keyboard locally without rewriting the capture");
        var exported = Path.Combine(folder, "portable.profile.json");
        await store.ExportAsync(first, exported, default);
        var other = new LocalProfiles(Path.Combine(folder, "import"));
        var imported = await other.ImportAsync(exported, default);
        var duplicate = await other.DuplicateAsync(imported, "Copy", false, default);
        var renamed = await other.DuplicateAsync(duplicate, "Renamed", true, default);
        Check(!File.Exists(duplicate.Path) && File.Exists(imported.Path) && (await other.ListAsync()).Count == 2 &&
            BackupFile.Digest(renamed.Profile!.Source) == BackupFile.Digest(source), "portable profile copy and rename preserve capture");
        await ExpectAsync<ProfileExistsException>("import cannot overwrite", () => other.ImportAsync(exported, default));
        var before = await File.ReadAllTextAsync(first.Path);
        await ExpectAsync<ProfileExistsException>("case-insensitive duplicate cannot overwrite a profile",
            () => store.CreateAsync("основной", source with { State = configured }));
        Check(before == await File.ReadAllTextAsync(first.Path), "collision leaves the previous file intact");
        await ExpectAsync<InvalidDataException>("a profile is not a hardware backup",
            () => BackupFile.OpenAsync(first.Path));

        var populated = source with { State = configured };
        var original = BackupFile.Digest(populated);
        var second = await store.CreateAsync("Игры", populated);
        var third = await store.CreateAsync("Разработка", source with { State = multi });
        var list = await new LocalProfiles(store.Folder).ListAsync();
        var games = list.Single(x => x.Path == second.Path).Profile!;
        Check(list.Count == 3 && games.Settings.Profile == "Игры" && games.Settings.Locks == 5 &&
            games.Settings.Assignments.SequenceEqual(configured.Assignments) &&
            games.Settings.MacroKeys.SequenceEqual(configured.MacroKeys) &&
            games.Source.State.Profile == "Основной" && BackupFile.Digest(games.Source) == original &&
            BackupFile.Digest(populated) == original &&
            list.Single(x => x.Path == third.Path).Profile!.Settings is { Assignments.Count: 16, MacroKeys.Count: 8 },
            "reopen named profiles with shortcuts, media, lock bits, macro keys and all reports");
        Check((await new BackupHistory(store.Folder).ListAsync()).Count == 0 &&
            !Directory.EnumerateFiles(store.Folder, "*.tmp").Any(), "local profiles never appear in history");

        await ExpectAsync<InvalidDataException>("inconsistent source cannot be turned into a local profile",
            () => store.CreateAsync("Broken", source with { State = configured with { Locks = 1 } }));
        await ExpectAsync<OperationCanceledException>("cancel before saving a profile",
            () => store.CreateAsync("Cancelled", source, new CancellationToken(true)));
        await ExpectAsync<IOException>("no success if profile folder is blocked",
            () => new LocalProfiles(first.Path).CreateAsync("Blocked", source));
        var json = JsonNode.Parse(before)!;
        json["Data"]!["Source"]!["State"]!["Locks"] = 1;
        await File.WriteAllTextAsync(first.Path, json.ToJsonString());
        var damaged = await store.ListAsync();
        Check(damaged.Count == 3 && damaged.Single(x => x.Path == first.Path).Profile == null &&
            damaged.Count(x => x.Profile != null) == 2, "damaged profile isolated, no partial files after errors");
        await ExpectAsync<ProfileExistsException>("damaged profile cannot be silently replaced",
            () => store.CreateAsync("Основной", source));

        var keyboard = new SimulatedKeyboard
        {
            Name = "", Flags = 0x81, Macro = 241, SuperA = new(Keys108.SuperA, 7, 0x6800),
            OrdinaryA = new(4, 99, 0x12345678)
        };
        var baseline = source with { State = await keyboard.ProfileAsync() };
        var named = (await store.CreateAsync("Рабочий", baseline)).Profile!;
        var settings = named.Settings;
        var expected = baseline.State with
        {
            Profile = settings.Profile, Locks = settings.Locks, Assignments = settings.Assignments, MacroKeys = settings.MacroKeys
        };
        Check(BackupComparison.Differences(baseline.State, expected).SequenceEqual([new Change(Field.Profile)]) &&
            named.Source.State.Profile == "" && settings.Profile == "Рабочий" &&
            settings.Assignments.Contains(keyboard.SuperA) && keyboard.Attempts.Count == 0,
            "only the name changes with a stored F13, macro, unknown mapping and lock bit");
    }
}
