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
    private readonly Action<Preferences> save;
    internal KeyLighting InputSource { get; }
    private readonly Func<IReadOnlyList<HidDevice>> discover;
    private readonly Func<HidDevice, CancellationToken, Task<KeyboardState>> read;
    private readonly Func<HidDevice, CancellationToken, Task<BluetoothInfo>> readBluetooth;
    private Presentation ui;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(400) };
    private IReadOnlyList<HidDevice> devices = [];
    private HidDevice? device;
    private KeyboardState? state;
    private BluetoothInfo? bluetooth;
    private Exception? problem;
    private bool busy;
    private bool loading;
    private bool pending;
    private bool saveFailed;
    private readonly BackupHistory? history;

    private Backup? current;
    private Exception? backupError;
    private Exception? cacheError;
    private Backup? lastProfile;
    // Keep the cache out of live telemetry, backup comparisons and draft editing.
    private Backup? CachedProfile => bluetooth == null ? null : lastProfile;
    private KeyboardState? DisplayedProfile => state ?? CachedProfile?.State;

    public MainWindow() : this(Preferences.Load(), WindowsHid.Discover, WindowsHid.ReadAsync,
        new BackupHistory(Path.Combine(ManagerPaths.Data, "Backups")),
        profiles: new LocalProfiles(Path.Combine(ManagerPaths.Data, "Profiles")))
    {
        SetupBattery();
        SetupMaintenance();
    }

    internal MainWindow(Preferences preferences, Func<IReadOnlyList<HidDevice>> discover,
        Func<HidDevice, CancellationToken, Task<KeyboardState>> read, BackupHistory? history = null,
        Action<Preferences>? save = null, Func<HidDevice, CancellationToken, Task<BluetoothInfo>>? readBluetooth = null,
        LocalProfiles? profiles = null, SoftwareSession? actions = null)
    {
        this.discover = discover;
        this.read = read;
        this.readBluetooth = readBluetooth ?? BluetoothReader.ReadAsync;
        this.history = history;
        software = actions ?? new();
        actionStore = new(Path.Combine(profiles?.Folder ?? Path.Combine(ManagerPaths.Data, "Profiles"), "Unified.json"));
        usb = history == null ? null : new UsbSettings(history);

        this.save = save ?? (value => value.Save());
        settings = preferences;
        ui = new Presentation(settings.English);
        InitializeComponent();
        Keyboard.Source = KeyboardPreview.Image;
        InputSource = new KeyLighting(LayoutView);
        SetupPages();
        SetupActions();
        SetupTest();
        SetupLibrary(profiles != null);
        Backups.CanRestore = (source, selection) =>
        {
            if (!UsbReady || usb!.NeedsRecovery || suspended || resumePending) return false;
            try { return UsbSettings.PlanProfile(device!, state!, source, selection).Length > 0; }
            catch (InvalidDataException) { return false; }
        };
        Backups.RestoreSelected.Click += async (_, _) => await RestoreSelectionAsync();
        Backups.CreateButton.Click += async (_, _) => await LoadAsync(true, manual: true);
        LayoutView.Changed += RenderDraft;
        LayoutView.UsbMacro.Click += async (_, _) => await EditUsbMacroAsync();
        LayoutView.SaveKey.Click += async (_, _) => await ChangeUsbAsync(0);
        LayoutView.WinLock.Click += async (_, _) => await ChangeUsbAsync(1);
        LayoutView.TabLock.Click += async (_, _) => await ChangeUsbAsync(2);
        LayoutView.F4Lock.Click += async (_, _) => await ChangeUsbAsync(4);
        LayoutView.RestoreUsb.Click += async (_, _) => await ChangeUsbAsync(null);
        Closing += (_, e) =>
        {
            if (writing) e.Cancel = true;
            else if (!Exiting && settings.ToTray && tray != null)
            {
                e.Cancel = true;
                Hide();
            }
            else if (!ConfirmDraftExit()) { Exiting = false; e.Cancel = true; }
        };
        LayoutView.Fold.Click += (_, _) =>
        {
            settings = settings with { ExternalCollapsed = !settings.ExternalCollapsed };
            SavePreferences();
        };
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));
        ApplyTheme();
        Render();
        SourceInitialized += (_, _) => HwndSource.FromHwnd(new WindowInteropHelper(this).Handle).AddHook(OnWindowMessage);
        StateChanged += (_, _) => { UpdateCaption(); FitFrame(); };
        LocationChanged += (_, _) => FitFrame();
        SizeChanged += (_, _) => FitFrame();
        Activated += (_, _) => UpdateLighting();
        Deactivated += (_, _) => UpdateLighting();
        Loaded += async (_, _) => await LoadAsync(true);
        Closed += (_, _) => { maintenance?.Close(); ResetBindings(); debounce.Stop(); lifetime.Cancel(); StopActions(); InputSource.Disable(); };
        debounce.Tick += async (_, _) => { debounce.Stop(); await ReconnectAsync(); };
        InputBindings.Add(new KeyBinding(NavigationCommands.Refresh, Key.F5, ModifierKeys.None));
        CommandBindings.Add(new CommandBinding(NavigationCommands.Refresh, Refresh));
    }

    // A receiver can stay plugged in alongside a wired or Bluetooth keyboard.
    private bool MultipleKeyboards => device != null && devices.Count(d =>
        device.IsBluetooth ? d.IsBluetooth : d.CanRead && d.IsReceiver == device.IsReceiver) > 1;

    private void UpdateLighting()
    {
        bool ready = !suspended && !resumePending && !busy && !MultipleKeyboards && !lifetime.IsCancellationRequested && device != null &&
            (bluetooth != null || state != null);
        bool onTestPage = ready && Diagnostics.Visibility == Visibility.Visible;
        if (!onTestPage || IsActive) finishTest.Stop();
        else if (testing)
        {
            finishUntil = Environment.TickCount64 + (long)finishTest.Interval.TotalMilliseconds;
            finishTest.Start();
        }
        if (!onTestPage || !IsActive) testing = false;
        bool diagnosticsActive = testing || finishTest.IsEnabled;
        if (!diagnosticsActive) test.Pause();
        TestToggle.IsEnabled = ready;
        bool active = testing || ready && IsActive && LayoutView.Visibility == Visibility.Visible;
        bool background = ready && runActions && !editingActions && !diagnosticsActive;
        InputSource.Foreground = active;
        if (!active) LayoutView.ReleaseKeys();
        bool needsInput = active || background || diagnosticsActive;
        if (!needsInput) InputSource.Disable();
        bool available = needsInput && InputSource.Enable(new WindowInteropHelper(this).Handle, device!, background, diagnosticsActive);
        if (testing && !available) { testing = false; TestToggle.IsEnabled = false; }
        RenderTest();
        UpdateActions(background && available);
        LayoutView.PressedLabel.Opacity = available ? 1 : .65;
        LayoutView.PressedLabel.ToolTip = available
            ? T("Нажатия Retro 108 в активном окне", "Retro 108 keys in the active window")
            : T("Подсветка физических нажатий недоступна", "Physical key highlighting unavailable");
    }

    private nint OnWindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x0218) PowerChanged((int)wParam); // WM_POWERBROADCAST
        if (message == 0x00FF) InputSource.Receive(lParam); // WM_INPUT, foreground or explicit background registration
        // WM_DEVICECHANGE, DBT_DEVNODES_CHANGED. Coalesce multiple notifications from composite devices.
        if (message == 0x0219 && wParam == 7)
        {
            if (runActions) { StopActions(); InputSource.Disable(); }
            debounce.Stop();
            debounce.Start();
        }
        return 0;
    }

    private async void Refresh(object sender, RoutedEventArgs e) => await LoadAsync(true);

    private static bool StorageError(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException;

    internal async Task LoadAsync(bool force, bool manual = false)
    {
        if (suspended) return;
        if (polling != null) await polling.Task;
        if (loading) { pending = true; return; }
        if (lifetime.IsCancellationRequested) return;
        loading = true;
        IReadOnlyList<HidDevice> found = [];
        var token = lifetime.Token;
        string? saved = null;
        try
        {
            if (force) BeginReading();
            found = await Task.Run(discover, token);
            token.ThrowIfCancellationRequested();
            // Windows can remove the USB interfaces before reporting the new transport.
            if (!force && (state != null || bluetooth != null) && !found.Any(d => d.CanRead || d.IsBluetooth))
            {
                await Task.Delay(debounce.Interval, token);
                found = await Task.Run(discover, token);
                token.ThrowIfCancellationRequested();
            }
            if (!force && problem == null && devices.SequenceEqual(found)) { UpdateLighting(); return; }
            if (!force) BeginReading();
            var next = found.FirstOrDefault();
            KeyboardState? nextState = null;
            BluetoothInfo? nextBluetooth = null;
            Backup? snapshot = null;
            problem = null;
            backupError = null;
            cacheError = null;
            if (lastProfile == null && history != null)
            {
                try { lastProfile = await Task.Run(() => history.LatestProfileAsync(token), token); }
                catch (Exception ex) when (StorageError(ex)) { cacheError = ex; }
            }
            if (next?.IsBluetooth == true)
            {
                nextBluetooth = await Task.Run(() => readBluetooth(next, token), token);
                token.ThrowIfCancellationRequested();
            }
            else if (next?.CanRead == true)
            {
                nextState = await Task.Run(() => read(next, token), token);
                token.ThrowIfCancellationRequested();
                snapshot = Backup.Capture(next, nextState, DateTimeOffset.UtcNow, automatic: !manual);
                if (history != null)
                {
                    try { await Task.Run(() => history.CacheProfileAsync(snapshot, token), token); }
                    catch (Exception ex) when (StorageError(ex)) { cacheError = ex; }
                    try { saved = await Task.Run(() => history.AddAsync(snapshot, token), token); }
                    catch (Exception ex) when (StorageError(ex)) { backupError = ex; }
                }
            }
            state = nextState;
            bluetooth = nextBluetooth;
            current = snapshot;
            if (snapshot != null) lastProfile = snapshot;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or TimeoutException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException or ArgumentException)
        {
            state = null;
            bluetooth = null;
            current = null;
            backupError = cacheError = null;
            problem = ex;
        }
        finally
        {
            loading = false;
            busy = false;
            if (pending && !token.IsCancellationRequested) { pending = false; debounce.Start(); }
        }
        if (token.IsCancellationRequested) return;
        if (cacheError != null) Log("Profile cache failed", cacheError);
        if (backupError != null) Log("Backup failed", backupError);
        if (device != found.FirstOrDefault() || problem != null) test = new();
        devices = found;
        device = found.FirstOrDefault();
        Log(problem == null ? device == null ? "Disconnected" : "Connected" : "Read failed", problem);
        string? report = state?.Responses.LastOrDefault(r => r.Length == 66 && r.StartsWith("5406", StringComparison.Ordinal));
        RecordPower(bluetooth?.BatteryLevel ?? state?.BatteryEstimate, bluetooth?.Charge ?? ChargeState.Unknown,
            report == null ? null : Convert.ToByte(report.Substring(24, 2), 16));
        Render();
        if (history != null && Backups.Visibility == Visibility.Visible)
            await Backups.ReloadAsync(history, token, manual ? saved : null);

    }

    private void BeginReading()
    {
        busy = true;
        UpdateRefreshButton();
        Backups.SetContext(ui, current, busy);
        RefreshCard();
        LayoutView.BeginReading();
        UpdateLighting();
        Status.Text = T("Чтение устройства…", "Reading device…");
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
        ResetBindings();
        if (batteryLog != null) RefreshSwitcher();
        SavePreferences();
        if (SettingsPage.IsVisible) ShowSettings();
    }

    private void SavePreferences()
    {
        try { save(settings); saveFailed = false; }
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

        ColorPair("Ink", "#302D31", "#FFF5E3");
        ColorPair("Muted", "#69625D", "#C0B9AD");
        ColorPair("Page", "#F2EEE5", "#242225");
        ColorPair("Card", "#FFFCF6", "#312F31");
        ColorPair("Line", "#D8D0C2", "#50494B");
        ColorPair("Accent", "#B9392A", "#FF887A");
        ColorPair("OnAccent", "#FFF9ED", "#2A1917");
        ColorPair("Tint", "#F5DBD2", "#573331");
        ColorPair("Online", "#347356", "#74D7BA");
    }

    private string T(string ru, string en) => ui.T(ru, en);

    private void Render()
    {
        UpdateCaption();
        Backups.SetContext(ui, current, busy);
        RefreshCard();
        ServiceButton.ToolTip = T("Настройки", "Settings");
        LanguageButton.ToolTip = settings.English ? "Русский" : "English";
        ThemeButton.ToolTip = settings.Dark ? T("Светлая тема", "Light mode") : T("Тёмная тема", "Dark mode");
        System.Windows.Automation.AutomationProperties.SetName(ThemeButton, (string)ThemeButton.ToolTip);
        LanguageButton.Content = settings.English ? "Language · EN" : "Язык · RU";
        ThemeButton.Content = T("Тема · ", "Theme · ") + (settings.Dark ? T("Тёмная", "Dark") : T("Светлая", "Light"));
        UpdateRefreshButton();
        RenderDevice();
    }

    private void UpdateRefreshButton()
    {
        RefreshButton.IsEnabled = !busy;
        RefreshLabel.Text = busy ? T("Чтение…", "Reading…") : T("Обновить", "Refresh");
        RefreshButton.ToolTip = RefreshLabel.Text + " (F5)";
        System.Windows.Automation.AutomationProperties.SetName(RefreshButton, RefreshLabel.Text);
    }

    private void RenderDevice()
    {
        var profile = DisplayedProfile;
        var cached = CachedProfile;
        var home = profile ?? lastProfile?.State;
        CacheNote.Visibility = cached != null && (DevicePanel.Visibility == Visibility.Visible ||
            localName == null && LayoutView.Visibility == Visibility.Visible) ? Visibility.Visible : Visibility.Collapsed;
        CacheNote.Text = "";
        if (cached != null)
        {
            string source = cached.Device.Product == 0x520A ? T("Приёмник 2,4 ГГц", "2.4 GHz receiver") : "USB";
            string time = cached.CapturedAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss");
            CacheNote.Text = T($"Профиль из кеша · последняя Retro 108   ·   {source}   ·   Прочитан {time}",
                               $"Cached profile · last Retro 108   ·   {source}   ·   Read {time}");
            CacheNote.ToolTip = T("Чтобы обновить профиль, подключитесь по USB или через приёмник и нажмите F5.",
                                  "To update the profile, connect via USB or the receiver and press F5.");
        }
        ProfileLabel.Text = cached != null ? T("Профиль из кеша", "Cached profile") : T("Профиль в памяти", "Stored profile");
        LocksLabel.Text = T("Блокировки", "Locks");
        MacrosLabel.Text = T("Макросы", "Macros");
        MappingLabel.Text = T("Назначения", "Assignments");
        All.Content = T("Все назначения", "All mappings");
        Additional.Content = T("Доп. кнопки   10", "Extra buttons   10");
        KeyLabel.Text = T("Кнопка", "Key");
        ActionLabel.Text = T("Действие", "Action");
        CodeLabel.Text = T("Код HID", "HID code");

        bool ready = state != null;
        bool connected = ready || bluetooth != null;
        bool receiver = device is { CanRead: true, IsReceiver: true };
        Status.Foreground = (Brush)Resources[connected ? "Online" : "Muted"];
        Dot.Fill = Status.Foreground;
        Model.Text = receiver ? "Retro 108" : device?.Model ?? "8BitDo Retro 108";
        Status.Text = busy ? T("Чтение устройства…", "Reading device…") :
            receiver && problem != null ? T("Обнаружен приёмник 2,4 ГГц", "2.4 GHz receiver detected") :
            problem != null ? T("Ошибка чтения", "Read failed") :
            device == null ? T("Устройство не найдено", "No device found") :
            bluetooth != null ? T("Подключена по Bluetooth", "Connected via Bluetooth") :
            ready && receiver ? T("Подключена по 2,4 ГГц", "Connected via 2.4 GHz") :
            ready ? T("Подключена по USB", "Connected via USB") :
            T("Обнаружено устройство", "Device detected");
        Keyboard.Opacity = connected ? 1 : .45;
        Keyboard.Visibility = device is { Product: not 0x5209, IsBluetooth: false } && !receiver ? Visibility.Hidden : Visibility.Visible;

        Detail.Text = device == null ? T("Подключите Retro 108 по USB, Bluetooth или 2,4 ГГц", "Connect a Retro 108 via USB, Bluetooth or 2.4 GHz") :
            $"{device.Vendor:X4} : {device.Product:X4}   /   " +
            (device.IsBluetooth ? "Bluetooth LE" : receiver ? "HID 01   ·   008C / 0001" :
             device.CanRead ? "HID 02   ·   008C / 0001" : $"HID {device.UsagePage:X4} / {device.Usage:X4}");
        Revision.Text = receiver ? T("Ревизия адаптера   ", "Receiver revision   ") + device!.UsbRevision :
            device?.IsBluetooth == true ? T("Ревизия   ", "Revision   ") + device.UsbRevision :
            T("USB-ревизия   ", "USB revision   ") + (device?.IsUsb == true ? device.UsbRevision : "—");
        Firmware.Text = T("Прошивка   ", "Firmware   ") + (bluetooth?.Firmware ?? state?.Firmware ?? "—");
        Firmware.ToolTip = receiver ? T("Для версии прошивки клавиатуры подключите её по USB или Bluetooth.",
            "Connect via USB or Bluetooth to see the keyboard firmware version.") : null;
        RenderPower();
        Battery.ToolTip = device?.IsBluetooth == true ? null :
            T("Предварительная оценка. Шкала ещё не проверена при разном заряде.",
            "Preliminary estimate. The scale has not been verified at different charge levels.");
        Profile.Text = home == null ? "—" : string.IsNullOrWhiteSpace(home.Profile) ? T("Нет имени", "No name") : home.Profile;
        if (state == null && lastProfile != null)
            ProfileLabel.Text = T("Последнее чтение", "Last reading") + $" · {lastProfile.CapturedAt.LocalDateTime:g}";
        Profile.ToolTip = profile == null ? null : Profile.Text + "\n" +
            T("Состояние ♥ не передаётся. Проверьте индикатор на клавиатуре.",
              "The ♥ switch state is unavailable. Check the keyboard indicator.");
        Locks.Text = profile == null ? "—" : ui.Locks(profile.Locks);
        Macros.Text = profile == null ? "—" : profile.MacroKeys.Count == 0 ? T("Нет макросов", "No macros") :
            profile.MacroData != null ? string.Join(", ", profile.MacroData.Select(m => $"{Keys108.Name(m.Key)} · {m.Name} ({m.Count})")) :
            string.Join(", ", profile.MacroKeys.Select(Keys108.Name));
        string? warning = problem switch
        {
            TimeoutException or ReceiverOfflineException when receiver => T("Включите режим 2,4 ГГц, нажмите клавишу и обновите данные (F5).",
                "Switch to 2.4 GHz, press a key and refresh (F5)."),
            TimeoutException => T("Время ожидания истекло. Проверьте подключение и повторите чтение.",
                                  "Read timed out. Check the connection and try again."),
            InvalidDataException => T("Неполный или неожиданный ответ. Повторите чтение.",
                                      "Incomplete or unexpected response. Try again."),
            not null => T("Не удалось прочитать устройство. Проверьте подключение и повторите чтение.",
                          "Could not read the device. Check the connection and try again."),
            _ when device is { CanRead: false, IsBluetooth: false } => T("Для чтения настроек подключите Retro 108 кабелем USB.",
                                                    "Connect a Retro 108 by USB cable to read settings."),
            _ when MultipleKeyboards => T("Показана первая из подключённых Retro 108.",
                                                          "Showing the first connected Retro 108."),
            _ when state != null && ((!receiver && state.Firmware == null) || state.BatteryEstimate == null) ||
                bluetooth != null && (bluetooth.Firmware == null || bluetooth.BatteryLevel == null) =>
                T("Часть сведений об устройстве недоступна.", "Some device information is unavailable."),
            _ => null
        };
        if (saveFailed) warning += T(" Не удалось сохранить настройки окна.", " Window preferences could not be saved.");
        if (backupError != null)
            warning += T(" Копия не сохранена. Проверьте папку Backups и права на запись.",
                         " Backup failed. Check the Backups folder and write permissions.");
        if (cacheError != null && backupError == null)
            warning += bluetooth != null ? T(" Не удалось открыть кеш профиля.", " Could not open the profile cache.") :
                T(" Не удалось сохранить кеш профиля.", " Could not save the profile cache.");
        if (SetEditorContext())
            warning += T(" Черновик сброшен. Данные клавиатуры изменились или недоступны.",
                         " Draft cleared. Keyboard settings changed or are unavailable.");
        RenderNavigation();
        UpdateLighting();
        Alert.Text = warning;
        Alert.ToolTip = problem?.Message ?? backupError?.Message ?? cacheError?.Message;
        Alert.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
        Empty.Text = busy ? T("Чтение устройства…", "Reading device…") :
            bluetooth != null ? T("Для чтения профиля и макросов используйте USB или приёмник 2,4 ГГц.",
                                  "Use USB or the 2.4 GHz receiver to read the profile and macros.") :
            T("Нет данных", "No data");
        Empty.Visibility = EditorState != null ? Visibility.Collapsed : Visibility.Visible;
        All.IsEnabled = Additional.IsEnabled = EditorState != null;
        RenderRows();
    }

    private void Filter(object sender, RoutedEventArgs e)
    {
        if (EditorState == null) return;
        Scroller.ScrollToHome();
        RenderRows();
    }

    private void RenderRows() => Mappings.ItemsSource = EditorState is { } profile
        ? ui.Rows(profile, Additional.IsChecked == true).ToArray() : null;
}
