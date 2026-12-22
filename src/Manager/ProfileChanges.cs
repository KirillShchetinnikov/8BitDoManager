using BitDo.Devices;
using System.Windows;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class MainWindow
{
    private string? DisplayWindowsName => localName ?? (LayoutView.WindowsMode.IsChecked == true ? windowsName : null);

    private string GestureLabel(ButtonGesture gesture)
    {
        string key = SoftwareSession.Name(gesture.Key);
        return gesture.Press switch
        {
            Press.Layer => key + " + " + Keys108.Name((byte)gesture.Other),
            Press.Chord => key + " + " + SoftwareSession.Name(gesture.Other),
            _ => key + " · " + T("Одиночное|Двойное|Длительное|Удержание|Отпускание",
                "Single|Double|Long press|Hold|Release").Split('|')[(int)gesture.Press]
        };
    }

    private string ActionLabelFor(SoftwareAction? action)
    {
        if (action == null) return "—";
        // Never put credentials, webhook URLs or command lines on a summary card.
        return action.Kind == ActionKind.Keys ? action.Value :
            T("Клавиши|Приложение|Файл или папка|Сайт|Команда Windows|Вставка текста|Окно|Воспроизведение|Микрофон|Аудиоустройства|Макрос|Переключить профиль|Home Assistant",
              "Keystroke|Application|File or folder|Website|Windows command|Insert text|Window|Playback|Microphone|Audio devices|Macro|Switch profile|Home Assistant")
            .Split('|')[(int)action.Kind];
    }

    private void DrawWindowsRows()
    {
        WindowsRows.Items.Clear();
        if (DisplayWindowsName is not string name) return;
        foreach (var rule in library.Rules.Where(r => r.Profile == name))
        {
            var button = new Button
            {
                Content = $"Windows    ·    {GestureLabel(rule.Gesture)}    →    {ActionLabelFor(rule.Action)}",
                Margin = new Thickness(6, 2, 6, 2)
            };
            button.Click += (_, _) =>
            {
                LayoutView.WindowsMode.IsChecked = true;
                LayoutView.SelectKey(Keys108.Buttons[rule.Gesture.Key - 13]);
                bindings?.SelectBinding(rule.Gesture);
                LayoutView.WindowsPanel.BringIntoView();
            };
            WindowsRows.Items.Add(button);
        }
    }

    private IEnumerable<(string Label, Action Undo)> ProfileChanges()
    {
        if (localName is string name && pendingHardware.TryGetValue(name, out var pending))
        {
            var saved = library.Hardware[name];
            if (pending.Locks != saved.Locks)
                yield return ($"{T("Блокировки", "Locks")} · {ui.Locks(saved.Locks)} → {ui.Locks(pending.Locks)}",
                    () => StageHardware(name, pending with { Locks = saved.Locks }));
            if (!(saved.MacroData ?? []).SequenceEqual(pending.MacroData ?? []))
                yield return (T("Макросы", "Macros") + $" · {saved.MacroKeys.Count} → {pending.MacroKeys.Count}",
                    () => StageHardware(name, pending with { MacroKeys = saved.MacroKeys, MacroData = saved.MacroData }));
        }
        if (DisplayWindowsName is not string profile || !windowsEdits.TryGetValue(profile, out var draft)) yield break;
        var before = library.Rules.Where(r => r.Profile == profile).ToDictionary(r => r.Gesture);
        var after = draft.Rules.ToDictionary(r => r.Gesture);
        foreach (var gesture in before.Keys.Union(after.Keys))
        {
            var old = before.GetValueOrDefault(gesture);
            var change = after.GetValueOrDefault(gesture);
            if (old == change) continue;
            yield return ($"{GestureLabel(gesture)} · {ActionLabelFor(old?.Action)} → {ActionLabelFor(change?.Action)}", () =>
            {
                var rules = draft.Rules.Where(r => r.Gesture != gesture).ToList();
                if (old != null) rules.Add(old);
                StageWindows(profile, rules.ToArray(), draft.Wheel);
            });
        }
        var wheel = library.WheelFor(profile);
        if (!SameWheel(wheel, draft.Wheel))
            yield return (T("Колесо громкости", "Volume wheel") + $" · {wheel.Step}% → {draft.Wheel.Step}%",
                () => StageWindows(profile, draft.Rules, wheel));
    }

    private static bool SameWheel(WheelOptions a, WheelOptions b) =>
        a.Step == b.Step && a.Reverse == b.Reverse && a.Targets.SequenceEqual(b.Targets);

    private void StageWindows(string name, Rule[] rules, WheelOptions wheelOptions)
    {
        var saved = library.Rules.Where(r => r.Profile == name).ToHashSet();
        if (saved.SetEquals(rules) && SameWheel(library.WheelFor(name), wheelOptions)) windowsEdits.Remove(name);
        else windowsEdits[name] = new(rules, wheelOptions);
    }

    private void StageHardware(string name, KeyboardState next)
    {
        var original = library.Hardware[name];
        if (next.Locks == original.Locks && (next.MacroData ?? []).SequenceEqual(original.MacroData ?? []))
            pendingHardware.Remove(name);
        else pendingHardware[name] = next;
    }
}
