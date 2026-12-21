using Microsoft.Win32;
using BitDo.Devices;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BitDo.Manager;

public partial class MacroWindow : Window
{
    private readonly ObservableCollection<SoftwareAction> steps = [];
    private readonly string[] profiles;
    private readonly Presentation ui;
    private long? previous;
    private bool recording;
    internal string Result { get; private set; } = "";
    private string T(string ru, string en) => ui.T(ru, en);

    private readonly byte? usbKey;
    private HardwareMacro? stored;
    private bool remove;
    internal UsbChange? Change { get; private set; }

    internal MacroWindow(Window owner, Presentation ui, string[] profiles, string source,
        byte? key = null, HardwareMacro? current = null)
    {
        this.ui = ui;
        usbKey = key;
        this.profiles = profiles;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        if (owner.IsLoaded) Owner = owner;
        Resources.MergedDictionaries.Add(owner.Resources);
        Title = Heading.Text = T("Редактор макросов", "Macro editor");
        HintText.Text = T("Запись только в этом окне. Esc завершает запись. Не вводите пароли. Остановить выполнение можно из трея.",
            "Records only in this window. Esc ends recording. Avoid passwords. Stop playback from the tray.");
        TimesLabel.Text = T("Повторы", "Runs");
        AppLabel.Text = T("Только в приложении (.exe)", "Only in application (.exe)");
        Timing.Content = T("Записывать паузы", "Record delays");
        Add.Content = T("Добавить", "Add");
        Replace.Content = T("Заменить", "Replace");
        Apply.Content = T("Применить", "Apply");
        Cancel.Content = T("Отмена", "Cancel");
        Up.ToolTip = T("Выше", "Move up");
        Down.ToolTip = T("Ниже", "Move down");
        Delete.ToolTip = T("Удалить", "Remove");
        LoadDraft.Content = T("Открыть файл", "Open file");
        SaveDraft.Content = T("Черновик USB…", "USB draft…");
        SaveDraft.ToolTip = T("Только файл на ПК. До 200 событий HID, включая отпускания.", "Local file only. Up to 200 HID events including releases.");
        Rows.ItemsSource = steps;
        Kind.ItemsSource = Enum.GetValues<ActionKind>().Where(k => k is not (ActionKind.Macro or ActionKind.IfApp or ActionKind.Repeat)).ToArray();
        if (key is byte slot)
        {
            Title = Heading.Text = $"USB · {Keys108.Name(slot)}";
            HintText.Text = T("Запись сочетаний только в этом окне. Esc завершает запись. Не вводите пароли. До 200 событий HID.",
                "Records shortcuts only in this window. Esc ends recording. Avoid passwords. Up to 200 HID events.");
            Kind.ItemsSource = new[] { ActionKind.Keys, ActionKind.Wait };
            AppLabel.Text = T("Имя макроса", "Macro name");
            AppName.MaxLength = 14;
            AppName.Text = Keys108.Name(slot);
            Apply.Content = T("Записать по USB…", "Write via USB…");
            LoadDraft.Content = T("Файл или копия", "File or backup");

        }
        Kind.SelectedIndex = 0;
        if (current != null) ShowEvents(current, true);
        Deactivated += (_, _) => SetRecording(false);
        Record.LostKeyboardFocus += (_, _) => SetRecording(false);
        SetRecording(false);
        if (key != null) Times.TextChanged += (_, _) => Refresh();
        if (source.Length != 0) Read(source, false);
        Refresh();
    }

    private void Read(string source, bool hardware)
    {
        var macro = new SoftwareAction(ActionKind.Macro, source);
        if (hardware) macro.Validate(profiles); // Older local drafts can exceed the wire limit.
        if (hardware && macro.Steps().Any(s => s.Kind is not (ActionKind.Repeat or ActionKind.Keys or ActionKind.Wait)))
            throw new InvalidDataException("USB · Keys / Wait");
        var parsed = macro.Steps();
        Times.Text = parsed.FirstOrDefault(s => s.Kind == ActionKind.Repeat)?.Value ?? "1";
        if (usbKey == null) AppName.Text = parsed.FirstOrDefault(s => s.Kind == ActionKind.IfApp)?.Value ?? "";
        steps.Clear();
        foreach (var step in parsed.Where(s => s.Kind is not (ActionKind.Repeat or ActionKind.IfApp))) steps.Add(step);
        Rows.SelectedIndex = 0;
        Refresh();
    }

