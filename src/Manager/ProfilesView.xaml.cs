using BitDo.Devices;
using System.Windows;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class ProfilesView : UserControl
{
    internal string? Selected => Saved.SelectedItem as string;
    internal KeyboardState? Source { get; private set; }
    internal string? Original { get; private set; }
    internal bool Renaming { get; private set; }
    private Presentation ui = new(false);
    private KeyboardState? current;
    private bool fromHistory;
    private string T(string ru, string en) => ui.T(ru, en);
    internal event Action? Changed;

    public ProfilesView()
    {
        InitializeComponent();
        More.Click += (_, _) => { More.ContextMenu.PlacementTarget = More; More.ContextMenu.IsOpen = true; };
        Saved.SelectionChanged += (_, _) =>
        {
            if (Selected == null) return;
            Feedback.Text = "";
            Original = null;
            Changed?.Invoke();
        };
        NewButton.Click += (_, _) => Start(current);
        Copy.Click += (_, _) => Start(null, Selected);
        Rename.Click += (_, _) => Start(null, Selected, true);
        ProfileName.TextChanged += (_, _) => Validate();
        Standard.Checked += (_, _) => Validate();
        FromCurrent.Checked += (_, _) => Validate();
    }

    internal void Start(KeyboardState? source, string? original = null, bool rename = false, bool history = false)
    {
        Saved.SelectedIndex = -1;
        Original = original;
        Renaming = rename;
        fromHistory = history;
        Source = source;
        ProfileName.Text = rename ? original : "";
        Feedback.Text = "";
        FromCurrent.IsChecked = source != null;
        Standard.IsChecked = source == null;
        Changed?.Invoke();
        ProfileName.Focus();
    }

    internal void Bind(ActionSettings data, string? select)
    {
        Saved.ItemsSource = data.Profiles;
        Saved.SelectedItem = select;
        if (Selected == null && Saved.Items.Count != 0) Saved.SelectedIndex = 0;
        if (Selected == null) Start(current);
    }

    private void Validate()
    {
        string? name = LocalProfile.ValidName(ProfileName.Text);
        bool duplicate = name != null && Saved.Items.Cast<string>().Contains(name, StringComparer.OrdinalIgnoreCase);
        bool ready = Original != null || Standard.IsChecked == true || Source != null && FromCurrent.IsChecked == true;
        NameHint.Text = duplicate ? T("Такое имя уже существует.", "Name already exists.") :
            !ready ? T("Источник изменился. Выберите его заново.", "Source changed. Select again.") :
            T("Сохранится только на компьютере.", "Saved only on this computer.");
        CreateButton.IsEnabled = name != null && !duplicate && ready;
    }

    internal void Refresh(Presentation language, KeyboardState? live, ActionSettings data, string? active, string? reason)
    {
        ui = language;
        current = live;
        bool card = Selected != null;
        Card.Visibility = AutoPanel.Visibility = More.Visibility = Edit.Visibility = card ? Visibility.Visible : Visibility.Collapsed;
        Form.Visibility = card ? Visibility.Collapsed : Visibility.Visible;
        NewButton.Content = T("+ Новый профиль", "+ New profile");
        ImportFile.Content = T("Импорт…", "Import…");
        Edit.Content = T("Редактировать", "Edit");
        Copy.Header = T("Дублировать", "Duplicate");
        Rename.Header = T("Переименовать", "Rename");
        Delete.Header = T("Удалить", "Delete");
        Export.Header = T("Экспорт…", "Export…");
        if (Selected is not { } name)
        {
            if (!fromHistory && Original == null && Source != live)
            {
                if (Source != null) FromCurrent.IsChecked = false;
                Source = live;
            }
            Heading.Text = Original == null ? T("Новый профиль", "New profile") : (string)(Renaming ? Rename.Header : Copy.Header);
            NameLabel.Text = T("Название", "Name");
            FromCurrent.Visibility = Standard.Visibility = Original == null ? Visibility.Visible : Visibility.Collapsed;
            FromCurrent.IsEnabled = Source != null;
            FromCurrent.Content = fromHistory ? T("Из истории изменений", "From history") :
                T("Текущие настройки клавиатуры", "Current keyboard settings");
            Standard.Content = T("Стандартная раскладка", "Standard layout");
            CreateButton.Content = Original == null ? T("Создать профиль", "Create profile") : Heading.Text;
            Validate();
            return;
        }
        var state = data.Hardware[name];
        Heading.Text = name;
        Modified.Text = T("Изменён  ", "Modified  ") + data.Modified.GetValueOrDefault(name).LocalDateTime.ToString("g");
        HardwareTitle.Text = T("Клавиатура", "Keyboard");
        HardwareInfo.Text = T("Назначения", "Assignments") + $"  {state.Assignments.Count}    ·    " +
            T("Блокировки", "Locks") + "  " + ui.Locks(state.Locks) + "    ·    " + T("Макросы", "Macros") + $"  {state.MacroKeys.Count}";
        Compatibility.Text = reason ?? T("Готов к применению по USB", "Ready to apply via USB");
        ApplyUsb.Content = T("Применить к клавиатуре…", "Apply to keyboard…");
        ApplyUsb.IsEnabled = reason == null;
        SoftwareInfo.Text = T("Действия", "Actions") + $"  {data.Rules.Count(r => r.Profile == name)}    ·    " +
            T("Шаг громкости", "Volume step") + $"  {data.WheelFor(name).Step}%";
        Activate.Content = name == active ? T("Выключить в Windows", "Disable in Windows") : T("Включить в Windows", "Enable in Windows");
        Default.Content = T("Основной профиль", "Default profile");
        Default.IsChecked = data.BaseProfile == name;
        AutoTitle.Text = T("Автопереключение в Windows", "Switch automatically in Windows");
        var selected = Applications.SelectedItem;
        Applications.ItemsSource = data.Apps.Where(a => a.Profile == name).Select(a => a.Path).ToArray();
        Applications.SelectedItem = selected;
        if (Applications.SelectedIndex < 0) Applications.SelectedIndex = 0;
        AddApp.Content = T("+ Добавить", "+ Add");
        RemoveApp.Content = T("Убрать", "Remove");
        RemoveApp.IsEnabled = Applications.Items.Count != 0;
    }
}
