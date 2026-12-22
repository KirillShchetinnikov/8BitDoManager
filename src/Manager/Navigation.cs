using BitDo.Devices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace BitDo.Manager;

public partial class MainWindow
{
    private static Visibility Visible(bool show) => show ? Visibility.Visible : Visibility.Collapsed;
    private void SelectMapping(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: Row row } && LayoutView.Keys.ContainsKey(row.Id))
        {
            LayoutView.Hardware.IsChecked = true;
            LayoutView.SelectKey(row.Id);
            LayoutView.Editor.BringIntoView();
        }
    }

    private void ShowRows(object sender, RoutedEventArgs e)
    {
        Summary.IsExpanded = true;
        MapPanel.Visibility = Visible(sender == MapTab);
        DraftPanel.Visibility = Visible(sender == DraftTab);
        RenderDraft();
    }

    private void SetupPages()
    {
        KeyTabs.Visibility = ProfileTabs.Visibility = Visibility.Collapsed;
        ((Panel)EditorBottom.Parent).Children.Remove(EditorBottom);
        LayoutView.Bottom.Content = EditorBottom;
        EditorBottom.Visibility = Visibility.Visible;
        ((Panel)Appearance.Parent).Children.Remove(Appearance);
        Appearance.Visibility = Visibility.Visible;
        foreach (var button in new[] { LayoutView.WinLock, LayoutView.TabLock, LayoutView.F4Lock })
        {
            LayoutView.LockButtons.Children.Remove(button);
            button.Template = (ControlTemplate)Resources["LockSwitch"];
            button.Height = double.NaN;
            button.Margin = new Thickness(0, 6, 0, 6);
            LockList.Children.Add(button);
        }
    }

    private bool compact;

    private async void Navigate(object sender, RoutedEventArgs e)
    {
        if (writing) return;
        if (sender == KeyboardButton)
        {
            localName = state != null || bluetooth != null ? null : lastLocal ?? library.Profiles.FirstOrDefault();
        }
        bool keyboard = sender == KeyboardButton || sender == AssignmentsButton || sender == LocksTabButton || sender == DiagnosticsButton;
        KeyTabs.Visibility = Visible(keyboard);
        ProfileTabs.Visibility = Visible(sender == ProfilesButton || sender == LibraryButton || sender == BackupsButton);
        LockPage.Visibility = Visible(sender == LocksTabButton);
        SettingsPage.Visibility = Visible(sender == ServiceButton);
        if (sender == ServiceButton) ShowSettings();
        Diagnostics.Visibility = sender == DiagnosticsButton ? Visibility.Visible : Visibility.Collapsed;
        DevicePanel.Visibility = sender == DeviceButton ? Visibility.Visible : Visibility.Collapsed;
        LayoutView.Visibility = sender == KeyboardButton || sender == AssignmentsButton ? Visibility.Visible : Visibility.Collapsed;
        Profiles.Visibility = sender == ProfilesButton || sender == LibraryButton ? Visibility.Visible : Visibility.Collapsed;
        Backups.Visibility = sender == BackupsButton ? Visibility.Visible : Visibility.Collapsed;
        Render();
        if (sender == BackupsButton && history != null) await Backups.ReloadAsync(history, lifetime.Token);
    }

    private void Resize(object sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 1040;
        if (compact == narrow) return;
        compact = narrow;
        DockPanel.SetDock(Sidebar, narrow ? Dock.Top : Dock.Left);
        Sidebar.Width = narrow ? double.NaN : 248;
        Sidebar.Padding = narrow ? new Thickness(10, 4, 10, 4) : new Thickness(16);
        Workspace.Margin = narrow ? new Thickness(16, 7, 16, 7) : new Thickness(24, 21, 24, 21);
        Navigation.Orientation = narrow ? Orientation.Horizontal : Orientation.Vertical;
        Grid.SetRow(Footer, narrow ? 0 : 2);
        Grid.SetColumn(Footer, narrow ? 1 : 0);
        Grid.SetColumnSpan(Navigation, narrow ? 1 : 2);
        Grid.SetColumnSpan(Footer, narrow ? 1 : 2);
        RenderNavigation();
    }

    private void RenderNavigation()
    {
        void Tab(Button button, FrameworkElement panel, string label)
        {
            bool active = panel.Visibility == Visibility.Visible;
            button.Content = label;
            button.FontSize = compact ? 13 : 15;
            button.Foreground = RetroArt.Paint(active ? "#302C31" : "#CEC9C4");
            button.Background = active ? RetroArt.Paint("#F4E9D4") : Brushes.Transparent;
        }
        HomeTitle.Text = T("Устройство", "Device");
        WindowsTitle.Text = T("Действия Windows", "Windows actions");
        Tab(ServiceButton, SettingsPage, T("Настройки", "Settings"));
        void Page(Button button, FrameworkElement page, string title)
        {
            var active = page.Visibility == Visibility.Visible;
            button.Content = title;
            button.SetResourceReference(BackgroundProperty, active ? "Accent" : "Card");
            button.SetResourceReference(ForegroundProperty, active ? "OnAccent" : "Ink");
        }
        Page(DiagnosticsButton, Diagnostics, T("Проверка клавиш", "Key test"));
        Page(AssignmentsButton, LayoutView, T("Назначения", "Assignments"));
        Page(LocksTabButton, LockPage, T("Блокировки", "Locks") + $" ({System.Numerics.BitOperations.PopCount((uint)(EditorState?.Locks ?? 0))})");
        Page(LibraryButton, Profiles, T("Мои профили", "My profiles"));
        Page(BackupsButton, Backups, T("История изменений", "Change history"));
        Tab(DeviceButton, DevicePanel, T("Устройство", "Device"));
        Tab(KeyboardButton, KeyTabs, T("Клавиатура", "Keyboard"));
        Tab(ProfilesButton, ProfileTabs, T("Профили", "Profiles"));
        ProfilesButton.IsEnabled = true;

        BackupsButton.IsEnabled = history != null;
        RenderDraft();
    }

    private void RenderDraft()
    {
        RenderUsb();
        RenderSource();
        var extra = ProfileChanges().ToArray();
        int count = LayoutView.Changes.Count + extra.Length;
        DrawWindowsRows();
        DraftTitle.Text = T("Черновик", "Draft");
        DraftCount.Text = count.ToString();
        DraftTitle.ToolTip = T("Изменения только в памяти приложения", "Preview in app memory only");
        MapTab.Content = T("Назначения", "Assignments");
        DraftTab.Content = T("Черновик", "Draft") + $" ({count})";
        DraftTab.Visibility = Visible(count > 0);
        bool draftSelected = count > 0 && MapPanel.Visibility == Visibility.Collapsed;
        MapTab.SetResourceReference(BackgroundProperty, draftSelected ? "Page" : "Tint");
        DraftTab.SetResourceReference(BackgroundProperty, draftSelected ? "Tint" : "Page");
        if (count == 0) MapPanel.Visibility = Visibility.Visible;
        DraftPanel.Visibility = Visible(count > 0 && MapPanel.Visibility != Visibility.Visible);
        ClearDraft.Content = T("↶  Отменить все", "↶  Undo all");
        ClearDraft.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        DraftItems.Children.Clear();
        if (count == 0)
        {
            DraftItems.Children.Add(new TextBlock
            {
                Text = T("Пока нет изменений", "No changes yet"), FontSize = 14,
                Foreground = RetroArt.Paint("#BCB7B5"), Margin = new Thickness(7)
            });
        }
        foreach (var (id, value) in LayoutView.Changes)
        {
            bool active = LayoutView.Selected == id;
            var panel = new DockPanel
            {
                Width = compact ? 340 : 390, Height = 44, Margin = new Thickness(0, 0, 0, 2)
            };
            var cancel = new Button
            {
                Content = "\uE7A7", Style = (Style)Resources["SideButton"], Width = 31,
                FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14, Padding = new Thickness(0),
                Background = Brushes.Transparent, Foreground = RetroArt.Paint("#CEC9C4"),
                ToolTip = T("Отменить изменение", "Undo change") + " · " + Keys108.Name(id)
            };
            AutomationProperties.SetName(cancel, (string)cancel.ToolTip);
            cancel.Click += (_, _) => LayoutView.Revert(id);
            DockPanel.SetDock(cancel, Dock.Right);
            panel.Children.Add(cancel);
            string label = $"{Keys108.Name(id)} → {value.Shortcut}";
            string detail = label;
            if (LayoutView.PlanFor(id) is { } plan && !plan.Original.MacroKeys.Contains(id))
            {
                string Describe(Assignment? assignment) => assignment == null && !Keys108.Buttons.Contains(id)
                    ? T("По умолчанию", "Default") : ui.Describe(assignment);
                if (plan.After == null) label = $"{Keys108.Name(id)} → {Describe(null)}";
                detail = $"{Keys108.Name(id)} · {Describe(plan.Before)} → {Describe(plan.After)}";
            }
            if (localName != null && EditorState != null)
            {
                string before = ui.Describe(EditorState.Assignments.FirstOrDefault(a => a.Key == id));
                detail = $"{Keys108.Name(id)} · {before} → {value.Shortcut}";
            }
            var select = new Button
            {
                Style = (Style)Resources["SideButton"], Padding = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent, Foreground = RetroArt.Paint(active ? "#FFC581" : "#FFF4E4"),
                Content = new TextBlock
                {
                    Text = detail, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = compact ? 294 : 340,
                    FontSize = compact ? 13 : 14,
                    Foreground = RetroArt.Paint(active ? "#FFC581" : "#FFF4E4")
                },
                ToolTip = detail, FontSize = compact ? 13 : 14
            };
            AutomationProperties.SetName(select, detail);
            select.Click += (_, _) =>
            {
                if (LayoutView.Visibility != Visibility.Visible) Navigate(KeyboardButton, new RoutedEventArgs());
                LayoutView.SelectKey(id);
            };
            panel.Children.Add(select);
            DraftItems.Children.Add(new Border
            {
                Child = panel, CornerRadius = new CornerRadius(8),
                Background = active ? RetroArt.Paint("#433E42") : Brushes.Transparent
            });
        }
        foreach (var (label, undo) in extra)
        {
            var row = new DockPanel { Margin = new Thickness(6), Width = 380 };
            var cancel = new Button { Content = T("Отменить", "Undo") };
            cancel.Click += (_, _) => { undo(); ResetBindings(); Render(); };
            DockPanel.SetDock(cancel, Dock.Right);
            row.Children.Add(cancel);
            row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White });
            DraftItems.Children.Add(row);
        }
    }

    private void ClearEdits(object sender, RoutedEventArgs e)
    {
        if (localName is string name) DiscardLocal(name);
        else if (LayoutView.WindowsMode.IsChecked == true && BindingName is string selected)
        {
            windowsEdits.Remove(selected);
            ResetBindings();
        }
        LayoutView.Revert(null);
        Render();
    }
}
