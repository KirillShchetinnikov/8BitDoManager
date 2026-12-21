#if PROFILE_NAME_USB_PROBE
using BitDo.Devices;
using System.ComponentModel;

internal static class ProfileNameConsole
{
    internal static async Task<int> RunAsync(string path, bool verifyOnly)
    {
        if (!verifyOnly && (Console.IsInputRedirected || Console.IsOutputRedirected))
        {
            Console.Error.WriteLine("Для подтверждения имени нужна интерактивная консоль.");
            return 2;
        }
        var history = new BackupHistory(Path.Combine("Backups", "ProfileName"));
        ProfileNameProbe? probe = null;
        bool Confirm(LocalProfile profile)
        {
            Console.WriteLine($"Проводная Retro 108 · исходное имя пустое · новое имя «{profile.Name}»");
            Console.WriteLine($"Назначений {profile.Settings.Assignments.Count} · блокировки {profile.Settings.Locks:X2}");
            Console.WriteLine("Имя останется в клавиатуре. Автоматического возврата нет. Очистка может сбросить настройки.");
            Console.WriteLine("Кнопка Profile и назначение F13 проверяются отдельно.");
            string answer = "NAME " + profile.Name;
            Console.WriteLine($"Для записи только имени введите {answer}. Enter без текста отменит операцию.");
            return Console.ReadLine() == answer;
        }

        try
        {
            string file = Path.GetFullPath(path);
            _ = await LocalProfiles.OpenFileAsync(file);
            var device = SuperAProbe.Select(WindowsHid.Discover());
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            probe = new(device, WindowsHid.Discover, stream, history);
            var result = await probe.RunAsync(file, verifyOnly ? null : Confirm);
            Console.WriteLine(result switch
            {
                ProfileNameProbe.Result.Matches => "При чтении имя и настройки совпали. Записи не было.",
                ProfileNameProbe.Result.Unchanged => "Настройки совпали, имя пустое. Записи не было.",
                ProfileNameProbe.Result.Applied => "Повторное чтение подтвердило новое имя и все исходные настройки.",
                _ => "Запись отменена."
            });
            return result is ProfileNameProbe.Result.Applied or ProfileNameProbe.Result.Matches ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or UnauthorizedAccessException
            or InvalidOperationException or Win32Exception or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(ex.Message);
            if (probe?.Checkpoint != null)
                Console.Error.WriteLine("Сохраните копии. Проверьте результат через --profile-name-verify. Не очищайте имя.");
            return 1;
        }
        finally
        {
            if (probe?.Checkpoint != null) Console.WriteLine($"Исходная копия — {probe.Checkpoint}");
        }
    }
}
#endif