    internal SoftwareAction Build()
    {
        var repeat = new SoftwareAction(ActionKind.Repeat, Times.Text);
        repeat.Validate(profiles);
        if (usbKey == null && AppName.Text.Length > 0) new SoftwareAction(ActionKind.IfApp, AppName.Text).Validate(profiles);
        string text = (Times.Text == "1" ? "" : $"Repeat {Times.Text}\n") +
            (usbKey != null || AppName.Text.Length == 0 ? "" : $"IfApp {AppName.Text}\n") +
            string.Join("\n", steps.Select(s => $"{s.Kind} {s.Value}"));
        var result = new SoftwareAction(ActionKind.Macro, text);
        result.Validate(profiles);
        return result;
    }

    private void Refresh()
    {
        int i = Rows.SelectedIndex;
        if (stored != null) Count.Text = $"{stored.Count} HID";
        else if (usbKey != null && steps.Count > 0)
        {
            try { Count.Text = $"{MacroCompiler.Compile(Build(), usbKey.Value, "Draft").Count} / 200 HID"; }
            catch (InvalidDataException ex) { Count.Text = ex.Message; }
        }
        else Count.Text = T("Шагов", "Steps") + $" · {steps.Count}";
        Delete.IsEnabled = Replace.IsEnabled = i >= 0;
        Up.IsEnabled = i > 0;
        Down.IsEnabled = i >= 0 && i < steps.Count - 1;
    }

    private void ChangeKind(object sender, SelectionChangedEventArgs e)
    {
        if (Kind.SelectedItem is not ActionKind kind) return;
        var options = kind == ActionKind.Profile ? profiles : SoftwareAction.Options(kind);
        Options.ItemsSource = options;
        Options.SelectedIndex = 0;
        Options.Visibility = options.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Value.Visibility = options.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Value.Text = kind == ActionKind.Wait ? "200" : "";
        Status.Text = kind switch
        {
            ActionKind.Keys => "Ctrl+Shift+A",
            ActionKind.Wait => T("Пауза в миллисекундах", "Delay in milliseconds"),
            ActionKind.Command => T("Только доверенные команды cmd.exe", "Only trusted cmd.exe commands"),
            ActionKind.Home => "https://host/api/webhook/ID",
            ActionKind.Site => "https://example.org",
            ActionKind.App or ActionKind.Open => T("Полный путь", "Full path"),
            _ => ""
        };
    }

    private void SelectStep(object sender, SelectionChangedEventArgs e)
    {
        Refresh();
        if (Rows.SelectedItem is not SoftwareAction step) return;
        Kind.SelectedItem = step.Kind;
        Value.Text = step.Value;
        Options.SelectedItem = step.Value;
    }

    private void Edit(object sender, RoutedEventArgs e) => Try(() =>
    {
        var step = new SoftwareAction((ActionKind)Kind.SelectedItem,
            Options.Items.Count == 0 ? Value.Text : (string?)Options.SelectedItem ?? "");
        if (step.Value.Contains('\n') || step.Value.Contains('\r')) throw new InvalidDataException("↵");
        step.Validate(profiles);
        int i = Rows.SelectedIndex;
        if (sender == Replace) steps[i] = step;
        else steps.Insert(i = i < 0 ? steps.Count : i + 1, step);
        Rows.SelectedIndex = i;
        Rows.ScrollIntoView(step);
        Refresh();
    });

    private void Move(object sender, RoutedEventArgs e)
    {
        int i = Rows.SelectedIndex;
        if (sender == Delete) steps.RemoveAt(i);
        else
        {
            int target = i + (sender == Up ? -1 : 1);
            steps.Move(i, target);
            i = target;
        }
        Rows.SelectedIndex = Math.Min(i, steps.Count - 1);
        Refresh();
    }

    private void SetRecording(bool on)
    {
        recording = on;
        previous = null;
        Record.Content = on ? T("■ Стоп · Esc", "■ Stop · Esc") : T("● Записать", "● Record");
        if (on) Record.Focus();
    }

