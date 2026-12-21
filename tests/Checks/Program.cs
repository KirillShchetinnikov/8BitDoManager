using BitDo.Devices;

#if KEY_USB_PROBE
if (args is ["--macro-playback", "check" or "series" or "power" or "restore"])
{
    Environment.ExitCode = await SuperASeries.PlayAsync(args[1]);
    return;
}

if (args is ["--macro-usb", "F13" or "verify" or "restore"])
{
    try { await MacroProbe.RunAsync(args[1]); }
    catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
    return;
}

if (args is ["--settings-usb", var mode])
{
    try { await SettingsProbe.RunAsync(mode); }
    catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or
        UnauthorizedAccessException or OperationCanceledException or TimeoutException or System.ComponentModel.Win32Exception)
    {
        Console.Error.WriteLine(ex.Message);
        if (File.Exists(Path.Combine("Backups", "Manager.pending")))
            Console.Error.WriteLine("Сохраните Backups. Перед возвратом сверьте профиль и журнал. Не повторяйте запись.");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--super-a-series", var from, var to])
{
    Environment.ExitCode = SuperASeries.ShowRange(from, to);
    return;
}
#endif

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
    Environment.ExitCode = await KeyConsole.RunAsync(args[0] == "--super-a-restore");
#else
    Console.Error.WriteLine("Аппаратная проба отключена в обычной сборке. Для автономной проверки используйте --super-a.");
    Environment.ExitCode = 2;
#endif
    return;
}

if (args is ["--super-a-plan", var path])
{
    try { Console.WriteLine(KeyProtocol.SuperA.Describe(await BackupFile.OpenAsync(path))); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine($"Не удалось проверить копию. {ex.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--key-list"])
{
    foreach (var id in Keys108.Buttons.Concat(Keys108.Remappable.Except(Keys108.Buttons)))
        Console.WriteLine($"0x{id:X2}  {Keys108.Name(id)}");
    return;
}

if (args is ["--key-plan" or "--key-verify", _, _, ..] && args.Length <= 4 ||
    args is ["--key-usb" or "--key-restore", _, ..] && args.Length <= 3)
{
    bool hasFile = args[0] is "--key-plan" or "--key-verify";
    try
    {
        var target = KeyProtocol.Parse(args[1], args.Length == (hasFile ? 4 : 3) ? args[^1] : "F13");
        if (args[0] == "--key-plan")
        {
            var backup = await BackupFile.OpenAsync(args[2]);
            Console.WriteLine("Автономная проверка копии. Устройство не открывается.");
            Console.WriteLine(target.Describe(backup));
            if (target.BlockReason(backup) != null) Environment.ExitCode = 1;
            return;
        }
#if KEY_USB_PROBE
        Environment.ExitCode = await KeyConsole.RunAsync(args[0] == "--key-restore", target, hasFile ? args[2] : null);
#else
        Console.Error.WriteLine("Аппаратная проба отключена. Для проверки копии используйте --key-plan.");
        Environment.ExitCode = 2;
#endif
    }
    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine(ex.Message);
        Environment.ExitCode = ex is ArgumentException ? 2 : 1;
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
            var battery = state.Responses.LastOrDefault(report => report.StartsWith("5406", StringComparison.Ordinal));
            if (battery is { Length: 66 }) Console.WriteLine($"06[12]={battery.Substring(24, 2)}");
            Console.WriteLine($"Profile length={state.Profile.Length}, locks={state.Locks:X2}, mappings={state.Assignments.Count}, macros={state.MacroKeys.Count}");
            foreach (var a in state.Assignments) Console.WriteLine($"{Keys108.Name(a.Key)} {a.Hex}");
        }
    }
    return;
}

if (args.Length == 0) await Offline.RunAsync();
else
{
    Console.Error.WriteLine("Для автономной проверки укажите --keys, --key-list, --key-plan <клавиша> <копия> [F13–F24],");
    Console.Error.WriteLine("--super-a, --super-a-plan <копия>, --profile-name или --profile-name-plan <профиль> [копия].");
    Environment.ExitCode = 2;
}
