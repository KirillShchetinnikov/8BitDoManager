using Microsoft.Win32;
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

    internal MacroWindow(ActionsWindow owner, Presentation ui, string[] profiles, string source)
    {
        this.ui = ui;
        this.profiles = profiles;
        InitializeComponent();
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
        Kind.SelectedIndex = 0;
        Deactivated += (_, _) => SetRecording(false);
        Record.LostKeyboardFocus += (_, _) => SetRecording(false);
        SetRecording(false);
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
        AppName.Text = parsed.FirstOrDefault(s => s.Kind == ActionKind.IfApp)?.Value ?? "";
        steps.Clear();
        foreach (var step in parsed.Where(s => s.Kind is not (ActionKind.Repeat or ActionKind.IfApp))) steps.Add(step);
        Rows.SelectedIndex = 0;
        Refresh();
    }

    internal SoftwareAction Build()
    {
        var repeat = new SoftwareAction(ActionKind.Repeat, Times.Text);
        repeat.Validate(profiles);
        if (AppName.Text.Length > 0) new SoftwareAction(ActionKind.IfApp, AppName.Text).Validate(profiles);
        string text = (Times.Text == "1" ? "" : $"Repeat {Times.Text}\n") +
            (AppName.Text.Length == 0 ? "" : $"IfApp {AppName.Text}\n") +
            string.Join("\n", steps.Select(s => $"{s.Kind} {s.Value}"));
        var result = new SoftwareAction(ActionKind.Macro, text);
        result.Validate(profiles);
        return result;
    }

    private void Refresh()
    {
        int i = Rows.SelectedIndex;
        Count.Text = T("Шагов", "Steps") + $" · {steps.Count}";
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
            ActionKind.Home => "light.toggle {\"entity_id\":\"light.desk\"}",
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
        Result = Build().Value;
        DialogResult = true;
    });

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

    private void LoadFile(object sender, RoutedEventArgs e) => Try(() =>
    {
        var dialog = new OpenFileDialog { Filter = Filter };
        if (dialog.ShowDialog(this) == true) Read(File.ReadAllText(dialog.FileName), true);
    });
}
