using BitDo.Manager;
using System.Windows;
using System.Windows.Media;

internal static partial class Program
{
    private static void DpiChecks()
    {
        App.ConfigureRendering();
        foreach (var scale in new[] {1.0, 1.25, 1.5, 2.0})
        foreach (var english in new[] { false, true })
        {
            var prefs = new Preferences(English: english, Dark: english);
            var main = new MainWindow(prefs, () => [], (_, _) => throw new Exception(), save: _ => { });
            var area = new Size(1920 / scale, 1080 / scale - 48);
            var root = main.Root;
            VisualTreeHelper.SetRootDpi(root, new DpiScale(scale, scale));
            root.Measure(area);
            root.Arrange(new Rect(area));
            root.UpdateLayout();
            Verify(main.MinHeight <= area.Height && main.MinWidth <= area.Width &&
                root.ActualWidth <= area.Width + 1 && root.ActualHeight <= area.Height + 1 &&
                main.RefreshButton.ActualWidth > 0 && main.CloseButton.ActualHeight > 0 &&
                main.Workspace.ActualHeight > 200 && main.Footer.TranslatePoint(new Point(main.Footer.ActualWidth, 0), root).X <= area.Width + 1,
                $"1920x1080 at {scale:P0}, English={english}, usable workspace");
            var macro = new MacroWindow(main, new Presentation(english), ["Default"], "");
            var content = (FrameworkElement)macro.Content;
            var size = new Size(macro.Width - 16, Math.Min(macro.Height, area.Height) - 40);
            VisualTreeHelper.SetRootDpi(content, new DpiScale(scale, scale));
            content.Measure(size);
            content.Arrange(new Rect(size));
            content.UpdateLayout();
            Verify(macro.MinHeight <= area.Height && macro.Apply.ActualHeight > 0 &&
                macro.Apply.TranslatePoint(new Point(0, macro.Apply.ActualHeight), content).Y <= size.Height + 1 &&
                macro.Rows.ActualHeight > 24, "macro rows and confirmation fit");
            macro.Close();
            var actions = new ActionsWindow(main, new Presentation(english), ActionSettings.Empty,
                new ActionStore("unused"), [], 13, false, false);
            var maintenance = new MaintenanceWindow(main, prefs, new ManagerLog(".tools"));
            foreach (var (dialog, button) in new (Window, FrameworkElement)[]
                { (actions, actions.Confirm), (maintenance, maintenance.Confirm) })
            {
                var panel = (FrameworkElement)dialog.Content;
                VisualTreeHelper.SetRootDpi(panel, new DpiScale(scale, scale));
                var bounds = new Size(dialog.Width - 16, Math.Min(dialog.Height, area.Height) - 40);
                panel.Measure(bounds);
                panel.Arrange(new Rect(bounds));
                panel.UpdateLayout();
                Verify(dialog.MinHeight <= area.Height && button.ActualHeight > 0 &&
                    button.TranslatePoint(new Point(0, button.ActualHeight), panel).Y <= bounds.Height + 1,
                    $"{dialog.Title} save button fits");
                dialog.Close();
            }
            main.Close();
        }
    }
}
