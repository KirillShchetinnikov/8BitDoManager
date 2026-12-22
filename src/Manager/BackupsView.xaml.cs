using BitDo.Devices;
using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class BackupsView : UserControl
{
    private sealed record Item(HistoryEntry Entry, string Title, string Subtitle);
    private Presentation ui = new(false);
    private Backup? live;
    private BackupComparison? comparison;
    private IReadOnlyList<HistoryEntry> entries = [];
    private HistoryEntry? external;
    internal HistoryEntry? External => external;
    private int generation;
    private bool loading;
    private bool reading;
    private string? folder;

    private string T(string ru, string en) => ui.T(ru, en);
    internal Func<Backup, Change[], bool>? CanRestore { get; set; }
    internal Change[] SelectedSettings => choices.Where(p => p.Value.Choice.IsChecked == true &&
        p.Key.Field is Field.Assignment or Field.Lock).Select(p => p.Key).ToArray();
    internal HistoryEntry? Selected => (History.SelectedItem as Item)?.Entry;
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public BackupsView() => InitializeComponent();

    internal void SetContext(Presentation presentation, Backup? current, bool busy)
    {
        bool languageChanged = ui != presentation;
        bool dataChanged = live != current;
        ui = presentation;
        live = current;
        reading = busy;
        Title.Text = T("Резервные копии", "Backups");
        OpenButton.Content = T("Открыть файл…", "Open file…");
        ExportButton.Content = T("Сохранить как…", "Save as…");
        CreateButton.Content = T("Создать копию", "Create backup");
        HistoryTitle.Text = T("История", "History");
        NoEntries.Text = T("Нет сохранённых копий", "No backups yet");
        FieldLabel.Text = T("Параметр", "Setting");
        UpdateLocation();
        NowLabel.Text = T("Сейчас", "Current");
        SavedLabel.Text = T("В копии", "Backup");
        ResultLabel.Text = T("Результат", "Preview");
        if (languageChanged)
        {
            Message("");
            BindEntries(Selected?.Path);
        }
        else if (dataChanged) RenderComparison();
        UpdateActions();
    }

    internal void UpdateActions()
    {
        RestoreSelected.Content = T("Восстановить по USB", "Restore via USB");
        var selected = SelectedSettings;
        RestoreSelected.IsEnabled = !reading && !loading && comparison?.CanPreview == true && selected.Length > 0 &&
            Selected?.Copy is { } source && CanRestore?.Invoke(source, selected) == true;
        RestoreSelected.ToolTip = T("Нужна одна Retro 108 по USB с именованным профилем. Выберите поддерживаемые назначения или блокировки.",
            "Connect one USB Retro 108 with a named profile. Select supported mappings or locks.");
        ToolTipService.SetShowOnDisabled(RestoreSelected, true);
        CreateButton.IsEnabled = !reading && !loading && live != null;
        OpenButton.IsEnabled = !loading;
        ToProfile.Content = T("Сохранить как профиль", "Save as profile");
        ToProfile.IsEnabled = !loading && Selected?.Copy != null;
        ExportButton.IsEnabled = !loading && Selected?.Copy != null;
    }

    private void UpdateLocation()
    {
        Location.Text = T("Папка копий   ", "Backup folder   ") + (folder == null ? "" : Path.GetFileName(folder));
        Location.ToolTip = folder;
    }

    private void Message(string text, bool error = false)
    {
        Feedback.Text = text;
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, error ? "Accent" : "Muted");
        Feedback.Visibility = Show(text.Length > 0);
    }

    private static bool FileError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException;

    internal async Task ReloadAsync(BackupHistory history, CancellationToken token, string? created = null)
    {
        int request = ++generation;
        loading = true;
        folder = history.Folder;
        UpdateLocation();
        Message(T("Загружаем историю…", "Loading history…"));
        UpdateActions();
        try
        {
            var files = await Task.Run(() => history.ListAsync(token), token);
            if (request != generation) return;
            entries = files;
            BindEntries(created ?? Selected?.Path);
            Message(created == null ? "" : T("Копия сохранена.", "Backup saved."));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (FileError(ex))
        {
            if (request != generation) return;
            entries = [];
            BindEntries(null);
            Message(T("История недоступна. Можно открыть копию из другой папки.",
                      "History is unavailable. You can open a backup from another folder."), true);
        }
        finally
        {
            if (request == generation) { loading = false; UpdateActions(); }
        }
    }

    private void BindEntries(string? select)
    {
        var list = entries.AsEnumerable();
        if (external != null && !entries.Any(e => e.Path.Equals(external.Path, StringComparison.OrdinalIgnoreCase)))
            list = list.Prepend(external);
        var items = list.Select(e =>
        {
            var title = ReferenceEquals(e, external) ? T("Из файла", "External file") :
                e.Copy == null ? T("Ошибка чтения", "Read error") :
                e.Copy.Automatic ? T("Авто", "Auto") : T("Вручную", "Manual");
            if (e.Copy == null) return new Item(e, title, Path.GetFileName(e.Path));
            var name = e.Copy.State.Profile;
            return new Item(e, $"{e.Copy.CapturedAt.LocalDateTime:dd.MM.yyyy  HH:mm:ss}",
                title + "   ·   " + (name.Length > 0 ? name : T("Без имени", "Unnamed")));
        }).ToArray();
        History.ItemsSource = items;
        History.SelectedItem = items.FirstOrDefault(i => i.Entry.Path.Equals(select, StringComparison.OrdinalIgnoreCase))
                               ?? items.FirstOrDefault();
        if (History.SelectedItem != null) History.ScrollIntoView(History.SelectedItem);
        NoEntries.Visibility = Show(items.Length == 0);
        RenderComparison();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!loading) Message("");
        TableScroller.ScrollToHome();
        RenderComparison();
    }

    private async void OpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "8BitDo Manager (*.8bd.json)|*.8bd.json|JSON (*.json)|*.json" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await OpenAsync(dialog.FileName);
    }

    internal async Task OpenAsync(string path)
    {
        loading = true;
        Message(T("Проверяем файл…", "Checking file…"));
        UpdateActions();
        try
        {
            var copy = await BackupFile.OpenAsync(path);
            external = entries.Any(e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) ? null : new(path, copy);
            entries = entries.Select(e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
                ? new HistoryEntry(path, copy) : e).ToArray();
            BindEntries(path);
            Message(T("Файл проверен. ", "File verified. ") + Path.GetFileName(path));
        }
        catch (Exception ex) when (FileError(ex))
        {
            if (external?.Path.Equals(path, StringComparison.OrdinalIgnoreCase) == true) external = null;
            entries = entries.Select(e => e.Path.Equals(path, StringComparison.OrdinalIgnoreCase)
                ? new HistoryEntry(path, null) : e).ToArray();
            BindEntries(null);
            History.SelectedIndex = -1;
            Message(T("Не удалось открыть копию. Проверьте доступ, формат и целостность файла.",
                      "Cannot open backup. Check permissions, file format and integrity."), true);
        }
        finally { loading = false; UpdateActions(); }
    }

    private async void Export(object sender, RoutedEventArgs e)
    {
        if (Selected?.Copy is not Backup copy) return;
        var dialog = new SaveFileDialog
        {
            FileName = $"Retro108-{copy.CapturedAt.LocalDateTime:yyyyMMdd-HHmmss}.8bd.json",
            Filter = "8BitDo Manager (*.8bd.json)|*.8bd.json",
            DefaultExt = ".8bd.json", OverwritePrompt = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await ExportAsync(copy, dialog.FileName);
    }

    internal async Task ExportAsync(Backup copy, string path)
    {
        loading = true;
        UpdateActions();
        try
        {
            await BackupFile.SaveAsync(path, copy);
            Message(T("Файл сохранён. ", "File saved. ") + Path.GetFileName(path));
        }
        catch (Exception ex) when (FileError(ex))
        {
            Message(File.Exists(path) ? T("Такой файл уже есть. Выберите другое имя.", "File already exists. Choose another name.") :
                T("Не удалось сохранить файл. Проверьте права на запись.", "Could not save. Check write permissions."), true);
        }
        finally { loading = false; UpdateActions(); }
    }

    private void RenderComparison()
    {
        UpdateActions();
        Rows.Children.Clear();
        choices.Clear();
        comparison = null;
        var copy = Selected?.Copy;
        ComparisonPanel.Visibility = Show(copy != null);
        Placeholder.Visibility = Show(copy == null);
        if (copy == null)
        {
            Placeholder.Text = Selected == null
                ? T("Выберите копию из истории или откройте файл.", "Select a backup from history or open a file.")
                : T("Файл недоступен, повреждён или имеет неизвестный формат.",
                    "The file is unavailable, corrupt or in an unknown format.");
            return;
        }

        comparison = new(live, copy);
        var state = copy.State;
        CopyTitle.Text = $"Retro 108   ·   {copy.CapturedAt.LocalDateTime:dd.MM.yyyy  HH:mm:ss}";
        CopyTitle.ToolTip = Selected!.Path;
        var source = copy.Device.Product == 0x520A ? T("Приёмник 2,4 ГГц", "2.4 GHz receiver") : "USB";
        Meta.Text = $"{source} {copy.Device.Revision >> 8:X}.{copy.Device.Revision & 255:X2}   ·   " +
                    T("Прошивка ", "Firmware ") + (state.Firmware ?? "—") + "   ·   " +
                    T("Ответов HID ", "HID reports ") + state.Responses.Count;
        NowLabel.ToolTip = live?.CapturedAt.LocalDateTime.ToString("G");
        Status.Text = comparison.Status switch
        {
            Compatibility.Match => T("Модель, ревизия и прошивка совпадают", "Model, revision and firmware match"),
            Compatibility.DeviceMismatch => T("Другая модель, ревизия или тип подключения", "Device, revision or connection differs"),
            Compatibility.MissingFirmware => T("Версия прошивки неизвестна", "Firmware version unknown"),
            Compatibility.FirmwareMismatch => T("Прошивка устройства отличается", "Device firmware differs"),
            _ => T("Нет текущих данных устройства", "No current device data")
        };
        Status.SetResourceReference(TextBlock.ForegroundProperty, comparison.Status == Compatibility.Match ? "Online" : "Muted");
        var warnings = new List<string>();
        if (comparison.HasMacros) warnings.Add(T("Макросы восстанавливаются отдельно от назначений.",
                                                 "Macros are restored separately from mappings."));
        if (comparison.HasUnknownSettings) warnings.Add(T("Есть неизвестные назначения или флаги.",
                                                          "Some actions or flags are unknown."));
        Caution.Text = string.Join(" ", warnings);
        Caution.Visibility = Show(warnings.Count > 0);
        bool preview = comparison.CanPreview && comparison.Changes.Count > 0;
        SelectAll.Visibility = Show(preview);
        RestoreSelected.Visibility = Show(preview && comparison.Changes.Any(c => c.Field is Field.Lock or Field.Assignment));
        ResultLabel.Visibility = Show(preview);
        PreviewNote.Text = preview
            ? T("Отметьте назначения и блокировки. Имя доступно только для просмотра. Запись после подтверждения.",
                "Select mappings and locks. Name is preview only. Writing requires confirmation.")
            : comparison.CanPreview ? T("Совпадают все прочитанные настройки.", "All settings read match.")
                : T("Предпросмотр недоступен. Копию можно изучить без записи в клавиатуру.",
                    "Preview unavailable. This copy is read-only.");
        BuildRows(state, comparison);
        UpdatePreview();
    }
}
