#if KEY_USB_PROBE
using BitDo.Devices;

internal static class SettingsProbe
{
    internal static async Task RunAsync(string mode)
    {
        if (mode is not ("volume" or "verify"))
        {
            Console.WriteLine("Погасите ♥. actions — три временных назначения Super A, locks — три блокировки с возвратом, selection — Super A → F13 и три блокировки по одной с возвратом из копии, power — временно Super A → F13 до отдельной команды restore, restore — возврат по журналу.");
            Console.WriteLine($"Для подтверждения введите USB {mode}");
            if (Console.IsInputRedirected || Console.IsOutputRedirected || Console.ReadLine() != $"USB {mode}")
                throw new OperationCanceledException("USB trial cancelled.");
        }
        var device = KeyProbe.Select(WindowsHid.Discover());
        var history = new BackupHistory("Backups");
        var settings = new UsbSettings(history);
        var baseline = await WindowsHid.ReadAsync(device, default);
        if (!UsbSettings.Supported(device, baseline)) throw new InvalidDataException("Unsupported USB profile.");
        Console.WriteLine($"Firmware {baseline.Firmware}, locks {baseline.Locks}, mappings {baseline.Assignments.Count}");
        if (mode == "verify")
        {
            if (!settings.NeedsRecovery) throw new InvalidOperationException("No pending probe.");
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            await settings.RunAsync(device, baseline, null, stream, WindowsHid.Discover, default, verifyOnly: true);
            Console.WriteLine("Original verified. No write sent.");
            return;
        }
        if (mode == "restore")
        {
            if (!settings.NeedsRecovery) throw new InvalidOperationException("No pending probe.");
            await settings.RestoreAsync(device, baseline, default);
            Console.WriteLine("Restored and verified.");
            return;
        }
        if (settings.NeedsRecovery || baseline.Assignments.Any(a => a.Key == Keys108.SuperA))
            throw new InvalidOperationException("Unfinished operation or Super A already in use.");
        if (mode == "power")
        {
            if (baseline.Locks != 0 || baseline.Assignments.Count != 0 || baseline.MacroKeys.Count != 0 ||
                settings.CanUndo || Directory.EnumerateFiles(history.Folder, "*.pending", SearchOption.AllDirectories).Any())
                throw new InvalidOperationException("Empty named profile without pending changes required.");
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            var change = new UsbChange(Keys108.SuperA, new(Keys108.SuperA, 7, 0x6800));
            await settings.RunAsync(device, baseline, change, stream, WindowsHid.Discover, default, temporary: true);
            Console.WriteLine("Super A -> F13 verified. After reconnect turn off Profile and use --settings-usb restore.");
            return;
        }
        if (mode == "selection")
        {
            if (baseline.Locks != 0 || baseline.Assignments.Count != 0 || baseline.MacroKeys.Count != 0 ||
                settings.CanUndo || File.Exists(Path.Combine(history.Folder, "SuperA", "SuperA.pending")))
                throw new InvalidOperationException("Need an empty profile and no previous undo.");
            await CheckSelectionAsync(device, baseline);
            return;
        }
        if (mode == "volume")
        {
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            using var timeout = new CancellationTokenSource(1500);
            byte[] request = [0x52, 0x89, .. new byte[31]];
            await stream.WriteAsync(request, timeout.Token);
            var reply = new byte[33];
            if (await stream.ReadAsync(reply, timeout.Token) != 33 || reply is not [0x54, 0x89, ..])
                throw new InvalidDataException("Volume reply.");
            Console.WriteLine($"Volume reply {Convert.ToHexString(reply)}");
            return;
        }

        const byte key = Keys108.SuperA;
        UsbChange[] changes = mode switch
        {
            "actions" => [new(key, new(key, 7, 0x06E0)), new(key, new(key, 12, 0xCD)), new(key, new(key, 1, 1))],
            "locks" => [new(0, null, 1), new(0, null, 2), new(0, null, 4)],
            _ => throw new ArgumentException(nameof(mode))
        };
        foreach (var change in changes)
        {
            Console.WriteLine($"Testing {change}");
            try
            {
                using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
                await settings.RunAsync(device, baseline, change, stream, WindowsHid.Discover, default, temporary: true);
                await Task.Delay(750);
                var actual = await Retro108.ReadAsync(stream, default);
                if (BackupComparison.Differences(change.Target(baseline), actual).Any())
                    throw new InvalidDataException("Delayed readback.");
                Console.WriteLine($"Confirmed locks={actual.Locks} Super A={actual.Assignments.SingleOrDefault(a => a.Key == key)?.Hex}");
            }
            finally
            {
                if (settings.NeedsRecovery)
                    await settings.RestoreAsync(device, await WindowsHid.ReadAsync(device, default), default);
            }
            await Task.Delay(750);
            var final = await WindowsHid.ReadAsync(device, default);
            if (final.Firmware != baseline.Firmware || BackupComparison.Differences(baseline, final).Any())
                throw new InvalidDataException("Final profile mismatch.");
            Console.WriteLine("Restored and verified.");
        }
    }

