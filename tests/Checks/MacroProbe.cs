#if KEY_USB_PROBE
using BitDo.Devices;

internal static class MacroProbe
{
    internal static async Task RunAsync(string mode)
    {
        var device = KeyProbe.Select(WindowsHid.Discover());
        var history = new BackupHistory("Backups/MacroTrial");
        var manager = new UsbSettings(history);
        var original = await WindowsHid.ReadAsync(device, default);
        const byte key = Keys108.SuperA;
        var macro = HardwareMacro.Create(key, "F13", 1, [MacroEvent.Key(104, true), MacroEvent.Key(104, false)]);
        Console.WriteLine($"FW {original.Firmware} · mappings {original.Assignments.Count} · macros {original.MacroKeys.Count} · pending {manager.NeedsRecovery}");
        if (mode == "verify")
        {
            var first = (await history.ListAsync()).Last().Copy ?? throw new InvalidDataException("Checkpoint");
            if (first.Device != BackupDevice.From(device) || first.State.Firmware != original.Firmware ||
                BackupComparison.Differences(first.State, original).Any()) throw new IOException("Original differs.");
            if (manager.NeedsRecovery)
            {
                using var check = WindowsHid.OpenVerified(device, FileShare.Read);
                await manager.RunAsync(device, original, null, check, WindowsHid.Discover, default, verifyOnly: true);
            }
            Console.WriteLine($"Original verified · pending {manager.NeedsRecovery}");
            return;
        }
        if (mode == "restore")
        {
            if (!manager.NeedsRecovery || original.MacroData is not [var single] || single != macro)
                throw new InvalidDataException("No matching trial.");
            await manager.RestoreAsync(device, original, default);
            Console.WriteLine("Restored and verified");
            return;
        }
        if (!UsbSettings.Supported(device, original) || original.Assignments.Any(a => a.Key == key) ||
            manager.NeedsRecovery || (await history.ListAsync()).Count != 0 ||
            Directory.EnumerateFiles("Backups", "*.pending", SearchOption.AllDirectories).Any())
            throw new InvalidDataException("Trial unavailable.");
        using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
        try
        {
            var saved = await manager.RunAsync(device, original, new(key, null) { Macro = macro },
                stream, WindowsHid.Discover, default, temporary: true);
            Console.WriteLine("Verified F13 name and steps. Restoring.");
            await manager.RunAsync(device, saved, null, stream, WindowsHid.Discover, default);
            Console.WriteLine("Restored and verified");
        }
        catch
        {
            stream.Dispose();
            var state = await WindowsHid.ReadAsync(device, default);
            Console.WriteLine($"Read only after failure: macros {state.MacroKeys.Count}, matches trial {state.MacroData is [var m] && m == macro}, original differences {BackupComparison.Differences(original, state).Count()}");
            throw;
        }
    }
}
#endif
