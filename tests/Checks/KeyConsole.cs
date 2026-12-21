#if SUPER_A_USB_PROBE || KEY_USB_PROBE
using BitDo.Devices;
using System.ComponentModel;

internal static class KeyConsole
{
    internal static async Task<int> RunAsync(bool recover, KeyProtocol? target = null, string? verifyPath = null)
    {
        if (verifyPath == null && (Console.IsInputRedirected || Console.IsOutputRedirected))
        {
            Console.Error.WriteLine("Для проверки нужна интерактивная консоль.");
            return 2;
        }
        var history = new BackupHistory(Path.Combine("Backups", "SuperA"));
        var mapping = target ?? KeyProtocol.SuperA;
        string pair = $"0x{mapping.Key:X2} {mapping.Shortcut}";
        Console.WriteLine($"Папка пробы — {history.Folder}");
        bool? pressed = null;
        bool Confirm(string question)
        {
            string answer = target == null ? (recover ? "RESTORE" : "SUPER A F13") :
                (recover ? "RESTORE " : "KEY ") + pair;
            Console.WriteLine("Если индикатор Profile горит, погасите его кнопкой ♥ перед подтверждением.");
            Console.WriteLine(question);
            Console.WriteLine($"Для подтверждения введите {answer}. Enter без текста отменит операцию.");
            return Console.ReadLine() == answer;
        }
        void CheckButton()
        {
            Console.WriteLine($"Назначение {mapping.Shortcut} проверено. Включите Profile кнопкой ♥ и нажмите {mapping.Name}.");
            Console.WriteLine("Чтобы пропустить проверку, выключите Profile и нажмите Esc.");
            var expected = ConsoleKey.F13 + (mapping.Function - 13);
            ConsoleKey key;
            do { key = Console.ReadKey(intercept: true).Key; } while (key != expected && key != ConsoleKey.Escape);
            pressed = key == expected;
            Console.WriteLine(pressed.Value ? $"Консоль получила {expected}." : $"Нажатие {expected} не проверено.");
            Console.WriteLine("Погасите индикатор Profile кнопкой ♥. При погашенном индикаторе нажмите Enter для возврата.");
            while (Console.ReadKey(intercept: true).Key != ConsoleKey.Enter) { }
        }
        try
        {
            var device = KeyProbe.Select(WindowsHid.Discover());
            using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
            var probe = new KeyProbe(device, WindowsHid.Discover, stream, history, target);
            if (verifyPath != null)
            {
                await probe.VerifyAsync(verifyPath);
                Console.WriteLine($"Профиль и назначение {mapping.Name} совпадают с исходной копией. Записи не было.");
                return 0;
            }
            var result = await probe.RunAsync(recover, Confirm, CheckButton);
            if (probe.CompletedCopy != null) Console.WriteLine($"Исходная копия — {probe.CompletedCopy}");
            Console.WriteLine(result switch
            {
                TrialResult.Restored => "Повторное чтение подтвердило исходный профиль.",
                TrialResult.NotApplied => "При чтении обнаружен исходный профиль. Повторной записи нет.",
                TrialResult.NoChange => $"На {mapping.Name} уже назначена {mapping.Shortcut}. Изменений нет.",
                _ => "Проба не начата. Проверьте согласие и исходные настройки."
            });
            return result == TrialResult.Restored && (recover || pressed == true) ? 0 : 1;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException or
            UnauthorizedAccessException or InvalidOperationException or Win32Exception or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            if (File.Exists(Path.Combine(history.Folder, "SuperA.pending")))
                Console.Error.WriteLine("Сохраните папку пробы. Для восстановления укажите исходную пару из SuperA.pending.");
            return 1;
        }
    }
}
#endif
