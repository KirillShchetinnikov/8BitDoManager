using BitDo.Devices;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace BitDo.Manager;

public partial class MainWindow : Window
{
    private Preferences settings;
    private readonly Func<IReadOnlyList<HidDevice>> discover;
    private readonly Func<HidDevice, CancellationToken, Task<KeyboardState>> read;
    private Presentation ui;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private IReadOnlyList<HidDevice> devices = [];
    private HidDevice? device;
    private KeyboardState? state;
    private Exception? problem;
    private bool busy;
    private bool pending;
    private bool saveFailed;

    public MainWindow() : this(Preferences.Load(), WindowsHid.Discover, WindowsHid.ReadAsync) { }

    internal MainWindow(Preferences preferences, Func<IReadOnlyList<HidDevice>> discover,
        Func<HidDevice, CancellationToken, Task<KeyboardState>> read)
    {
        this.discover = discover;
        this.read = read;
        settings = preferences;
        ui = new Presentation(settings.English);
        InitializeComponent();
        ApplyTheme();
        Render();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnDeviceChange);
        Loaded += async (_, _) => await LoadAsync(true);
        Closed += (_, _) => { debounce.Stop(); lifetime.Cancel(); };
        debounce.Tick += async (_, _) => { debounce.Stop(); await LoadAsync(false); };
        InputBindings.Add(new KeyBinding(NavigationCommands.Refresh, Key.F5, ModifierKeys.None));
        CommandBindings.Add(new CommandBinding(NavigationCommands.Refresh, Refresh));
    }

    private nint OnDeviceChange(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // WM_DEVICECHANGE, DBT_DEVNODES_CHANGED. Coalesce multiple notifications from composite devices.
        if (message == 0x0219 && wParam == 7)
        {
            debounce.Stop();
            debounce.Start();
        }
        return 0;
    }

    private async void Refresh(object sender, RoutedEventArgs e) => await LoadAsync(true);

    internal async Task LoadAsync(bool force)
    {
        if (busy) { pending = true; return; }
        if (lifetime.IsCancellationRequested) return;
        busy = true;
        var token = lifetime.Token;
        try
        {
            if (force)
            {
                problem = null;
                state = null;
                Render();
            }
            var found = await Task.Run(discover, token);
            token.ThrowIfCancellationRequested();
            if (!force && problem == null && devices.SequenceEqual(found)) return;
            devices = found;
            device = found.FirstOrDefault();
            state = null;
            problem = null;
            Render();
            if (device?.CanRead == true)
                state = await Task.Run(() => read(device, token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException or ArgumentException)
        {
            state = null;
            problem = ex;
        }
        finally
        {
            busy = false;
            if (!token.IsCancellationRequested)
            {
                Render();
                if (pending) { pending = false; debounce.Start(); }
            }
        }
    }

    private void ChangeTheme(object sender, RoutedEventArgs e)
    {
        settings = settings with { Dark = !settings.Dark };
        ApplyTheme();
        SavePreferences();
    }

    private void ChangeLanguage(object sender, RoutedEventArgs e)
    {
        settings = settings with { English = !settings.English };
        ui = new Presentation(settings.English);
        SavePreferences();
    }

    private void SavePreferences()
    {
        try { settings.Save(); saveFailed = false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { saveFailed = true; }
        Render();
    }

    private void ApplyTheme()
    {
        void ColorPair(string name, string light, string dark)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(settings.Dark ? dark : light));
            brush.Freeze();
            Resources[name] = brush;
        }

        ColorPair("Ink", "#2A2726", "#F2F5FB");
        ColorPair("Muted", "#68635C", "#A4B3C9");
        ColorPair("Page", "#F5F2EB", "#131920");
        ColorPair("Card", "#FFFDF9", "#1D2530");
        ColorPair("Line", "#E1DACE", "#374253");
        ColorPair("Accent", "#AB3527", "#80DECA");
        ColorPair("OnAccent", "#FFFFFF", "#131920");
        ColorPair("Tint", "#FAE6DB", "#283E42");
        ColorPair("Online", "#206648", "#80DECA");
        KeyboardPreview.Draw(Keyboard, settings.Dark);
    }

    private string T(string ru, string en) => ui.T(ru, en);

    private void Render()
    {
        ReadOnlyLabel.Text = T("Только чтение", "Read only");
        LanguageButton.Content = settings.English ? "RU" : "EN";
        LanguageButton.ToolTip = settings.English ? "Русский" : "English";
        ThemeButton.Content = settings.Dark ? "\uE706" : "\uE708";
        ThemeButton.ToolTip = settings.Dark ? T("Светлая тема", "Light mode") : T("Тёмная тема", "Dark mode");
        System.Windows.Automation.AutomationProperties.SetName(ThemeButton, (string)ThemeButton.ToolTip);
        RefreshButton.IsEnabled = !busy;
        RefreshLabel.Text = busy ? T("Чтение…", "Reading…") : T("Обновить", "Refresh");
        RefreshButton.ToolTip = "F5";
        ProfileLabel.Text = T("Профиль в памяти", "Stored profile");
        LocksLabel.Text = T("Блокировки", "Locks");
        MacrosLabel.Text = T("Макросы", "Macros");
        MappingLabel.Text = T("Назначения", "Assignments");
        All.Content = T("Все назначения", "All mappings");
        Additional.Content = T("Доп. кнопки   10", "Extra buttons   10");
        KeyLabel.Text = T("Кнопка", "Key");
        ActionLabel.Text = T("Действие", "Action");
        CodeLabel.Text = T("Код HID", "HID code");

        bool ready = state != null;
        Status.Foreground = (Brush)Resources[ready ? "Online" : "Muted"];
        Dot.Fill = Status.Foreground;
        Model.Text = device?.Model ?? "8BitDo";
        Status.Text = busy ? T("Чтение устройства…", "Reading device…") :
            problem != null ? T("Ошибка чтения", "Read failed") :
            device == null ? T("Устройство не найдено", "No device found") :
            ready ? T("Подключена по USB", "Connected via USB") :
            T("Обнаружено устройство", "Device detected");
        Keyboard.Opacity = ready ? 1 : .45;
        Keyboard.Visibility = device is { Product: not 0x5209 } ? Visibility.Hidden : Visibility.Visible;

        Detail.Text = device == null ? T("Подключите Retro 108 по USB", "Connect a Retro 108 via USB") :
            $"{device.Vendor:X4} : {device.Product:X4}   /   " +
            (device.CanRead ? "HID 02   ·   008C / 0001" : $"HID {device.UsagePage:X4} / {device.Usage:X4}");
        Revision.Text = T("USB-ревизия   ", "USB revision   ") + (device?.IsUsb == true ? device.UsbRevision : "—");
        Firmware.Text = T("Прошивка   ", "Firmware   ") + (state?.Firmware ?? "—");
        Battery.Text = T("Заряд   ", "Battery   ") + (state?.BatteryEstimate is byte b ? $"≈ {b}%" : "—");
        Battery.ToolTip = T("Предварительная оценка. Шкала ещё не проверена при разном заряде.",
            "Preliminary estimate. The scale has not been verified at different charge levels.");
        Profile.Text = state == null ? "—" : string.IsNullOrWhiteSpace(state.Profile) ? T("Нет имени", "No name") : state.Profile;
        Profile.ToolTip = Profile.Text;
        Locks.Text = state == null ? "—" : ui.Locks(state.Locks);
        Macros.Text = state == null ? "—" : state.MacroKeys.Count == 0 ? T("Нет макросов", "No macros") :
            string.Join(", ", state.MacroKeys.Select(Keys108.Name));
        string? warning = problem switch
        {
            TimeoutException => T("Время ожидания истекло. Проверьте подключение и повторите чтение.",
                                  "Read timed out. Check the connection and try again."),
            InvalidDataException => T("Неполный или неожиданный ответ. Повторите чтение.",
                                      "Incomplete or unexpected response. Try again."),
            not null => T("Не удалось прочитать устройство. Проверьте подключение и повторите чтение.",
                          "Could not read the device. Check the connection and try again."),
            _ when device is { CanRead: false } => T("Чтение доступно только для Retro 108 по USB.",
                                                    "Only Retro 108 over USB supports reading."),
            _ when devices.Count(d => d.CanRead) > 1 => T("Показана первая из подключённых Retro 108.",
                                                          "Showing the first connected Retro 108."),
            _ when state != null && (state.Firmware == null || state.BatteryEstimate == null) =>
                T("Часть сведений об устройстве недоступна.", "Some device information is unavailable."),
            _ => null
        };
        if (saveFailed) warning += T(" Не удалось сохранить настройки окна.", " Window preferences could not be saved.");
        Alert.Text = warning;
        Alert.ToolTip = problem?.Message;
        Alert.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = busy ? T("Читаем настройки…", "Reading settings…") : T("Нет данных", "No data");
        Empty.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        All.IsEnabled = Additional.IsEnabled = ready;
        RenderRows();
    }

    private void Filter(object sender, RoutedEventArgs e)
    {
        if (state == null) return;
        Scroller.ScrollToHome();
        RenderRows();
    }

    private void RenderRows() => Mappings.ItemsSource = state == null ? null :
        ui.Rows(state, Additional.IsChecked == true).ToArray();
}