    private static async Task CheckSelectionAsync(HidDevice device, KeyboardState baseline)
    {
        const byte key = Keys108.SuperA;
        UsbChange[] trials = [new(key, new(key, 7, 0x6800)), new(0, null, 1), new(0, null, 2), new(0, null, 4)];
        var history = new BackupHistory(Path.Combine("Backups", "Selection"));
        var settings = new UsbSettings(history);
        if (settings.NeedsRecovery) throw new InvalidOperationException("Selection recovery pending.");
        var copy = await history.SaveCheckpointAsync(Backup.Capture(device, baseline, DateTimeOffset.UtcNow, true));
        Console.WriteLine($"Original: {copy.Path}");
        foreach (var trial in trials)
        {
            Change[] selection = [trial.Key == 0 ? new(Field.Lock, trial.LockBit) : new(Field.Assignment, key)];
            var target = trial.Target(baseline);
            // The synthetic target still has the old 81 index. Only plan from a fresh read.
            var reverse = trial.Key == 0 ? trial : new UsbChange(key, null);
            if (BackupComparison.Differences(baseline, reverse.Target(target)).Any())
                throw new InvalidDataException("Invalid reverse plan.");
            bool saved = false, returning = false;
            try
            {
                await settings.SaveAsync(device, baseline, trial, default);
                saved = true;
                await Task.Delay(750);
                var actual = await WindowsHid.ReadAsync(device, default);
                if (BackupComparison.Differences(target, actual).Any()) throw new InvalidDataException("Delayed readback.");
                Console.WriteLine($"Confirmed locks={actual.Locks} Super A={actual.Assignments.SingleOrDefault()?.Hex}");
                var original = await BackupFile.OpenVerifiedAsync(copy.Path, copy.Copy, default);
                if (UsbSettings.PlanProfile(device, actual, original, selection).Length != 1)
                    throw new InvalidDataException("Invalid selection.");
                returning = true;
                await settings.ApplyProfileAsync(device, actual, original, default, selection);
            }
            finally
            {
                // Only undo the setup step. Never replay a failed selective restore.
                if (!returning && (settings.NeedsRecovery || saved))
                {
                    var current = await WindowsHid.ReadAsync(device, default);
                    if (settings.NeedsRecovery || !BackupComparison.Differences(target, current).Any())
                        await settings.RestoreAsync(device, current, default);
                }
            }
            await Task.Delay(750);
            var final = await WindowsHid.ReadAsync(device, default);
            if (final.Firmware != baseline.Firmware || BackupComparison.Differences(baseline, final).Any())
                throw new InvalidDataException("Final profile mismatch.");
            Console.WriteLine($"Restored {selection[0]} and verified.");
        }
    }
}
#endif
