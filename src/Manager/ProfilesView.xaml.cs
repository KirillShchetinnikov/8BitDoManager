using BitDo.Devices;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BitDo.Manager;

public partial class ProfilesView : UserControl
{
    private sealed record Item(ProfileEntry Entry, string Title, string Subtitle);
    private sealed record Source(string Label, Backup Snapshot, HistoryEntry? File);
    private Presentation ui = new(false);
    private Backup? live;
    private LocalProfiles? store;
    private CancellationToken lifetime;
    private IReadOnlyList<ProfileEntry> entries = [];
    private IReadOnlyList<HistoryEntry> backups = [];
    private HistoryEntry? external;
    private int generation;
    private bool loading, reading, saving, binding, multiple;

    private string T(string ru, string en) => ui.T(ru, en);
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
    internal ProfileEntry? Selected => (Saved.SelectedItem as Item)?.Entry;
    private Source? SelectedSource => Sources.SelectedItem as Source;

    public ProfilesView() => InitializeComponent();

    internal void SetContext(Presentation presentation, Backup? current, bool busy, bool multipleKeyboards)
    {
        bool languageChanged = ui != presentation;
        bool changed = current != live;
        reading = busy;
        multiple = multipleKeyboards;
        ui = presentation;
        live = current;
        Title.Text = T("Профили", "Profiles");
        LocalNote.Text = T("Локальные профили · USB по подтверждению", "Local profiles · USB with confirmation");
        ApplyUsb.Content = T("Применить по USB…", "Apply via USB…");
        ImportFile.Content = T("Импорт профиля…", "Import profile…");
        OtherName.ToolTip = T("Новое имя для копии или переименования", "New name for copy or rename");
        CopyFile.Content = T("Копировать", "Copy");
        RenameFile.Content = T("Переименовать", "Rename");
        ExportFile.Content = T("Экспорт…", "Export…");
        NewButton.Content = T("＋  Новый профиль", "＋  New profile");
        SavedLabel.Text = T("Сохранённые", "Saved profiles");
        EmptyList.Text = T("Здесь появятся созданные профили.", "Your saved profiles will appear here.");
        SourceLabel.Text = T("Взять настройки из", "Copy settings from");
        NameLabel.Text = T("Имя профиля", "Profile name");
        CreateButton.Content = T("Создать", "Create");
        if (languageChanged)
        {
            Message("");
            BindProfiles(Selected?.Path);
        }
        if (languageChanged || changed) BindSources();
        Render();
    }

