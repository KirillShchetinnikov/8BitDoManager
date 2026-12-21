#if KEY_USB_PROBE
using BitDo.Devices;

internal static class SettingsProbe
{
    internal static async Task RunAsync(string mode)
    {
        if (mode != "volume")
        {
            Console.WriteLine("Погасите ♥. actions — три временных назначения Super A, locks — три блокировки с возвратом, restore — возврат по журналу.");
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
        if (mode == "restore")
        {
            if (!settings.NeedsRecovery) throw new InvalidOperationException("No pending probe.");
            await settings.RestoreAsync(device, baseline, default);
            Console.WriteLine("Restored and verified.");
            return;
        }
        if (settings.NeedsRecovery || baseline.Assignments.Any(a => a.Key == Keys108.SuperA))
            throw new InvalidOperationException("Unfinished operation or Super A already in use.");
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
}
#endif
