using BitDo.Devices;

internal static partial class Offline
{
    internal static async Task CheckKeysAsync()
    {
        var temp = Directory.CreateTempSubdirectory("8bd-keys-");
        try
        {
            BackupHistory History() => new(Path.Combine(temp.FullName, Guid.NewGuid().ToString("N")));
            var all = Keys108.Remappable;
            Check(all.Distinct().Count() == 111 && all.Except(Keys108.Buttons).Count() == 101 &&
                Keys108.Buttons.SequenceEqual(new byte[] { 233, 232, 240, 241, 238, 239, 236, 237, 234, 235 }),
                "101 ordinary keys, Super A/B and all eight external keys in physical order");
            var baseline = await new SimulatedKeyboard().ProfileAsync();
            foreach (var key in Enumerable.Range(0, 256).Select(i => (byte)i).Except(all))
            {
                try { _ = new KeyMappingPlan(Usb, baseline, key, 0x6800); }
                catch (ArgumentOutOfRangeException) { continue; }
                throw new Exception($"Accepted fixed key {key:X2}");
            }
            Check(true, "all other 145 source IDs rejected");
            var full = new SimulatedKeyboard { TrialKey = 4, NoOtherKeys = true };
            foreach (var key in all) full.SetSlot(key, new(key, 7, 0x06E0));
            var state = await full.ProfileAsync();
            var plan = new KeyMappingPlan(Usb, state, 4, 0x7300);
            var history = History();
            var trial = new KeyMappingTrial(plan, history, full);
            Check(state.Assignments.Count == 111 && state.Responses.Count(r => r.StartsWith("5481")) == 8 &&
                await trial.ApplyAsync() == TrialResult.Applied && full.Attempts.Single() == new Assignment(4, 7, 0x7300) &&
                BackupComparison.Differences(state, await full.ProfileAsync()).SequenceEqual([new Change(Field.Assignment, 4)]) &&
                await trial.RunAsync() == TrialResult.Restored && !BackupComparison.Differences(state, await full.ProfileAsync()).Any() &&
                (await history.ListAsync()).All(e => e.Copy?.State.Assignments.Count == 111),
                "ordinary A → F24 → Ctrl+C with all 111 slots and eight index pages");
            var blank = new SimulatedKeyboard { TrialKey = 0x58, NoOtherKeys = true };
            var empty = await blank.ProfileAsync();
            var capture = Backup.Capture(Usb, empty, DateTimeOffset.UtcNow, true);
            var saved = await History().SaveCheckpointAsync(capture, default);
            Check(saved.Copy.State.DirectKey == 0x58 && empty.Responses.Count(r => r.StartsWith("548358")) == 1,
                "a blank ordinary key has one direct answer preserved and replayed from the checkpoint");
            await ExpectAsync<InvalidDataException>("mismatching direct key and capture rejected", () =>
                BackupFile.ValidateAsync(capture with { State = empty with { DirectKey = 0x28 } }, default));
            await ExpectAsync<InvalidDataException>("no extra direct query for a fixed key", () =>
                BackupFile.ValidateAsync(capture with { State = empty with { DirectKey = 0x53 } }, default));
            var inconsistent = new SimulatedKeyboard { TrialKey = 0x28, NoOtherKeys = true };
            Check(await new KeyMappingTrial(new(Usb, empty, 0x58, 0x6800), History(), inconsistent).RunAsync() ==
                TrialResult.ViewOnly && inconsistent.Attempts.Count == 0, "Num Enter needs its own direct reading, not Enter");
            var esc = new SimulatedKeyboard { TrialKey = 41 };
            esc.SetSlot(41, new(41, 12, 0xCD));
            var reset = new KeyMappingPlan(Usb, await esc.ProfileAsync(), 41, 0x2900);
            Check(reset.After == null && !reset.Expected.Assignments.Any(a => a.Key == 41) &&
                await new KeyMappingTrial(reset, History(), esc).RunAsync() == TrialResult.Restored &&
                esc.Attempts.SequenceEqual([null, new Assignment(41, 12, 0xCD)]),
                "Esc → Esc clears a mapping and restores the original media action");
            foreach (var action in new[] { new Assignment(4, 7, 0x0400), new Assignment(4, 1, 0xFF000000) })
            {
                var unsafeKey = new SimulatedKeyboard { TrialKey = 4, OrdinaryA = action };
                Check(await new KeyMappingTrial(new(Usb, await unsafeKey.ProfileAsync(), 4, 0x6800), History(), unsafeKey)
                    .RunAsync() == TrialResult.ViewOnly && unsafeKey.Attempts.Count == 0,
                    "refuse an original slot that would clear or merge on recovery");
            }
            await CheckKeyProbesAsync(History);
        }
        finally { temp.Delete(true); }
    }
}