    private void Message(string text, string color = "Muted")
    {
        Feedback.Text = text;
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, color);
        Feedback.Visibility = Show(text.Length > 0);
    }

    private static bool FileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException;

    internal async Task ReloadAsync(LocalProfiles profiles, BackupHistory history, HistoryEntry? opened,
        CancellationToken token)
    {
        if (saving) return;
        int request = ++generation;
        loading = true;
        store = profiles;
        lifetime = token;
        Message(T("Загружаем профили…", "Loading profiles…"));
        UpdateActions();
        try
        {
            var files = await Task.Run(() => profiles.ListAsync(token), token);
            if (request != generation) return;
            entries = files;
            BindProfiles(Selected?.Path);
            external = opened;
            backups = [];
            Message("");
            try
            {
                var copies = await Task.Run(() => history.ListAsync(token), token);
                if (request != generation) return;
                backups = copies.Where(e => e.Copy != null).ToArray();
            }
            catch (Exception ex) when (FileError(ex))
            {
                if (request == generation) Message(T("История копий недоступна.", "Backup history unavailable."), "Accent");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (FileError(ex))
        {
            if (request != generation) return;
            entries = [];
            BindProfiles(null);
            store = null;
            Message(T("Не удалось открыть папку Profiles. Проверьте права доступа.",
                      "Cannot read the Profiles folder. Check access permissions."), "Accent");
        }
        finally
        {
            if (request == generation && !token.IsCancellationRequested)
            {
                loading = false;
                BindSources();
                Render();
            }
        }
    }

    private void BindProfiles(string? path)
    {
        binding = true;
        var items = entries.Select(e => e.Profile is { } p
            ? new Item(e, p.Name, p.CreatedAt.LocalDateTime.ToString("dd.MM.yyyy   HH:mm:ss"))
            : new Item(e, T("Ошибка чтения", "Read error"), Path.GetFileName(e.Path))).ToArray();
        Saved.ItemsSource = items;
        Saved.SelectedItem = items.FirstOrDefault(e => e.Entry.Path == path);
        EmptyList.Visibility = Show(items.Length == 0);
        if (Saved.SelectedItem != null) Saved.ScrollIntoView(Saved.SelectedItem);
        binding = false;
    }

    private string Transport(Backup copy) => copy.Device.Product == 0x520A ? T("2,4 ГГц", "2.4 GHz") : "USB";
    private string OriginalName(Backup copy) => string.IsNullOrWhiteSpace(copy.State.Profile)
        ? T("Без имени", "Unnamed") : copy.State.Profile;

    private void BindSources()
    {
        var previous = SelectedSource;
        var sources = new List<Source>();
        void Add(string kind, Backup copy, HistoryEntry? file)
        {
            string label = $"{kind} · {Transport(copy)} · {copy.CapturedAt.LocalDateTime:dd.MM.yyyy HH:mm:ss} · {OriginalName(copy)}";
            sources.Add(new(label, copy, file));
        }
        if (live != null) Add(T("Последнее чтение", "Last reading"), live, null);
        if (external?.Copy is { } opened) Add(T("Из файла", "External file"), opened, external);
        foreach (var entry in backups) Add(T("Копия", "Backup"), entry.Copy!, entry);

        binding = true;
        Sources.ItemsSource = sources;
        // Never silently substitute a different reading or another file while entering a name.
        var selected = sources.FirstOrDefault(s => s.File?.Path == previous?.File?.Path);
        if (previous != null && selected != null &&
            (previous.Snapshot.Device != selected.Snapshot.Device ||
             previous.Snapshot.State.Firmware != selected.Snapshot.State.Firmware ||
             new BackupComparison(previous.Snapshot, selected.Snapshot).Changes.Count != 0))
            selected = null;
        if (previous == null && ProfileName.Text.Length > 0) selected = null;
        Sources.SelectedItem = selected;
        binding = false;
    }

    private void NewProfile(object sender, RoutedEventArgs e)
    {
        Saved.SelectedIndex = -1;
        Message("");
        Details.ScrollToTop();
        ProfileName.Focus();
    }

    private void SelectProfile(object sender, SelectionChangedEventArgs e)
    {
        if (binding) return;
        Message("");
        Details.ScrollToTop();
        Render();
    }

    private void SelectSource(object sender, SelectionChangedEventArgs e)
    {
        if (binding) return;
        Message("");
        Render();
    }

    private void EditName(object sender, TextChangedEventArgs e)
    {
        if (!saving && !loading) Message("");
        UpdateActions();
    }

    private void UpdateActions()
    {
        string? name = LocalProfile.ValidName(ProfileName.Text);
        bool duplicate = name != null && entries.Any(e => string.Equals(e.Profile?.Name, name, StringComparison.OrdinalIgnoreCase));
        bool invalid = ProfileName.Text.Length > 0 && name == null;
        NameHint.Text = duplicate ? T("Такое имя уже занято.", "This name is already in use.") :
            invalid ? T("Введите непустое имя до 30 символов без неподдерживаемых знаков.",
                        "Enter a non-empty name of up to 30 supported characters.") :
            T("До 30 символов. Изменения из черновика не включаются.",
              "Up to 30 characters. Draft changes are excluded.");
        NameHint.SetResourceReference(TextBlock.ForegroundProperty, invalid || duplicate ? "Accent" : "Muted");
        ApplyUsb.IsEnabled = live != null && !multiple && live.Device.Product == 0x5209;
        FileTools.Visibility = Show(Selected?.Profile != null);
        ImportFile.IsEnabled = FileTools.IsEnabled = store != null && !saving && !loading && !reading;
        NewButton.IsEnabled = Saved.IsEnabled = !saving && !loading;
        Sources.IsEnabled = !loading && !saving && !reading && Sources.Items.Count > 0;
        ProfileName.IsEnabled = !saving;
        CreateButton.IsEnabled = store != null && Selected == null && Sources.IsEnabled && SelectedSource != null &&
            name != null && !duplicate;
    }

    private void Render()
    {
        var selected = Selected;
        var copy = selected == null ? SelectedSource?.Snapshot : selected.Profile?.Source;
        Heading.Text = selected == null ? T("Новый профиль", "New profile") :
            selected.Profile?.Name ?? T("Ошибка чтения", "Read error");
        Editor.Visibility = Show(selected == null);
        Contents.Visibility = Show(copy != null);
        NoSource.Visibility = Show(copy == null);
        NoSource.Text = selected != null ? T("Файл повреждён или недоступен.", "File unavailable or corrupt.") :
            Sources.Items.Count == 0 ? T("Прочитайте настройки по USB или через приёмник либо откройте файл в разделе «Копии».",
                "Read settings via USB or the receiver, or open a file under Backups.") :
            T("Выберите источник настроек.", "Select a source for the settings.");
        UpdateActions();
        RenderNameCheck(selected?.Profile);
        if (copy == null) { Mappings.ItemsSource = null; return; }
        var state = copy.State;
        Origin.Text = T("Исходный профиль · ", "Original profile · ") + OriginalName(copy);
        SourceInfo.Text = $"Retro 108 · {Transport(copy)} · {state.Firmware ?? "—"} · {copy.CapturedAt.LocalDateTime:dd.MM.yyyy HH:mm:ss}";
        Locks.Text = T("Блокировки · ", "Locks · ") + ui.Locks(state.Locks);
        Macros.Text = T("Клавиши макросов · ", "Macro keys · ") + (state.MacroKeys.Count == 0 ?
            T("Нет", "None") : string.Join(", ", state.MacroKeys.Select(Keys108.Name)));
        Warning.Visibility = Show(state.MacroKeys.Count > 0 && state.MacroData == null);
        Warning.Text = T("Названия и шаги макросов не прочитаны.", "Macro names and steps were not read.");
        MappingsLabel.Text = T($"Назначения · {state.Assignments.Count}", $"Mappings · {state.Assignments.Count}");
        Mappings.ItemsSource = ui.Rows(state, false).Where(row => state.MacroKeys.Contains(row.Id) ||
            state.Assignments.Any(a => a.Key == row.Id)).ToList();
    }

    private void RenderNameCheck(LocalProfile? profile)
    {
        NameCheck.Visibility = Show(profile != null);
        if (profile == null) return;
        CheckHeading.Text = T("Сверка с клавиатурой по USB", "USB keyboard comparison");
        var status = reading || multiple ? ProfileNameStatus.NoReading : ProfileNamePlan.Compare(profile, live);
        NameCheck.SetResourceReference(Border.BorderBrushProperty, status switch
        {
            ProfileNameStatus.Matches or ProfileNameStatus.Ready => "Online",
            ProfileNameStatus.NoReading or ProfileNameStatus.WiredOnly => "Muted",
            _ => "Accent"
        });
        CheckDetail.Text = reading ? T("Читаем настройки…", "Reading settings…") :
            multiple ? T("Для сверки оставьте одну Retro 108, подключённую по USB.",
                         "For comparison, connect a single Retro 108 via USB.") : status switch
        {
            ProfileNameStatus.Ready => T($"Назначения и блокировки совпадают. Отличается только имя — без имени → «{profile.Name}».",
                                         $"Mappings and locks match. Only the name differs — unnamed → “{profile.Name}”."),
            ProfileNameStatus.Matches => T("Имя и настройки совпадают. Состояние кнопки Profile неизвестно.",
                                           "Name and settings match. The Profile button state is unknown."),
            ProfileNameStatus.NoReading => T("Подключите Retro 108 по USB и нажмите F5, чтобы сверить настройки.",
                                             "Connect the Retro 108 via USB and press F5 to compare settings."),
            ProfileNameStatus.WiredOnly => T("Для сверки нужны профиль из проводной копии и чтение по USB.",
                                             "Comparison requires a profile from a wired capture and a USB reading."),
            ProfileNameStatus.UnsupportedVersion => T("Для сверки нужны USB-ревизия 0114 и прошивка 1.1.5r.",
                                                       "Comparison requires USB revision 0114 and firmware 1.1.5r."),
            ProfileNameStatus.Macros => T("Для макросов используйте «Макросы USB» на вкладке «Клавиатура».",
                                          "Use USB macros on the Keyboard tab for macros."),
            ProfileNameStatus.UnknownSettings => T("Обнаружены неизвестные назначения или блокировки.",
                                                   "Unknown mapping or lock data detected."),
            ProfileNameStatus.SettingsChanged => T("Назначения или блокировки отличаются от сохранённых. Проверьте раздел «Копии».",
                                                   "Mappings or locks differ from the saved settings. Check Backups."),
            ProfileNameStatus.AlreadyNamed => T("У исходного профиля или клавиатуры уже есть имя. Переименование недоступно.",
                                                "The source or keyboard already has a name. Renaming is unavailable."),
            ProfileNameStatus.InvalidName => T("Кодировка имени не подтверждена.", "Could not verify the name encoding."),
            _ => T("Для сверки не хватает данных USB. Повторите чтение по F5.",
                   "USB data is incomplete. Press F5 to read again.")
        };
    }

    private async void ManageFile(object sender, RoutedEventArgs e)
    {
        if (store == null || loading || reading || saving) return;
        var selected = Selected;
        const string filter = "8BitDo Profile|*.profile.json";
        saving = true;
        UpdateActions();
        try
        {
            ProfileEntry result;
            if (sender == ImportFile)
            {
                var open = new Microsoft.Win32.OpenFileDialog { Filter = filter };
                if (open.ShowDialog(Window.GetWindow(this)) != true) return;
                result = await store.ImportAsync(open.FileName, lifetime);
            }
            else if (selected?.Profile == null) return;
            else if (sender == ExportFile)
            {
                var save = new Microsoft.Win32.SaveFileDialog { Filter = filter, FileName = "Retro108.profile.json" };
                if (save.ShowDialog(Window.GetWindow(this)) != true) return;
                await store.ExportAsync(selected, save.FileName, lifetime);
                Message(T("Профиль экспортирован.", "Profile exported."), "Online");
                return;
            }
            else result = await store.DuplicateAsync(selected, OtherName.Text, sender == RenameFile, lifetime);
            entries = await store.ListAsync(lifetime);
            BindProfiles(result.Path);
            OtherName.Clear();
            Message(T("Профиль сохранён.", "Profile saved."), "Online");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception ex) when (FileError(ex) || ex is ArgumentException)
        {
            Message(T("Проверьте файл и уникальность имени. Существующие файлы не заменяются.",
                "Check the file and unique name. Existing files are never replaced."), "Accent");
        }
        finally { saving = false; Render(); }
    }

    private async void NameKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await CreateAsync();
    }

    private async void Create(object sender, RoutedEventArgs e) => await CreateAsync();

    internal async Task CreateAsync()
    {
        if (!CreateButton.IsEnabled || store == null || SelectedSource is not { } source) return;
        saving = true;
        UpdateActions();
        Message(T("Сохраняем профиль…", "Saving profile…"));
        try
        {
            var created = source.File != null
                ? await store.CreateFromBackupAsync(ProfileName.Text, source.File, lifetime)
                : await store.CreateAsync(ProfileName.Text, source.Snapshot, lifetime);
            entries = [created, .. entries];
            ProfileName.Clear();
            BindProfiles(created.Path);
            Details.ScrollToTop();
            Message(T("Профиль сохранён на компьютере.", "Profile saved on this PC."), "Online");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (ProfileExistsException)
        {
            Message(T("Файл с таким именем уже существует.", "A profile with this name already exists."), "Accent");
        }
        catch (Exception ex) when (FileError(ex))
        {
            Message(T("Не удалось сохранить профиль. Проверьте источник и доступ к папке Profiles.",
                "Could not save the profile. Check the source and access to the Profiles folder."), "Accent");
        }
        finally { saving = false; Render(); }
    }
}
