using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class ActionsWindow : Window
{
    internal Action<ActionSettings>? OnDraft;
    internal Action? OnSave;
    private readonly MainWindow host;
    internal bool TryLayer(int id)
    {
        int i = Array.IndexOf(ActionSettings.LayerKeys, id);
        if (Mode.SelectedIndex != (int)Press.Layer || i < 0) return false;
        LayerKey.SelectedIndex = i;
        return true;
    }

    private readonly Presentation ui;
    private readonly Dictionary<int, int> routes;
    private readonly ActionStore store;
    private bool updating = true;
    private SoftwareAction? initial;
    private readonly string[] presses, kinds;
    internal ActionSettings Settings { get; private set; }
    internal bool CaptureWheel => WheelEnable.IsChecked == true;
    private readonly List<ComboBox> targets = [];
    internal bool Run => EnabledBox.IsChecked == true;
    private string T(string ru, string en) => ui.T(ru, en);
    private sealed record Entry(string Label, string Detail, Rule Rule);

    internal ActionsWindow(MainWindow owner, Presentation ui, ActionSettings settings, ActionStore store,
        Dictionary<int, int> routes, int selected, bool enabled, bool bluetooth, bool captureWheel = false, bool captureLayers = false)
    {
        host = owner;
        this.ui = ui;
        this.store = store;
        this.routes = routes;
        Settings = settings;
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        if (owner.IsLoaded) Owner = owner;
        foreach (var key in new[] { "Page", "Card", "Ink", "Tint", "Line", "Accent", "OnAccent", "Muted", "Panel", "Hint" })
            Resources[key] = owner.FindResource(key);
        Resources[typeof(Button)] = owner.FindResource(typeof(Button));
        Title = Heading.Text = T("Программные действия", "Software actions");
        EnabledBox.Content = T("Включить до выхода", "Enable until exit");
        EnabledBox.IsChecked = enabled;
        LayerEnable.Content = T("Слои · подавлять назначенные клавиши на всех клавиатурах до выхода",
            "Layers · suppress bound keys on all keyboards until exit");
        LayerEnable.IsChecked = captureLayers;
        Explanation.Text = T("Назначения работают, пока Manager открыт, даже в свёрнутом окне. Исходные F13–F22 остаются доступны Windows.",
            "Actions run while Manager is open, including when minimized. Windows still receives F13–F22.") +
            (bluetooth ? T(" По Bluetooth предполагается стандартный порядок F13–F22.", " Bluetooth assumes sequential F13–F22.") : "");
        Manage.Header = T("Управление профилями", "Manage profiles");
        ManageHint.Text = T("Для копии или переименования введите имя рядом с +. Привязка EXE включает автопереключение.",
            "Enter a name next to + to copy or rename. Linking an EXE enables automatic switching.");
        Duplicate.Content = T("Копировать", "Copy");
        Rename.Content = T("Переименовать", "Rename");
        BaseBox.Content = T("Базовый профиль для всех программ", "Base profile for all apps");
        AddApp.Content = T("Добавить EXE", "Add EXE");
        DropApp.Content = T("Отвязать", "Unlink");
        Import.Content = T("Импорт всех", "Import all");
        Export.Content = T("Экспорт всех", "Export all");
        WheelPanel.Header = T("Колесо громкости", "Volume wheel");
        WheelEnable.Content = T("Перехватить громкость всех устройств до выхода", "Capture volume keys on all devices until exit");
        WheelEnable.IsChecked = captureWheel;
        WheelHint.Text = T("Требуется включить действия. Шаг в процентных пунктах. Другие сочетания обрабатывает Windows.",
            "Enable actions first. Step in percentage points. Windows handles other combinations.");
        Reverse.Content = T("Инверсия", "Reverse");
        Reverse.IsChecked = settings.Wheel.Reverse;
        Step.ItemsSource = Enumerable.Range(1, 20).Select(i => $"{i} %");
        Step.SelectedIndex = settings.Wheel.Step - 1;
        foreach (var label in new[] { T("Без клавиш", "None"), "Ctrl", "Shift", "Alt" })
        {
            Targets.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var box = new ComboBox { ItemsSource = T("Windows|Общая|Приложение|Треки", "Windows|Master|Application|Tracks").Split('|'),
                SelectedIndex = (int)settings.Wheel.Targets[targets.Count] };
            targets.Add(box);
            Targets.Children.Add(box);
        }
        ProfileTitle.Text = T("Программный профиль", "Software profile");
        Create.ToolTip = NewName.ToolTip = T("Имя нового профиля", "New profile name");
        RuleTitle.Text = T("Назначения", "Bindings");
        KeyTitle.Text = T("Кнопка и способ нажатия", "Button and gesture");
        ActionTitle.Text = T("Действие", "Action");
        Assign.Content = T("Назначить", "Assign");
        Remove.Content = T("Удалить", "Remove");
        Dismiss.Content = T("Отмена", "Cancel");
        Confirm.Content = T("Сохранить и закрыть", "Save and close");
        Browse.ToolTip = T("Выбрать файл", "Select file");
        Folder.ToolTip = T("Выбрать папку", "Select folder");
        presses = T("Одиночное|Двойное|Длительное|Удержание|Отпускание|Вместе|С другой клавишей (слой)",
            "Single|Double|Long press|Hold|Release|Chord|With another key (layer)").Split('|');
        kinds = T("Клавиши|Приложение|Файл или папка|Сайт|Команда Windows|Вставка текста|Окно|Воспроизведение|Микрофон|Аудиоустройства|Макрос|Переключить профиль|Home Assistant",
            "Keystroke|Application|File or folder|Website|Windows command|Insert text|Window|Playback|Microphone|Audio devices|Macro|Switch profile|Home Assistant").Split('|');
        SourceButton.ItemsSource = Enumerable.Range(13, 10).Select(Label).ToArray();
        LayerKey.ItemsSource = ActionSettings.LayerKeys.Select(i => BitDo.Devices.Keys108.Name((byte)i)).ToArray();
        LayerKey.SelectedIndex = 0;
        Partner.ItemsSource = SourceButton.ItemsSource;
        Mode.ItemsSource = presses;
        Kind.ItemsSource = kinds;
        SourceButton.SelectedIndex = selected is >= 13 and <= 22 ? selected - 13 : 0;
        Mode.SelectedIndex = 0;
        Partner.SelectedIndex = SourceButton.SelectedIndex == 0 ? 1 : 0;
        Profile.ItemsSource = settings.Profiles;
        Profile.SelectedItem = settings.Active;
        updating = false;
        RefreshList();
        ShowAction();
    }

    private string Label(int slot) => SoftwareSession.Name(slot) +
        (routes.FirstOrDefault(x => x.Value == slot).Key is >= 13 and var code ? $" · F{code}" : " · —");
    private ButtonGesture Selection => Mode.SelectedIndex == (int)Press.Chord
        ? ButtonGesture.Pair(SourceButton.SelectedIndex + 13, Partner.SelectedIndex + 13)
        : new(SourceButton.SelectedIndex + 13, (Press)Mode.SelectedIndex,
            Mode.SelectedIndex == (int)Press.Layer ? ActionSettings.LayerKeys[LayerKey.SelectedIndex] : 0);

    private void RefreshList()
    {
        BaseBox.IsChecked = Settings.BaseProfile == Settings.Active;
        Executables.ItemsSource = Settings.Apps.Where(a => a.Profile == Settings.Active).Select(a => a.Path).ToArray();
        Executables.SelectedIndex = 0;
        DropApp.IsEnabled = Executables.Items.Count > 0;
        var items = Settings.Rules.Where(r => r.Profile == Settings.Active)
            .OrderByDescending(r => r.Profile == Settings.Active).DistinctBy(r => r.Gesture).Select(r =>
        {
            var g = r.Gesture;
            var caption = SoftwareSession.Name(g.Key) + (g.Press == Press.Layer ? " + " + BitDo.Devices.Keys108.Name((byte)g.Other) : (g.Other == 0 ? " · " + presses[(int)g.Press] : " + " + SoftwareSession.Name(g.Other)));
            return new Entry(r.Profile == Settings.Active ? caption : $"{caption} · {r.Profile}", kinds[(int)r.Action.Kind], r);
        }).ToArray();
        Rules.ItemsSource = items;
        RuleTitle.Text = T("Назначения", "Bindings") + $" · {items.Length}";
    }

    private void SetBase(object sender, RoutedEventArgs e)
    {
        Settings = Settings with { BaseProfile = BaseBox.IsChecked == true ? Settings.Active : null };
        RefreshList();
        ShowAction();
    }

    private void ManageProfile(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender == Duplicate || sender == Rename)
            {
                Settings = Settings.ChangeName(NewName.Text.Trim(), sender == Duplicate);
                NewName.Clear();
            }
            else if (sender == AddApp)
            {
                var dialog = new OpenFileDialog { Filter = "EXE|*.exe" };
                if (dialog.ShowDialog(host) != true) return;
                var edit = Settings with { Apps = [.. Settings.Apps, new(dialog.FileName, Settings.Active)] };
                edit.Validate();
                Settings = edit;
            }
            else if (sender == DropApp)
                Settings = Settings with { Apps = Settings.Apps.Where(a => a.Path != Executables.SelectedItem as string).ToArray() };
            else if (sender == Export)
            {
                var dialog = new SaveFileDialog { Filter = "JSON|*.json", FileName = "Actions.json" };
                if (dialog.ShowDialog(this) == true) new ActionStore(dialog.FileName).Save(WithWheel());
                return;
            }
            else if (sender == Import)
            {
                var dialog = new OpenFileDialog { Filter = "JSON|*.json" };
                if (dialog.ShowDialog(this) != true) return;
                var imported = new ActionStore(dialog.FileName).Load();
                if (MessageBox.Show(this, T("Заменить все программные профили и настройки колеса? Файл может запускать команды. Используйте только доверенные файлы.",
                    "Replace all software profiles and wheel settings? Files can run commands. Only use trusted files."),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                Settings = imported;
                EnabledBox.IsChecked = WheelEnable.IsChecked = LayerEnable.IsChecked = false;
                Step.SelectedIndex = imported.Wheel.Step - 1;
                Reverse.IsChecked = imported.Wheel.Reverse;
                for (int i = 0; i < targets.Count; i++) targets[i].SelectedIndex = (int)imported.Wheel.Targets[i];
            }
            updating = true;
            Profile.ItemsSource = Settings.Profiles;
            Profile.SelectedItem = Settings.Active;
            updating = false;
            RefreshList();
            ShowAction();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            Message.Text = T("Проверьте имя, привязку EXE или файл. ", "Check name, EXE association or file. ") + ex.Message;
        }
    }

    internal void TrackWheel()
    {
        void Changed(object sender, RoutedEventArgs e) => OnDraft?.Invoke(WithWheel());
        Reverse.Click += Changed;
        Step.SelectionChanged += Changed;
        foreach (var target in targets) target.SelectionChanged += Changed;
    }

    internal ActionSettings WithWheel() => Settings with { Wheel = new WheelOptions { Step = Step.SelectedIndex + 1,
        Reverse = Reverse.IsChecked == true, Targets = targets.Select(b => (WheelTarget)b.SelectedIndex).ToArray() } };

    private void SelectProfile(object sender, SelectionChangedEventArgs e)
    {
        if (updating || Profile.SelectedItem is not string name) return;
        Settings = Settings with { Active = name };
        RefreshList();
        ShowAction();
    }

    private void CreateProfile(object sender, RoutedEventArgs e)
    {
        string name = NewName.Text.Trim();
        if (name.Length == 0 || Settings.Profiles.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            Message.Text = T("Введите новое имя.", "Enter a new name.");
            return;
        }
        Settings = Settings with { Profiles = [.. Settings.Profiles, name] };
        Profile.ItemsSource = Settings.Profiles;
        Profile.SelectedItem = name;
        NewName.Clear();
    }

    private void SelectRule(object sender, SelectionChangedEventArgs e)
    {
        if (Rules.SelectedItem is Entry item) SelectBinding(item.Rule.Gesture);
    }

    internal void SelectBinding(ButtonGesture g)
    {
        updating = true;
        SourceButton.SelectedIndex = g.Key - 13;
        Mode.SelectedIndex = (int)g.Press;
        if (g.Press == Press.Layer) LayerKey.SelectedIndex = Array.IndexOf(ActionSettings.LayerKeys, g.Other);
        if (g.Press == Press.Chord) Partner.SelectedIndex = g.Other - 13;
        updating = false;
        ShowAction();
    }

    private void SelectGesture(object sender, SelectionChangedEventArgs e)
    {
        if (updating) return;
        Rules.SelectedIndex = -1;
        ShowAction();
    }

    private void ShowAction()
    {
        updating = true;
        Message.Text = "";
        var g = Selection;
        LayerKey.Visibility = g.Press == Press.Layer ? Visibility.Visible : Visibility.Collapsed;
        Partner.Visibility = g.Press != Press.Chord ? Visibility.Collapsed : Visibility.Visible;
        var missing = new[] { g.Key, g.Press == Press.Chord ? g.Other : 0 }.Where(s => s != 0 && !routes.ContainsValue(s));
        RouteHint.Text = missing.Any()
            ? T("Сначала назначьте свободный код F13–F22 в клавиатуре и включите ♥. Рекомендуется ", "Map an unused F13–F22 code on the keyboard and enable ♥. Suggested ") +
                string.Join(", ", missing.Select(s => $"{SoftwareSession.Name(s)} → F{s}"))
            : T("Двойное до 300 мс · удержание 350 мс · длительное 700 мс", "Double 300 ms · hold 350 ms · long press 700 ms");
        if (g.Press == Press.Layer)
            RouteHint.Text = T("Удерживайте кнопку и нажмите клавишу. Без подавления Windows также получит исходную клавишу.", "Hold the button and press the key. Without suppression Windows also receives the original key.");
        var action = Settings.Find(g);
        Remove.IsEnabled = Settings.Rules.Any(r => r.Profile == Settings.Active && r.Gesture == g);
        Kind.SelectedIndex = (int)(action?.Kind ?? ActionKind.Keys);
        ConfigureArgument(action?.Value);
        initial = Current();
        updating = false;
    }

    private void SelectKind(object sender, SelectionChangedEventArgs e)
    {
        if (!updating) ConfigureArgument(null);
    }

    private string[] Values => Kind.SelectedIndex == (int)ActionKind.Profile
        ? Settings.Profiles : SoftwareAction.Options((ActionKind)Kind.SelectedIndex);

    private void ConfigureArgument(string? value)
    {
        var kind = (ActionKind)Kind.SelectedIndex;
        var values = Values;
        Option.Visibility = values.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        InputPanel.Visibility = values.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Browse.Visibility = kind is ActionKind.Open or ActionKind.App ? Visibility.Visible : Visibility.Collapsed;
        Folder.Visibility = kind == ActionKind.Open ? Visibility.Visible : Visibility.Collapsed;
        EditMacro.Visibility = kind == ActionKind.Macro ? Visibility.Visible : Visibility.Collapsed;
        EditMacro.Content = T("Редактор макросов…", "Macro editor…");
        Argument.AcceptsReturn = kind is ActionKind.Macro or ActionKind.Text;
        Argument.MinHeight = Argument.AcceptsReturn ? 86 : 36;
        Argument.Text = value ?? "";
        Option.ItemsSource = kind switch
        {
            ActionKind.Window => T("Свернуть|Развернуть|Восстановить|Слева|Справа|Закрыть", "Minimize|Maximize|Restore|Snap left|Snap right|Close").Split('|'),
            ActionKind.Media => T("Пауза / запуск|Далее|Назад|Стоп|Выключить звук|Громче|Тише", "Play / pause|Next|Previous|Stop|Mute|Volume up|Volume down").Split('|'),
            ActionKind.Mic => T("Переключить|Отключить|Включить", "Toggle|Mute|Unmute").Split('|'),
            ActionKind.Audio => T("Следующий выход|Предыдущий выход|Следующий вход|Предыдущий вход", "Next output|Previous output|Next input|Previous input").Split('|'),
            _ => values
        };
        Option.SelectedIndex = Math.Max(0, Array.IndexOf(values, value));
        Example.Text = kind switch
        {
            ActionKind.Keys => "Ctrl+Shift+A · Win+E · Alt+Tab · Space",
            ActionKind.App => @"C:\Program Files\…\App.exe",
            ActionKind.Open => T("Полный путь к файлу или папке", "Full file or folder path"),
            ActionKind.Site => "https://example.org",
            ActionKind.Command => T("Выполняется через cmd.exe с вашими правами. Используйте только доверенные команды.", "Runs via cmd.exe as you. Use trusted commands only."),
            ActionKind.Text => T("Текст хранится в JSON. Не вводите пароли.", "Text is stored in JSON. Do not enter passwords."),
            ActionKind.Profile => T("Смена программного профиля без записи в клавиатуру.", "Switches the software profile without changing the keyboard."),
            ActionKind.Macro => T("Одна команда на строку. Пример", "One step per line. Example") + "\nKeys Ctrl+C\nWait 200\nKeys Ctrl+V",
            ActionKind.Home => T("URL вебхука и необязательный JSON. Адрес хранится открыто.", "Webhook URL and optional JSON. URL stored in plain text.") + "\nhttps://host/api/webhook/ID {\"button\":\"A\"}",
            _ => ""
        };
    }

    private void ChoosePath(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Filter = Kind.SelectedIndex == (int)ActionKind.App ? "EXE|*.exe" : "*|*.*" };
        if (picker.ShowDialog(this) == true) Argument.Text = picker.FileName;
    }

    private void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true) Argument.Text = picker.FolderName;
    }

    private void OpenMacro(object sender, RoutedEventArgs e)
    {
        try
        {
            var editor = new MacroWindow(host, ui, Settings.Profiles, Argument.Text);
            if (editor.ShowDialog() == true) Argument.Text = editor.Result;
        }
        catch (InvalidDataException ex) { Message.Text = ex.Message; }
    }

    private SoftwareAction Current() => new((ActionKind)Kind.SelectedIndex,
        Values.Length == 0 ? Argument.Text : Values[Option.SelectedIndex]);

    private void AssignRule(object sender, RoutedEventArgs e)
    {
        try
        {
            var edit = Settings.Edit(Selection, Current());
            edit.Validate();
            Settings = edit;
            OnDraft?.Invoke(WithWheel());
            initial = Current();
            RefreshList();
            Remove.IsEnabled = true;
            Message.Text = T("Добавлено. Сохраните изменения.", "Added. Save your changes.");
        }
        catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or ArgumentException)
        {
            Message.Text = T("Проверьте параметры. ", "Check parameters. ") + ex.Message;
        }
    }

    private void RemoveRule(object sender, RoutedEventArgs e)
    {
        Settings = Settings.Edit(Selection, null);
        OnDraft?.Invoke(WithWheel());
        RefreshList();
        ShowAction();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        if (initial != Current())
        {
            AssignRule(sender, e);
            if (initial != Current()) return;
        }
        try
        {
            Settings = WithWheel();
            if (OnSave != null) { OnDraft?.Invoke(Settings); OnSave(); return; }
            store.Save(Settings);
            DialogResult = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Message.Text = T("Не удалось сохранить назначения.", "Could not save bindings.");
        }
    }
}
