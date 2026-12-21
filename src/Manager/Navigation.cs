using BitDo.Devices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace BitDo.Manager;

public partial class MainWindow
{
    private bool compact;

    private async void Navigate(object sender, RoutedEventArgs e)
    {
        Diagnostics.Visibility = sender == DiagnosticsButton ? Visibility.Visible : Visibility.Collapsed;
        DevicePanel.Visibility = sender == DeviceButton ? Visibility.Visible : Visibility.Collapsed;
        LayoutView.Visibility = sender == KeyboardButton ? Visibility.Visible : Visibility.Collapsed;
        Profiles.Visibility = sender == ProfilesButton ? Visibility.Visible : Visibility.Collapsed;
        Backups.Visibility = sender == BackupsButton ? Visibility.Visible : Visibility.Collapsed;
        Render();
        if (sender == BackupsButton && history != null) await Backups.ReloadAsync(history, lifetime.Token);
        if (sender == ProfilesButton) await LoadProfilesAsync();
    }

    private Task LoadProfilesAsync() => profiles != null && history != null
        ? Profiles.ReloadAsync(profiles, history, Backups.External, lifetime.Token) : Task.CompletedTask;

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
        DraftPanel.Margin = narrow ? new Thickness(0) : new Thickness(0, 16, 0, 8);
        DraftPanel.Padding = narrow ? new Thickness(0, 3, 0, 0) : new Thickness(0, 13, 0, 0);
        DraftPanel.MaxHeight = narrow ? 53 : double.PositiveInfinity;
        DockPanel.SetDock(DraftHeading, narrow ? Dock.Left : Dock.Top);
        DockPanel.SetDock(ClearDraft, narrow ? Dock.Right : Dock.Bottom);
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
        Tab(DiagnosticsButton, Diagnostics, compact ? T("Тест", "Test") : T("Диагностика", "Diagnostics"));
        Tab(DeviceButton, DevicePanel, T("Устройство", "Device"));
        Tab(KeyboardButton, LayoutView, T("Клавиатура", "Keyboard"));
        Tab(ProfilesButton, Profiles, T("Профили", "Profiles"));
        ProfilesButton.IsEnabled = profiles != null && history != null;
        Tab(BackupsButton, Backups, T("Копии", "Backups"));
        BackupsButton.IsEnabled = history != null;
        RenderDraft();
    }

    private void RenderDraft()
    {
        RenderUsb();
        int count = LayoutView.Changes.Count;
        DraftTitle.Text = T("Черновик", "Draft");
        DraftCount.Text = count.ToString();
        DraftTitle.ToolTip = T("Изменения только в памяти приложения", "Preview in app memory only");
        DraftPanel.Visibility = compact && count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
                Width = compact ? 160 : 194, Height = 44, Margin = new Thickness(0, 0, 0, 2)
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
            var select = new Button
            {
                Style = (Style)Resources["SideButton"], Padding = new Thickness(2, 0, 2, 0),
                Background = Brushes.Transparent, Foreground = RetroArt.Paint(active ? "#FFC581" : "#FFF4E4"),
                Content = new TextBlock
                {
                    Text = label, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = compact ? 119 : 153,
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
    }

    private void ClearEdits(object sender, RoutedEventArgs e) => LayoutView.Revert(null);
}