    private void ToggleRecord(object sender, RoutedEventArgs e) => SetRecording(!recording);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!recording) { base.OnPreviewKeyDown(e); return; }
        e.Handled = true;
        if (!e.IsRepeat) Capture(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers, Environment.TickCount64);
    }

    internal void Capture(Key key, ModifierKeys mods, long now)
    {
        if (!recording) return;
        if (key == Key.Escape) { SetRecording(false); return; }
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        Try(() =>
        {
            string chord = (mods.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") +
                (mods.HasFlag(ModifierKeys.Alt) ? "Alt+" : "") + (mods.HasFlag(ModifierKeys.Shift) ? "Shift+" : "") +
                (mods.HasFlag(ModifierKeys.Windows) ? "Win+" : "") + key;
            SoftwareAction.KeyCodes(chord);
            if (Timing.IsChecked == true && previous is long last && now > last)
                steps.Add(new(ActionKind.Wait, Math.Min(int.MaxValue, now - last).ToString()));
            previous = now;
            steps.Add(new(ActionKind.Keys, chord));
            Rows.SelectedIndex = steps.Count - 1;
            Rows.ScrollIntoView(steps[^1]);
            Refresh();
        });
    }

    private void Try(Action action)
    {
        try { Status.Text = ""; action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            ArgumentException or System.Text.Json.JsonException)
        {
            Status.Text = T("Проверьте данные. ", "Check input. ") + ex.Message;
        }
    }

    private void Accept(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (usbKey != null) Change = PrepareUsb();
        else Result = Build().Value;
        DialogResult = true;
    });

    internal UsbChange PrepareUsb()
    {
        byte key = usbKey ?? throw new InvalidOperationException();
        var macro = stored ?? MacroCompiler.Compile(Build(), key, AppName.Text);
        macro.ValidateWrite();
        return new(key, null) { Macro = macro, RemoveMacro = remove };
    }

    internal void CheckDraft(SoftwareAction macro)
    {
        macro.Validate(profiles);
        MacroCompiler.Compile(macro, BitDo.Devices.Keys108.SuperA, "Draft");
    }

    private const string Filter = "Retro 108 (*.8bdmacro)|*.8bdmacro";
    private void SaveFile(object sender, RoutedEventArgs e) => Try(() =>
    {
        var macro = Build();
        CheckDraft(macro);
        var dialog = new SaveFileDialog { Filter = Filter, DefaultExt = ".8bdmacro" };
        if (dialog.ShowDialog(this) != true) return;
        string temp = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, macro.Value);
            File.Move(temp, dialog.FileName, true);
        }
        finally { File.Delete(temp); }
        Status.Text = T("Черновик сохранён на ПК.", "Draft saved on this computer.");
    });

    internal void ShowEvents(HardwareMacro macro, bool existing)
    {
        if (macro.Key != usbKey) throw new InvalidDataException(T("Другая клавиша", "Wrong button"));
        var data = macro.Decode();
        Status.Text = "";
        stored = macro;
        remove = existing;
        AppName.Text = macro.Name;
        Times.Text = Convert.FromHexString(macro.Hex)[1].ToString();
        Times.IsReadOnly = AppName.IsReadOnly = true;
        StepList.Visibility = StepPanel.Visibility = Record.Visibility = Timing.Visibility =
            LoadDraft.Visibility = SaveDraft.Visibility = Visibility.Collapsed;
        Events.Visibility = Visibility.Visible;
        Events.ItemsSource = data.Select((step, i) => $"{i + 1,3}    " + (step.Code switch
        {
            15 => $"{step.Value} ms",
            129 or 131 => $"↓  {Keys108.Usage((byte)step.Value)}",
            1 or 3 => $"↑  {Keys108.Usage((byte)step.Value)}",
            _ => $"{step.Code:X2} {step.Value:X4}"
        })).ToArray();
        HintText.Text = existing ? T("В памяти клавиатуры", "Stored on keyboard") :
            T("Из проверенной копии. Проверьте события перед восстановлением.", "From verified backup. Review events before restoring.");
        Apply.Content = existing ? T("Удалить с USB…", "Remove from USB…") : T("Восстановить…", "Restore…");
        try { macro.ValidateWrite(); }
        catch (InvalidDataException)
        {
            Apply.IsEnabled = false;
            Status.Text = T("Доступен только просмотр этого формата.", "This format is view-only.");
        }
        Refresh();
    }

    private async void LoadFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = usbKey == null ? Filter : Filter + "|Backup (*.8bd.json)|*.8bd.json" };
        if (dialog.ShowDialog(this) != true) return;
        if (usbKey is not byte key || dialog.FilterIndex == 1)
        {
            Try(() => Read(File.ReadAllText(dialog.FileName), true));
            return;
        }
        IsEnabled = false;
        try
        {
            var backup = await BackupFile.OpenAsync(dialog.FileName);
            if (backup.Device is not { Product: 0x5209, Revision: 0x114 } || backup.State.Firmware != "1.1.5r" ||
                backup.State.MacroData?.SingleOrDefault(m => m.Key == key) is not { } macro)
                throw new InvalidDataException(T("Нет совместимого макроса для этой кнопки.", "No compatible macro for this button."));
            ShowEvents(macro, false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Status.Text = ex.Message;
        }
        finally { IsEnabled = true; }
    }
}
