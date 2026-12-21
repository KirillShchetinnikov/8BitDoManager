using BitDo.Devices;

if (args is ["--profile-name-usb" or "--profile-name-verify", _])
{
#if PROFILE_NAME_USB_PROBE
    Environment.ExitCode = await ProfileNameConsole.RunAsync(args[1], args[0] == "--profile-name-verify");
#else
    Console.Error.WriteLine("Проба имени по USB отключена. Для проверки файла используйте --profile-name-plan.");
    Environment.ExitCode = 2;
#endif
    return;
}

if (args is ["--profile-name"])
{
    await Offline.CheckProfileNameAsync();
    return;
}

if (args is ["--profile-name-plan", _, ..] && args.Length <= 3)
{
    try
    {
        var profile = await LocalProfiles.OpenFileAsync(args[1]);
        var reading = args.Length == 3 ? await BackupFile.OpenAsync(args[2]) : profile.Source;
        Console.WriteLine("Автономная проверка файлов. Устройство не открывается.");
        Console.WriteLine(ProfileNameProtocol.Describe(profile, reading));
        if (ProfileNamePlan.Compare(profile, reading) is not (ProfileNameStatus.Ready or ProfileNameStatus.Matches))
            Environment.ExitCode = 1;
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"Не удалось проверить профиль. {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--super-a-usb" or "--super-a-restore"])
{
#if SUPER_A_USB_PROBE
    Environment.ExitCode = await SuperAConsole.RunAsync(args[0] == "--super-a-restore");
#else
    Console.Error.WriteLine("Аппаратная проба отключена в обычной сборке. Для автономной проверки используйте --super-a.");
    Environment.ExitCode = 2;
#endif
    return;
}

if (args is ["--super-a-plan", var path])
{
    try { Console.WriteLine(SuperAProtocol.Describe(await BackupFile.OpenAsync(path))); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine($"Не удалось проверить копию. {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--keys"])
{
    await Offline.CheckKeysAsync();
    return;
}

if (args is ["--super-a"])
{
    await Offline.CheckSuperAAsync();
    return;
}

if (args is ["--discover"] or ["--read"])
{
    foreach (var device in WindowsHid.Discover())
    {
        Console.WriteLine($"{device.Model} REV={device.Revision:X4} usage={device.UsagePage:X4}/{device.Usage:X4} IN={device.InputLength} OUT={device.OutputLength} profile={device.CanRead} bluetoothInfo={device.IsBluetooth}");
        if (device.IsBluetooth && args is ["--read"])
        {
            var info = await BluetoothReader.ReadAsync(device, CancellationToken.None);
            Console.WriteLine($"Bluetooth firmware={info.Firmware ?? "?"}, battery={info.BatteryLevel?.ToString() ?? "?"}%");
        }
        if (device.CanRead && args is ["--read"])
        {
            KeyboardState state;
            try { state = await WindowsHid.ReadAsync(device, CancellationToken.None); }
            catch (ReceiverOfflineException)
            {
                Console.WriteLine("2.4 GHz receiver present without a keyboard link");
                continue;
            }
            Console.WriteLine($"Firmware={state.Firmware ?? "?"}, battery estimate={state.BatteryEstimate?.ToString() ?? "?"}");
            Console.WriteLine($"Profile length={state.Profile.Length}, locks={state.Locks:X2}, mappings={state.Assignments.Count}, macros={state.MacroKeys.Count}");
            foreach (var a in state.Assignments) Console.WriteLine($"{Keys108.Name(a.Key)} {a.Hex}");
        }
    }
    return;
}

if (args.Length == 0) await Offline.RunAsync();
else
{
    Console.Error.WriteLine("Для автономной проверки укажите --super-a, --super-a-plan <копия>, --profile-name или --profile-name-plan <профиль> [копия].");
    Environment.ExitCode = 2;
}
