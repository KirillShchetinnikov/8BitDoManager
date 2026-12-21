using BitDo.Devices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class BackupsView
{
    private readonly Dictionary<Change, (CheckBox Choice, TextBlock Result)> choices = [];

    private void BuildRows(KeyboardState saved, BackupComparison diff)
    {
        bool preview = diff.CanPreview && diff.Changes.Count > 0;
        ResultColumn.Width = preview ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        List<Change> fields = [new(Field.Profile), new(Field.Lock, 1), new(Field.Lock, 2), new(Field.Lock, 4), new(Field.Macros)];
        foreach (var key in saved.Assignments.Concat(live?.State.Assignments ?? []).Select(a => a.Key).Distinct().Order())
            fields.Add(new(Field.Assignment, key));
        for (int bit = 8; bit <= 128; bit <<= 1)
            if (((saved.Locks | (live?.State.Locks ?? 0)) & bit) != 0) fields.Add(new(Field.Lock, (byte)bit));

        foreach (var field in fields.OrderByDescending(diff.Changes.Contains))
        {
            bool changed = diff.Changes.Contains(field);
            var row = new Grid { Margin = new Thickness(18, 8, 4, 8), MinHeight = 28 };
            row.ColumnDefinitions.Add(new() { Width = new(1.16, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = ResultColumn.Width });

            string label = field.Field switch
            {
                Field.Profile => T("Профиль", "Profile"),
                Field.Lock => T("Блокировка ", "Lock ") + ui.Locks(field.Id),
                Field.Macros => T("Макросы", "Macros"),
                _ => Keys108.Name(field.Id)
            };
            var title = Cell(row, 0, label);
            title.FontWeight = FontWeights.SemiBold;
            Cell(row, 1, live == null ? "—" : Format(field, live.State));
            Cell(row, 2, Format(field, saved));
            if (changed) title.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
            if (preview)
            {
                var result = Cell(row, 3, Format(field, live!.State));
                if (changed)
                {
                    row.Children.Remove(title);
                    var choice = new CheckBox { VerticalAlignment = VerticalAlignment.Center, Content = title,
                        VerticalContentAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand };
                    AutomationProperties.SetName(choice, label);
                    row.Children.Add(choice);
                    choice.Click += (_, _) => UpdatePreview();
                    choices.Add(field, (choice, result));
                }
            }

            var border = new Border { Child = row, BorderThickness = new Thickness(0, 1, 0, 0) };
            border.SetResourceReference(Border.BorderBrushProperty, "Line");
            if (changed) border.SetResourceReference(BackgroundProperty, "Tint");
            Rows.Children.Add(border);
        }
    }

    private static TextBlock Cell(Grid row, int column, string text)
    {
        var cell = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        Grid.SetColumn(cell, column);
        row.Children.Add(cell);
        return cell;
    }

    private string Format(Change field, KeyboardState state) =>
        field.Field == Field.Macros ? state.MacroKeys.Count == 0 ? T("Нет", "None") :
            state.MacroData != null ? string.Join(", ", state.MacroData.OrderBy(m => m.Key)
                .Select(m => $"{Keys108.Name(m.Key)} · {m.Name} ({m.Count})")) :
            string.Join(", ", state.MacroKeys.Order().Select(Keys108.Name))
            : Format(field, new ProfilePreview(state.Profile, state.Locks, state.Assignments));

    private string Format(Change field, ProfilePreview profile)
    {
        if (field.Field == Field.Profile) return profile.Profile.Length == 0 ? T("Без имени", "Unnamed") : profile.Profile;
        if (field.Field == Field.Lock) return (profile.Locks & field.Id) != 0 ? T("Вкл.", "On") : T("Выкл.", "Off");
        var value = profile.Assignments.SingleOrDefault(a => a.Key == field.Id);
        if (value == null && !Keys108.Buttons.Contains(field.Id)) return T("Стандартное", "Default");
        return ui.Describe(value) + (value == null ? "" : "\n" + value.Hex);
    }

    private void ToggleAll(object sender, RoutedEventArgs e)
    {
        bool check = choices.Values.Any(c => c.Choice.IsChecked != true);
        foreach (var item in choices.Values) item.Choice.IsChecked = check;
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        UpdateActions();
        if (comparison == null) return;
        int count = comparison.Changes.Count;
        Summary.Text = live == null ? T("Содержимое копии", "Backup contents") :
            count == 0 ? T("Различий нет", "No differences") : T($"Различий — {count}", $"Differences — {count}");
        if (choices.Count == 0) return;
        var selected = choices.Where(entry => entry.Value.Choice.IsChecked == true).Select(entry => entry.Key).ToArray();
        var result = comparison.Preview(selected);
        Summary.Text += T($"   ·   Выбрано {selected.Length}", $"   ·   Selected {selected.Length}");
        SelectAll.Content = selected.Length == count ? T("Снять выбор", "Clear selection") : T("Выбрать всё", "Select all");
        foreach (var (key, item) in choices)
        {
            item.Result.Text = Format(key, result);
            item.Result.FontWeight = item.Choice.IsChecked == true ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }
}
