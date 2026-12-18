#if SUPER_A_USB_PROBE
using BitDo.Devices;
using System.ComponentModel;

internal static class SuperAConsole
{
    internal static async Task<int> RunAsync(bool recover)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            Console.Error.WriteLine("Для проверки нужна интерактивная консоль.");
            return 2;
        }
        var history = new BackupHistory(Path.Combine("Backups", "SuperA"));
        Console.WriteLine($"Папка пробы — {history.Folder}");
        bool? pressed = null;
        bool Confirm(string question)
        {
            string answer = recover ? "RESTORE" : "SUPER A F13";
            Console.WriteLine(question);
            Console.WriteLine($"Для подтверждения введите {answer}. Enter без текста отменит операцию.");
            return Console.ReadLine() == answer;
        }
        void CheckButton()
        {
            Console.WriteLine("Профиль с F13 проверен. Включите Profile и нажмите Super A. Esc пропустит проверку.");
            Console.WriteLine("После F13 или Esc начнётся возврат исходного назначения.");
            ConsoleKey key;
            do { key = Console.ReadKey(intercept: true).Key; } while (key is not (ConsoleKey.F13 or ConsoleKey.Escape));
            pressed = key == ConsoleKey.F13;
            Console.WriteLine(pressed.Value ? "Консоль получила F13." : "Нажатие F13 не проверено.");
        }
        try
        {
            var device = SuperAProbe.Select(WindowsHid.Discover());
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            var probe = new SuperAProbe(device, WindowsHid.Discover, stream, history);
            var result = await probe.RunAsync(recover, Confirm, CheckButton);
            Console.WriteLine(result switch
            {
                TrialResult.Restored => "Повторное чтение подтвердило исходный профиль.",
                TrialResult.NotApplied => "При чтении обнаружен исходный профиль. Повторной записи нет.",
                TrialResult.NoChange => "На Super A уже назначена F13. Изменений нет.",
                _ => "Проба не начата. Проверьте согласие и исходные настройки."
            });
            return result == TrialResult.Restored && (recover || pressed == true) ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or
            UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            if (File.Exists(Path.Combine(history.Folder, "SuperA.pending")))
                Console.Error.WriteLine("Проба не завершена. Сохраните папку пробы и проверьте состояние через --super-a-restore.");
            return 1;
        }
    }
}
#endif
