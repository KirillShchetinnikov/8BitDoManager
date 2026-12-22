using BitDo.Devices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace BitDo.Manager;

public partial class KeyboardView : UserControl
{
    private sealed record Choice(string Name, string Shortcut, DraftAction Action);
    private readonly Dictionary<int, KeyButton> keys = [];
    internal KeyboardDraft draft = new();
    internal Func<int, bool>? PickLayer;
    private static readonly byte[] ComboKeys = Keys108.Remappable.Where(key => key < 0xE0)
        .Concat(Enumerable.Range(0x68, 12).Select(i => (byte)i)).ToArray();
    private Presentation ui = new(false);
    private KeyboardState? state;
    private KeyboardState? displayed;
    private bool bluetooth;
    private int selected = Keys108.SuperA;
    internal IReadOnlyDictionary<int, KeyButton> Keys => keys;
    internal IReadOnlyDictionary<byte, DraftAction> Changes => draft.Changes;
    internal KeyMappingPlan? PlanFor(byte key) => state == null ? null : draft.PlanFor(key);
    internal KeyMappingPlan? SuperA => PlanFor(Keys108.SuperA);
    internal int Selected => selected;
    internal event Action? Changed;

    public KeyboardView()
    {
        InitializeComponent();
        Modifier.ItemsSource = Enumerable.Range(0xE0, 8).Select(i => Keys108.Usage((byte)i)).ToArray();
        ComboKey.ItemsSource = ComboKeys.Select(Keys108.Usage).ToArray();
        Modifier.SelectedIndex = ComboKey.SelectedIndex = 0;
        Board.Children.Add(new Housing(false) { Width = Board.Width, Height = Board.Height });
        Pads.Children.Add(new Housing(true) { Width = Pads.Width, Height = Pads.Height });
        foreach (var cap in RetroLayout.Board.Concat(RetroLayout.External))
        {
            var button = new KeyButton(cap);
            keys.Add(cap.Id, button);
            var canvas = cap.External ? Pads : Board;
            canvas.Children.Add(button);
            button.Click += (_, _) => { if (PickLayer?.Invoke(cap.Id) != true) SelectKey(cap.Id); };
        }
        Actions.Checked += (_, _) => Render();
        Legends.Checked += (_, _) => Render();
        SizeChanged += (_, _) =>
        {
            Legend.Visibility = ActualWidth >= 950 ? Visibility.Visible : Visibility.Collapsed;
            ChoiceIcon.Visibility = ActualWidth >= 895 ? Visibility.Visible : Visibility.Collapsed;
            bool tight = ActualHeight < 700;
            Header.Margin = new Thickness(0, 0, 0, tight ? 7 : 17);
            Fold.Margin = tight ? new Thickness(0, 3, 0, 1) : new Thickness(0, 11, 0, 5);
            Fold.Height = tight ? 32 : 40;
            Editor.Margin = new Thickness(0, tight ? 6 : 17, 0, 0);
            Editor.Padding = new Thickness(16, tight ? 7 : 16, 16, tight ? 7 : 16);
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) { Options.IsOpen = false; ReleaseKeys(); } };
    }

    private string T(string ru, string en) => ui.T(ru, en);

    internal void BeginReading()
    {
        state = null;
        SaveKey.IsEnabled = RestoreUsb.IsEnabled = WinLock.IsEnabled = TabLock.IsEnabled = F4Lock.IsEnabled = false;
        Options.IsOpen = false;
        Choose.IsEnabled = false;
        ReleaseKeys();
    }

    internal bool SetContext(Presentation presentation, HidDevice? device, KeyboardState? current,
        bool busy, bool collapsed, string status, BluetoothInfo? info, KeyboardState? cached)
    {
        ui = presentation;
        state = busy ? null : current;
        bluetooth = info != null;
        displayed = bluetooth ? cached : current;
        bool discarded = !busy && draft.Update(device, current);
        if (state == null) { Options.IsOpen = false; ReleaseKeys(); }
        Connection.Text = bluetooth ? "Bluetooth" : current == null ? status :
            device?.IsReceiver == true ? T("2,4 ГГц", "2.4 GHz") : "USB";
        Connection.ToolTip = status;
        Connection.Foreground = Signal.Fill = (Brush)FindResource(current != null || bluetooth ? "Online" : "Muted");
        SelectedLabel.Text = T("Выбрана", "Selected");
        PressedLabel.Text = T("Нажата", "Pressed");
        EditedLabel.Text = T("Изменена", "Changed");
        Legends.Content = T("Клавиши", "Keys");
        Actions.Content = T("Назначения", "Assignments");
        ExternalTitle.Text = T("Внешние кнопки", "External buttons");
        Chevron.Text = collapsed ? "\uE70D" : "\uE70E";
        Modules.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Fold.ToolTip = collapsed ? T("Развернуть K1–K8", "Expand K1–K8") : T("Свернуть K1–K8", "Collapse K1–K8");
        AutomationProperties.SetName(Fold, (string)Fold.ToolTip);
        CurrentLabel.Text = draft.Local ? T("В профиле", "In profile") : bluetooth && displayed != null ? T("В кеше", "Cached") : T("На клавиатуре", "On keyboard");
        Undo.Content = T("↶  Отменить", "↶  Undo");
        AddCombo.Content = T("Выбрать", "Choose");
        AutomationProperties.SetName(Modifier, T("Модификатор", "Modifier"));
        AutomationProperties.SetName(ComboKey, T("Вторая клавиша", "Second key"));
        Choices.ItemsSource = DraftAction.Choices.Select(a => new Choice(a.Title(ui), a.Shortcut, a)).ToArray();
        Render();
        return discarded;
    }

    private void Render()
    {
        var mapped = displayed == null ? new Dictionary<byte, string>() :
            ui.Rows(displayed, false).ToDictionary(row => row.Id, row => row.Action);
        foreach (var (id, button) in keys)
        {
            var cap = button.Cap;
            byte code = cap.Editable ? (byte)id : (byte)0;
            var edit = Changes.GetValueOrDefault(code);
            var value = mapped.GetValueOrDefault(code);
            string original = !cap.Editable ? T("Служебная клавиша", "Fixed key") :
                displayed != null ? value ?? cap.Name :
                bluetooth ? T("Нужен USB или 2,4 ГГц", "Use USB or 2.4 GHz") : T("Нет данных", "No data");
            string description = $"{cap.Name} · {original}" + (edit == null ? "" : $" → {edit.Shortcut}");
            string? caption = edit?.Shortcut ?? value;
            if (caption == T("Не назначено", "Unassigned")) caption = cap.External ? null : "—";
            if (!cap.External && Actions.IsChecked != true) caption = null;
            button.Update(selected == id, edit != null, caption, description);
            if (selected != id) continue;

            Thumbnail.Text = cap.Legend.Length is > 0 and <= 3 ? cap.Legend : "⌨";
            KeyName.Text = cap.Name;
            KeyCode.Text = cap.Editable ? $"HID 0x{code:X2}" : "Retro 108";
            Actual.Text = original;
            Actual.ToolTip = description;
            Choose.IsEnabled = cap.Editable && state != null && (!draft.Local || !state.MacroKeys.Contains(code));
            ChoiceIcon.Text = edit == null ? "\uE70F" : "\uE765";
            var plan = PlanFor(code);
            DraftLabel.Text = plan == null ? T("В черновике", "Draft") : plan.UsbTested
                ? T("Черновик · проверено по USB", "Draft · USB tested")
                : plan.ReadbackTested ? T("Черновик · проверена запись", "Draft · write tested")
                : T("Черновик · без проверки USB", "Draft · USB untested");
            ChoiceText.Text = !Choose.IsEnabled ? "—" : plan is { After: null }
                ? T("По умолчанию", "Default") : edit?.Title(ui) ?? T("Выбрать действие", "Choose action");
            ShortcutBox.Visibility = edit == null ? Visibility.Collapsed : Visibility.Visible;
            Shortcut.Text = edit?.Shortcut;
            Choose.ToolTip = ChoiceText.Text + (edit == null ? "" : " · " + edit.Shortcut);
            AutomationProperties.SetName(Choose, (string)Choose.ToolTip);
            Undo.IsEnabled = edit != null;
        }
    }

    internal void SelectKey(int id)
    {
        selected = id;
        Render();
        Changed?.Invoke();
    }

    internal void ReleaseKeys()
    {
        foreach (var key in keys.Values) key.SetHeld(false);
    }

    private void OpenChoices(object sender, RoutedEventArgs e)
    {
        if (!Choose.IsEnabled) return;
        var action = Changes.GetValueOrDefault((byte)selected);
        if (action is { Type: 7 } && (byte)action.Usage is >= 0xE0 and <= 0xE7)
        {
            Modifier.SelectedIndex = (byte)action.Usage - 0xE0;
            ComboKey.SelectedIndex = Array.IndexOf(ComboKeys, (byte)(action.Usage >> 8));
        }
        Choices.SelectedItem = Choices.Items.Cast<Choice>().FirstOrDefault(item => item.Action == action) ?? Choices.Items[0];
        Options.IsOpen = true;
        Choices.ScrollIntoView(Choices.SelectedItem);
        Choices.UpdateLayout();
        (Choices.ItemContainerGenerator.ContainerFromIndex(Choices.SelectedIndex) as ListBoxItem)?.Focus();
    }

    private void ChooseItem(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBoxItem { DataContext: Choice item }) Apply(item);
    }

    internal void Accept(KeyboardState verified) => draft.Accept(verified);

    private void ApplyCombo(object sender, RoutedEventArgs e)
    {
        if (Modifier.SelectedIndex < 0 || ComboKey.SelectedIndex < 0) return;
        var action = DraftAction.Combo((byte)(0xE0 + Modifier.SelectedIndex), ComboKeys[ComboKey.SelectedIndex]);
        Apply(new Choice(action.Title(ui), action.Shortcut, action));
    }

    private void ChoiceKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Options.IsOpen = false; Choose.Focus(); }
        else if (e.Key is Key.Enter or Key.Space && Choices.SelectedItem is Choice choice) Apply(choice);
        else return;
        e.Handled = true;
    }

    private void Apply(Choice item)
    {
        Options.IsOpen = false;
        if (!Choose.IsEnabled || state == null) return;
        draft.Set((byte)selected, item.Action);
        Choose.Focus();
        Render();
        Changed?.Invoke();
        WriteHint.BringIntoView();
    }

    private void UndoSelected(object sender, RoutedEventArgs e)
    {
        if (keys[selected].Cap.Editable) Revert((byte)selected);
    }

    internal void Revert(byte? code)
    {
        if (code.HasValue) draft.Set(code.Value, null);
        else draft.Clear();
        Render();
        Changed?.Invoke();
    }
}
