using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;

namespace BitDo.Manager;

internal partial class MaintenanceWindow : Window
{
    private static readonly Updates Source = new(new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 4194304 });
    private readonly CancellationTokenSource lifetime = new();
    private readonly MainWindow manager;
    private readonly ManagerLog log;
    private Preferences original;
    private AppRelease? latestRelease;
    private bool otherLogin;
    private readonly bool registered;
    private readonly string folder = Path.Combine(ManagerPaths.Data, "Firmware");

    private string T(string ru, string en) => original.English ? en : ru;

    internal MaintenanceWindow(MainWindow manager, Preferences settings, ManagerLog log)
    {
        this.manager = manager;
        this.log = log;
        original = settings;
        InitializeComponent();
        if (manager.IsLoaded) Owner = manager;
        foreach (var key in new[] { "Page", "Ink", "Card", "Line", "Accent", "OnAccent", "Tint", "Muted" })
            Resources[key] = manager.FindResource(key);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        LanguageChoice.ItemsSource = new[] { "Русский", "English" };
        LanguageChoice.SelectedIndex = settings.English ? 1 : 0;
        HiddenStart.IsChecked = settings.StartHidden;
        TrayClose.IsChecked = settings.ToTray;
        Localize(settings.Dark, settings.UseAppIcon ? 1 : 0, Math.Clamp(settings.LogLevel, 0, 2));
        LanguageChoice.SelectionChanged += (_, _) =>
        {
            if (LanguageChoice.SelectedIndex < 0 || original.English == (LanguageChoice.SelectedIndex == 1)) return;
            original = original with { English = LanguageChoice.SelectedIndex == 1 };
            manager.ChangeLanguage(original.English);
            Localize(ThemeChoice.SelectedIndex == 1, TrayIconMode.SelectedIndex, Level.SelectedIndex);
        };
        ThemeChoice.SelectionChanged += (_, _) =>
        {
            if (ThemeChoice.SelectedIndex < 0 || original.Dark == (ThemeChoice.SelectedIndex == 1)) return;
            original = original with { Dark = ThemeChoice.SelectedIndex == 1 };
            manager.ChangeTheme(original.Dark);
        };
        try
        {
            var command = LoginStart.Read();
            registered = string.Equals(command, LoginStart.Command, StringComparison.OrdinalIgnoreCase);
            Login.IsChecked = registered;
            otherLogin = command != null && !registered;
            if (otherLogin)
                Login.Content += T(" (заменить путь другой копии)", " (replace other copy's path)");
        }
        catch (Exception ex) when (RegistryError(ex))
        {
            Login.IsEnabled = false;
            Status.Text = T("Автозагрузка недоступна", "Startup unavailable");
        }
        if (log.Failed) Status.Text = T("Ошибка записи журнала", "Log write failed");
        Closed += (_, _) => lifetime.Cancel();
    }

    private void Localize(bool dark, int icon, int level)
    {
        InterfaceTitle.Text = T("Интерфейс", "Interface");
        LanguageLabel.Text = T("Язык", "Language");
        ThemeLabel.Text = T("Тема", "Theme");
        ThemeChoice.ItemsSource = T("Светлая|Тёмная", "Light|Dark").Split('|');
        ThemeChoice.SelectedIndex = dark ? 1 : 0;
        GeneralTab.Header = T("Общие", "General");
        UpdatesTab.Header = T("Обновления", "Updates");
        FirmwareTab.Header = T("Прошивки", "Firmware");
        LogTab.Header = T("Журнал", "Log");
        Title = T("Обслуживание", "Maintenance");
        StartupTitle.Text = T("Запуск и работа в фоне", "Startup and background");
        Login.Content = T("Запускать при входе в Windows", "Launch at Windows sign-in");
        HiddenStart.Content = T("Запускать в трее", "Start in tray");
        TrayClose.Content = T("При закрытии окна оставлять в трее", "Keep running in tray on close");
        TrayIconLabel.Text = T("Значок в трее", "Tray icon");
        TrayIconMode.ItemsSource = T("Заряд аккумулятора|Значок приложения", "Battery level|Application icon").Split('|');
        LogLabel.Text = T("Журнал", "Log");
        Level.ItemsSource = T("Выключен|Ошибки|Все события", "Off|Errors|All events").Split('|');
        OpenLog.Content = T("Открыть журнал", "Open log");
        AppVersion.Text = $"8BitDo Manager   {Updates.DisplayVersion}";
        CheckApp.Content = T("Проверить обновления", "Check for updates");
        OpenRelease.Content = T("Открыть выпуск на GitHub", "Open release on GitHub");
        FirmwareTitle.Text = T("Прошивки Retro 108", "Retro 108 firmware");
        CheckFirmware.Content = T("Загрузить каталог", "Fetch catalog");
        Comparison.Text = T("На устройстве  ", "Installed  ") + (manager.InstalledFirmware ?? "—");
        ArchiveResult.Text = T("Только скачивание. Клавиатура не прошивается.", "Downloads only. No flashing.");
        Download.Content = T("Скачать в архив", "Download to archive");
        OpenArchive.Content = T("Открыть папку", "Open folder");
        Confirm.Content = T("Сохранить", "Save");
        Dismiss.Content = T("Закрыть", "Close");
        TrayIconMode.SelectedIndex = icon;
        Level.SelectedIndex = level;
        if (otherLogin) Login.Content += T(" (заменить путь другой копии)", " (replace other copy's path)");
    }

    private static bool RegistryError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    private void Save(object sender, RoutedEventArgs e)
    {
        var next = original with { StartHidden = HiddenStart.IsChecked == true,
            ToTray = TrayClose.IsChecked == true, UseAppIcon = TrayIconMode.SelectedIndex == 1, LogLevel = Level.SelectedIndex };
        if (!manager.SaveMaintenance(next))
        {
            Status.Text = T("Не удалось сохранить настройки", "Could not save settings");
            return;
        }
        try
        {
            if (Login.IsEnabled && Login.IsChecked != registered) LoginStart.Set(Login.IsChecked == true);
        }
        catch (Exception ex) when (RegistryError(ex))
        {
            Status.Text = T("Настройки сохранены. Автозагрузка не изменена.", "Settings saved. Startup unchanged.");
            return;
        }
        log.Write(next.LogLevel, "Settings saved");
        if (Content == null) manager.ShowSettings();
        else DialogResult = true;
    }

    private async Task RunAsync(string operation, Func<CancellationToken, Task> work)
    {
        CheckApp.IsEnabled = CheckFirmware.IsEnabled = Download.IsEnabled = Confirm.IsEnabled = Versions.IsEnabled = false;
        Status.Text = T("Загрузка…", "Loading…");
        try
        {
            await work(lifetime.Token);
            Status.Text = "";
            log.Write(original.LogLevel, operation);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or
            OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or UnauthorizedAccessException)
        {
            if (lifetime.IsCancellationRequested) return;
            log.Write(original.LogLevel, operation, ex);
            Status.Text = ex switch
            {
                OperationCanceledException => T("Время ожидания истекло", "Request timed out"),
                HttpRequestException => T("Сервер недоступен", "Server unavailable"),
                IOException or UnauthorizedAccessException => T("Ошибка записи архива", "Archive write failed"),
                _ => T("Проверка данных не пройдена", "Data verification failed")
            };
        }
        finally
        {
            CheckApp.IsEnabled = CheckFirmware.IsEnabled = Confirm.IsEnabled = Versions.IsEnabled = true;
            Download.IsEnabled = Versions.SelectedItem != null;
        }
    }

    private async void CheckRelease(object sender, RoutedEventArgs e) => await RunAsync("Release check", async token =>
    {
        ReleaseResult.Text = "";
        OpenRelease.Visibility = Visibility.Collapsed;
        latestRelease = null;
        latestRelease = await Source.LatestAsync(token);
        var version = latestRelease?.Version;
        bool available = Updates.Available(version);
        ReleaseResult.Text = version == null ? T("Публичный выпуск недоступен", "Public release unavailable") :
            available ? T("Доступна версия ", "Update available  ") + version :
            T("Обновлений нет. Последний выпуск  ", "Up to date. Latest release  ") + version;
        if (available) OpenRelease.Visibility = Visibility.Visible;
    });

    private async void CheckCatalog(object sender, RoutedEventArgs e) => await RunAsync("Catalog", async token =>
    {
        var files = await Source.CatalogAsync(token);
        var installed = Updates.DeviceVersion(manager.InstalledFirmware);
        var latest = files[0].Version;
        Comparison.Text = T("На устройстве  ", "Installed  ") + (installed?.ToString() ?? "—") +
            (installed == null ? T("   ·   В каталоге  ", "   ·   Latest  ") :
            latest > installed ? T("   ·   Доступна  ", "   ·   Update available  ") :
            T("   ·   Обновлений нет. В каталоге  ", "   ·   Up to date. Latest  ")) + latest;
        Versions.ItemsSource = files;
        Versions.SelectedIndex = 0;
    });

    private void SelectVersion(object sender, EventArgs e)
    {
        var file = Versions.SelectedItem as FirmwareFile;
        Notes.Text = file?.Notes ?? "";
        Download.IsEnabled = file != null;
        ArchiveResult.Text = "";
    }

    private async void Archive(object sender, RoutedEventArgs e)
    {
        if (Versions.SelectedItem is not FirmwareFile file) return;
        ArchiveResult.Text = "";
        await RunAsync("Archive", async token =>
        {
            var result = await Source.ArchiveAsync(file, folder, token);
            ArchiveResult.Text = (result.Mismatch ?
                T("MD5 каталога отличается. SHA-256 совпал с сохранённой суммой. ", "Catalog MD5 differs. Known SHA-256 matched. ") : "") +
                T("В архиве  ", "Archived  ") + Path.GetFileName(result.Path);
        });
    }

    private void ShowRelease(object sender, RoutedEventArgs e)
    {
        if (latestRelease != null) Open(latestRelease.Page);
    }
    private void ShowFolder(object sender, RoutedEventArgs e) => Open(folder, true);
    private void ShowLog(object sender, RoutedEventArgs e)
    {
        if (File.Exists(log.FileName)) Open(log.FileName);
        else Status.Text = T("Журнал пока пуст", "No log entries yet");
    }

    private void Open(string path, bool directory = false)
    {
        try
        {
            if (directory) Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Status.Text = T("Не удалось открыть", "Could not open");
        }
    }
}
