using BitDo.Devices;

internal static partial class Offline
{
    private static readonly Assignment F13 = new(Keys108.SuperA, 7, 0x6800);
    private static readonly Assignment CopyAction = new(Keys108.SuperA, 7, 0x06E0);

    internal static async Task CheckSuperAAsync()
    {
        var folder = Directory.CreateTempSubdirectory("8bd-trial-");
        try
        {
            BackupHistory History() => new(Path.Combine(folder.FullName, Guid.NewGuid().ToString("N")));
            foreach (var before in new Assignment?[] { null, CopyAction })
            {
                var keyboard = new SimulatedKeyboard { SuperA = before };
                var start = await keyboard.ProfileAsync();
                var plan = new SuperAPlan(Usb, start, 0x6800);
                var history = History();
                await history.AddAsync(Backup.Capture(Usb, start, DateTimeOffset.UtcNow, true));
                keyboard.Battery--;
                keyboard.OnChanged = count =>
                {
                    if (Directory.GetFiles(history.Folder, "*.8bd.json").Length != count + 1)
                        throw new Exception("Missing pre-change backup");
                    keyboard.Battery--;
                };
                var trial = new KeyMappingTrial(plan, history, keyboard);
                var results = await Task.WhenAll(trial.RunAsync(), trial.RunAsync());
                var copies = (await history.ListAsync()).Select(e => e.Copy!).ToArray();
                var final = await keyboard.ProfileAsync();
                Check(results.All(r => r == TrialResult.Restored) && keyboard.Attempts.SequenceEqual([F13, before]) &&
                    keyboard.SuperA == before && !BackupComparison.Differences(start, final).Any() &&
                    copies.Length == 3 && copies.All(c => c.Automatic) &&
                    copies.Single(c => c.State.BatteryEstimate == 89).State.Assignments.SequenceEqual(start.Assignments) &&
                    copies.Single(c => c.State.BatteryEstimate == 88).State.Assignments.SequenceEqual(plan.Expected.Assignments) &&
                    !start.Responses.SequenceEqual(final.Responses) && start.Responses.SequenceEqual(plan.Original.Responses),
                    before == null ? "Super A · unassigned → F13 → unassigned, two fresh verified backups" :
                        "Super A · Ctrl+C → F13 → Ctrl+C, concurrent run applies only once");
            }

            var baseline = await new SimulatedKeyboard().ProfileAsync();
            await CheckSuperAProtocolAsync(baseline);
            var change = new SuperAPlan(Usb, baseline, 0x6800);
            var unchanged = new SimulatedKeyboard { SuperA = F13 };
            var same = new SuperAPlan(Usb, await unchanged.ProfileAsync(), 0x6800);
            var noChange = History();
            Check(!same.HasChange && await new KeyMappingTrial(same, noChange, unchanged).RunAsync() == TrialResult.NoChange &&
                unchanged.Attempts.Count == 0 && !Directory.Exists(noChange.Folder), "original action has no diff or side effects");

            await CheckTrialLimitsAsync(change, History);
            await CheckTrialRecoveryAsync(change, History);
            await CheckMappingSaveAsync(History);
            await CheckUsbSettingsAsync(History);
            await CheckProbeAsync(History);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task CheckTrialLimitsAsync(SuperAPlan plan, Func<BackupHistory> history)
    {
        async Task ViewOnly(string reason, SimulatedKeyboard keyboard, SuperAPlan? draft = null)
        {
            var trial = new KeyMappingTrial(draft ?? plan, history(), keyboard);
            Check(await trial.RunAsync() == TrialResult.ViewOnly && keyboard.Attempts.Count == 0, reason);
        }

        var second = Usb with { Path = Usb.Path + "2" };
        await ViewOnly("ambiguous USB devices", new() { Devices = [Usb, second] });
        await ViewOnly("same model on a different path", new() { Devices = [second] });
        await ViewOnly("USB revision changed", new() { Devices = [Usb with { Revision = 0x115 }] });
        await ViewOnly("incompatible firmware", new() { OtherFirmware = true });
        await ViewOnly("profile changed before the trial", new() { Name = "Games" });
        await ViewOnly("unknown proposed action", new(), new(Usb, plan.Original, 0xFF00));
        var radio = Usb with { Product = 0x520A, Path = @"\\?\hid#vid_2dc8&pid_520a&mi_01#test" };
        await ViewOnly("receiver is never a trial target", new() { Devices = [radio] }, new(radio, plan.Original, 0x6800));
        await ViewOnly("missing firmware", new(), new(Usb, plan.Original with { Firmware = null }, 0x6800));
        foreach (var (reason, unsupported) in new (string, SimulatedKeyboard)[]
        {
            ("macro without steps", new() { Macro = 240 }), ("unknown lock", new() { Flags = 8 }),
            ("unknown action on ordinary A", new() { OrdinaryA = new(4, 99, 1) }),
            ("unknown media usage", new() { SuperA = new(233, 12, 0xFFFF) }),
            ("untested firmware", new() { OtherFirmware = true })
        })
            await ViewOnly(reason, unsupported, new(Usb, await unsupported.ProfileAsync(), 0x6800));
        var swapped = new SimulatedKeyboard();
        swapped.OnRead = n => { if (n == 2) swapped.Flags = 3; };
        await ViewOnly("locks changed during backup", swapped);

        var broken = new SimulatedKeyboard { Incomplete = true };
        await ExpectAsync<InvalidDataException>("incomplete source reports",
            () => new KeyMappingTrial(plan, history(), broken).RunAsync());
        var blocked = history();
        await File.WriteAllTextAsync(blocked.Folder, "file");
        var keyboard = new SimulatedKeyboard();
        await ExpectAsync<IOException>("backup failure stops the trial",
            () => new KeyMappingTrial(plan, blocked, keyboard).RunAsync());
        Check(keyboard.Attempts.Count == 0 && broken.Attempts.Count == 0, "no change without a verified copy");

        var damaged = history();
        var tampered = new SimulatedKeyboard
        {
            OnRead = n =>
            {
                if (n == 2) File.WriteAllText(Directory.GetFiles(damaged.Folder).Single(), "{}");
            }
        };
        await ExpectAsync<InvalidDataException>("checkpoint damaged during the last profile check",
            () => new KeyMappingTrial(plan, damaged, tampered).RunAsync());
        Check(tampered.Attempts.Count == 0, "damaged checkpoint stops the first change");
    }

    private static async Task CheckTrialRecoveryAsync(SuperAPlan plan, Func<BackupHistory> history)
    {
        var ignored = new SimulatedKeyboard { IgnoreNext = true };
        var missing = new KeyMappingTrial(plan, history(), ignored);
        Check(await missing.RunAsync() == TrialResult.NotApplied && await missing.RunAsync() == TrialResult.NotApplied &&
            ignored.Attempts.Count == 1, "readback detects an ignored assignment without a retry");

        foreach (int step in new[] { 1, 2 })
        {
            var keyboard = new SimulatedKeyboard();
            keyboard.OnChanged = n => { if (n == step) throw new TimeoutException(); };
            var trial = new KeyMappingTrial(plan, history(), keyboard);
            await ExpectAsync<TimeoutException>($"lost confirmation at step {step}", () => trial.RunAsync());
            int reads = keyboard.Reads;
            keyboard.OnRead = _ =>
            {
                if (keyboard.Attempts.Count != step) throw new Exception("Repeated before reading");
                keyboard.OnRead = null;
            };
            Check(await trial.RunAsync() == TrialResult.Restored && keyboard.Reads > reads &&
                keyboard.Attempts.SequenceEqual([F13, null]), "reread after timeout, no duplicate action");
        }

        var disconnected = new SimulatedKeyboard();
        disconnected.OnRead = n => { if (n == 3) throw new IOException("Unplugged"); };
        var pending = new KeyMappingTrial(plan, history(), disconnected);
        await ExpectAsync<IOException>("disconnect before reading back F13", () => pending.RunAsync());
        Check(await new KeyMappingTrial(plan, history(), disconnected).RunAsync() == TrialResult.ViewOnly &&
            disconnected.Attempts.Count == 1 && await pending.RunAsync() == TrialResult.Restored &&
            disconnected.Attempts.SequenceEqual([F13, null]), "only the interrupted trial can resume after reconnect");

        using var cancel = new CancellationTokenSource();
        var cancelled = new SimulatedKeyboard { OnChanged = n => { if (n == 1) cancel.Cancel(); } };
        var interrupted = new KeyMappingTrial(plan, history(), cancelled);
        await ExpectAsync<OperationCanceledException>("cancel between change and readback",
            () => interrupted.RunAsync(cancel.Token));
        cancelled.Devices = [Usb, Usb with { Path = Usb.Path + "2" }];
        await ExpectAsync<InvalidDataException>("second device blocks resuming a rollback", () => interrupted.RunAsync());
        cancelled.Devices = [Usb];
        cancelled.Incomplete = true;
        await ExpectAsync<InvalidDataException>("partial readback blocks rollback", () => interrupted.RunAsync());
        cancelled.Incomplete = false;
        Check(cancelled.Attempts.Count == 1 && await interrupted.RunAsync() == TrialResult.Restored &&
            cancelled.Attempts.SequenceEqual([F13, null]), "resume only after an unambiguous complete reading");

        var corrupt = new SimulatedKeyboard();
        var files = history();
        corrupt.OnChanged = _ => File.WriteAllText(Directory.GetFiles(files.Folder).Single(), "{}");
        await ExpectAsync<InvalidDataException>("damaged recovery copy blocks rollback",
            () => new KeyMappingTrial(plan, files, corrupt).RunAsync());
        Check(corrupt.Attempts.SequenceEqual([F13]), "no unverified restore from memory");

        foreach (int read in new[] { 3, 4, 5 })
        {
            var conflict = new SimulatedKeyboard();
            conflict.OnRead = n => { if (n == read) conflict.OrdinaryA = new(4, 12, 0xE2); };
            await ExpectAsync<InvalidDataException>($"detect unrelated changes at read {read}",
                () => new KeyMappingTrial(plan, history(), conflict).RunAsync());
            Check(conflict.Attempts.Count == (read == 5 ? 2 : 1) && conflict.OrdinaryA.Value == 0xE2,
                "never overwrite an unrelated key or claim a full restore");
        }
    }
}
