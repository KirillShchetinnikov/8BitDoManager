using BitDo.Devices;
using System.Windows;
using System.Windows.Controls;

namespace BitDo.Manager;

public partial class MainWindow
{
    private readonly UsbSettings? usb;
    private bool writing;
    private KeyMappingPlan? SelectedPlan => LayoutView.Selected is >= 0 and <= 255
        ? LayoutView.PlanFor((byte)LayoutView.Selected) : null;

    private bool UsbReady => !loading && !busy && !writing && usb != null && !MultipleKeyboards &&
        device != null && state != null && UsbSettings.Supported(device, state);

    private bool MacroReady => !loading && !busy && !writing && usb != null && !MultipleKeyboards &&
        device != null && state != null && UsbSettings.MacroSupported(device, state);

    private async Task EditUsbMacroAsync()
    {
        if (localName != null) { EditLocalMacro(localName); return; }
        if (!MacroReady || usb!.NeedsRecovery || state == null || editingActions) return;
        var snapshot = state;
        var connected = device;
        byte key = (byte)LayoutView.Selected;
        if (!Keys108.Buttons.Contains(key)) return;
        editingActions = true;
        ClearSwitcher();
        StopActions();
        UpdateLighting();
        try
        {
            var editor = new MacroWindow(this, ui, [], "", key, snapshot.MacroData?.SingleOrDefault(m => m.Key == key));
            if (editor.ShowDialog() == true && device == connected && state == snapshot && editor.Change != null)
                await ChangeUsbAsync(null, macroChange: editor.Change);
        }
        finally
        {
            editingActions = false;
            RefreshSwitcher();
            UpdateLighting();
        }
    }

    private async Task WriteProfileAsync(string name)
    {
        if (!library.Hardware.TryGetValue(name, out var target) || HasDraft(name)) return;
        bool Unchanged() => library.Hardware.GetValueOrDefault(name) == target && !HasDraft(name);
        await ApplySettingsAsync(name, target, null, Unchanged, async (connected, snapshot) =>
        {
            var stored = actionStore.Load().Hardware.GetValueOrDefault(name);
            if (System.Text.Json.JsonSerializer.Serialize(stored) != System.Text.Json.JsonSerializer.Serialize(target))
                throw new System.IO.InvalidDataException("Profile changed.");
            return await usb!.ApplyLocalAsync(connected, snapshot, target, lifetime.Token);
        });
    }

    private async Task RestoreSelectionAsync()
    {
        if (!Backups.RestoreSelected.IsEnabled || Backups.Selected is not { Copy: { } copy } entry) return;
        var selection = Backups.SelectedSettings;
        if (selection.Length == 0) return;
        await ApplySettingsAsync(System.IO.Path.GetFileName(entry.Path), copy.State, selection,
            () => Backups.Selected == entry && Backups.SelectedSettings.SequenceEqual(selection),
            async (connected, snapshot) => await usb!.ApplyProfileAsync(connected, snapshot,
                await BackupFile.OpenVerifiedAsync(entry.Path, copy, lifetime.Token), lifetime.Token, selection), copy);
    }

    private async Task ApplySettingsAsync(string name, KeyboardState target, Change[]? selection,
        Func<bool> stillSelected, Func<HidDevice, KeyboardState, Task<KeyboardState>> apply, Backup? source = null)
    {
        if (!UsbReady || usb!.NeedsRecovery || suspended || resumePending)
        {
            MessageBox.Show(this, T("Нужна одна Retro 108 по USB с именованным профилем без макросов и незавершённых операций.",
                "One USB Retro 108 with a named profile, no macros and no pending recovery is required."));
            return;
        }
        var connected = device!;
        var snapshot = state!;
        UsbChange[] changes;
        try { changes = source == null ? UsbSettings.PlanLocal(connected, snapshot, target) : UsbSettings.PlanProfile(connected, snapshot, source, selection); }
        catch (System.IO.InvalidDataException)
        {
            MessageBox.Show(this, T("Несовместимый профиль. Проверьте прошивку, макросы и назначения K1–K8.",
                "Incompatible profile. Check firmware, macros and K1–K8 mappings."));
            return;
        }
        if (changes.Length == 0)
        {
            MessageBox.Show(this, T("Назначения и блокировки уже совпадают.", "Mappings and locks already match."));
            return;
        }
        string Describe(UsbChange c) => c.Key == 0
            ? ui.Locks(c.LockBit) + " → " + ((target.Locks & c.LockBit) != 0 ? T("вкл.", "on") : T("выкл.", "off"))
            : Keys108.Name(c.Key) + " → " + (c.Action == null ? T("сброс", "reset") : ui.Describe(c.Action));
        var preview = new Window
        {
            Owner = this, Title = "8BitDo Manager", Width = 480, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            Background = Background, Foreground = Foreground
        };
        preview.Resources.MergedDictionaries.Add(Resources);
        var body = new StackPanel { Margin = new Thickness(18) };
        preview.Content = body;
        body.Children.Add(new TextBlock { Text = $"{name} → Retro 108 · {snapshot.Profile} ({changes.Length})", TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 240, Margin = new Thickness(0, 12, 0, 12), VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            Content = new TextBlock { Text = string.Join("\n", changes.Select(Describe)), TextWrapping = TextWrapping.Wrap }
        });
        string prompt =
            T("Применить назначения и блокировки? Имя клавиатуры сохранится. Перед каждым шагом создаётся копия. При сбое предыдущие шаги сохраняются, отмена доступна только для последнего. Погасите ♥ перед записью.",
              "Apply mappings and locks? The keyboard name stays unchanged. Each step creates a backup. Earlier steps persist on failure. Only the last step can be undone. Turn ♥ off before writing.");
        body.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var cancel = new Button { Content = T("Отмена", "Cancel"), IsCancel = true, IsDefault = true };
        var applyButton = new Button { Content = T("Применить", "Apply"), Margin = new Thickness(8, 0, 0, 0) };
        applyButton.Click += (_, _) => preview.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(applyButton);
        body.Children.Add(buttons);
        preview.Loaded += (_, _) => cancel.Focus();
        if (preview.ShowDialog() != true || !UsbReady || device != connected || state != snapshot ||
            !stillSelected() || usb.NeedsRecovery || suspended || resumePending) return;
        writing = loading = true;
        BeginReading();
        RenderUsb();
        string? failure = null;
        Backup? expected = null;
        try
        {
            if (suspended || resumePending || !stillSelected()) throw new System.IO.IOException("Selection changed.");
            var result = await Task.Run(() => apply(connected, snapshot));
            expected = Backup.Capture(connected, result, DateTimeOffset.UtcNow, true);
            AcceptDevice(result);
        }
        catch (Exception ex) when (ProfileError(ex) || ex is TimeoutException or System.ComponentModel.Win32Exception
            or ArgumentException or OperationCanceledException or NotSupportedException)
        {
            failure = ex.Message;
        }
        finally
        {
            writing = loading = false;
            await LoadAsync(true);
        }
        if (lifetime.IsCancellationRequested) return;
        if (failure == null && (device != connected || state == null || state.Profile != snapshot.Profile ||
            state.Firmware != snapshot.Firmware || current == null ||
            expected == null || new BackupComparison(current, expected).Changes.Count != 0))
            failure = T("Итоговая сверка не пройдена.", "Final verification failed.");
        MessageBox.Show(this, failure == null ? T("Назначения и блокировки проверены.", "Mappings and locks verified.") :
            T("Запись не подтверждена. Проверьте настройки и журнал восстановления. ", "Write unconfirmed. Check settings and recovery journal. ") + failure);
    }

    private void RenderUsb()
    {
        Backups.UpdateActions();
        bool ready = UsbReady;
        bool recovery = usb?.NeedsRecovery == true;
        bool available = ready && !recovery;
        var plan = SelectedPlan;
        var view = LayoutView;
        ReadOnlyLabel.Text = writing ? T("Проверка USB…", "Checking USB…") :
            recovery ? T("Восстановление", "Recovery") :
            MacroReady ? T("Запись по USB", "USB editing") : T("Только чтение", "Read only");
        view.SaveKey.Content = T("Сохранить клавишу", "Save key");
        view.SaveKey.IsEnabled = available && plan != null && UsbSettings.CanSave(plan);
        view.RestoreUsb.Content = recovery ? T("Восстановить", "Recover") : T("Вернуть последнее", "Undo last save");
        view.UsbMacro.Content = T("Макрос в клавиатуре…", "Keyboard macro…");
        view.UsbMacro.ToolTip = T("Выберите свободную Super A, Super B или K1–K8 либо клавишу с макросом.",
            "Select a free Super A, Super B or K1–K8, or a button with a macro.");
        view.UsbMacro.IsEnabled = MacroReady && !recovery && Keys108.Buttons.Contains((byte)view.Selected) &&
            !state!.Assignments.Any(a => a.Key == view.Selected) &&
            (state.MacroKeys.Count < 8 || state.MacroKeys.Contains((byte)view.Selected));
        view.RestoreUsb.IsEnabled = MacroReady && (recovery || usb!.CanUndo);
        view.LockTitle.Text = T("Блокировки", "Locks");
        void Lock(Button button, byte bit)
        {
            bool active = EditorState != null && (EditorState.Locks & bit) != 0;
            button.IsEnabled = available || localName != null;
            button.Tag = active ? "On" : "Off";
            button.Content = ui.Locks(bit);
            string hint = bit switch
            {
                1 => T("Меню «Пуск»", "Start menu"),
                2 => T("Переключение окон", "Switch windows"),
                _ => T("Закрытие окна", "Close window")
            };
            button.Content = $"{button.Content}    ·    {hint}    ·    " + (EditorState == null ? "—" :
                active ? T("Заблокировано", "Blocked") : T("Разрешено", "Allowed"));
            button.ToolTip = active ? T("Снять блокировку", "Unlock") : T("Заблокировать", "Lock");
            button.SetResourceReference(BackgroundProperty, active ? "Tint" : "Page");
            button.SetResourceReference(ForegroundProperty, active ? "Accent" : "Ink");
        }
        Lock(view.WinLock, 1);
        Lock(view.TabLock, 2);
        Lock(view.F4Lock, 4);
        view.WriteHint.Text = writing ? T("Проверяю копию и профиль. Не отключайте USB.", "Checking backup and profile. Keep USB connected.") :
            recovery ? T("Операция прервалась. Подключите ту же клавиатуру к прежнему порту, погасите ♥ и нажмите «Восстановить».",
                "Interrupted operation. Use the same keyboard and port, turn ♥ off and select Recover.") :
            !ready && MacroReady ? T("Для просмотра или удаления выберите кнопку с макросом и нажмите «Макрос в клавиатуре».",
                "Select a macro button and open Keyboard macro to view or remove it.") :
            !ready ? T("Для записи нужна одна Retro 108 по USB, прошивка 1.15 и именованный профиль без макросов с известными настройками.",
                "Saving requires one wired Retro 108, firmware 1.15 and a named profile with known settings and no macros.") :
            plan?.Key >= 234 ? T("Обычные назначения K1–K8 доступны только в черновике.", "K1–K8 mappings are draft only.") :
            plan != null && !view.SaveKey.IsEnabled ? T("Нельзя гарантировать возврат назначения.", "Cannot safely restore this mapping.") :
            T("Погасите ♥ перед записью. Сохраняется одна клавиша или блокировка. Для применения включите ♥.",
                "Turn ♥ off before saving one key or lock. Turn ♥ on to use the profile.");
        LockHint.Text = view.WriteHint.Text;
    }

    internal async Task ChangeUsbAsync(byte? bit, Func<string, bool>? confirm = null,
        Func<UsbChange?, Task<KeyboardState>>? simulate = null, UsbChange? macroChange = null)
    {
        if (localName != null)
        {
            if (bit is 1 or 2 or 4) ToggleLocalLock(localName, bit.Value);
            return;
        }
        bool Ready() => bit == null ? MacroReady : UsbReady;
        if (!Ready() || usb == null || state == null || device == null) return;
        var snapshot = state;
        var connected = device;
        UsbChange? change = null;
        string detail;
        if (macroChange?.Macro is { } macro)
        {
            if (usb.NeedsRecovery || bit != null) return;
            change = macroChange;
            detail = (change.RemoveMacro ? T("Удалить макрос", "Remove macro") : T("Записать макрос", "Write macro")) +
                $" · {Keys108.Name(macro.Key)} · {macro.Name} · {macro.Count} HID\n" +
                T("Запись макросов экспериментальная. Сброс смещения проверен только на имитации.",
                    "Macro writing is experimental. The offset reset has only been tested in simulation.");
        }
        else if (bit == null)
        {
            if (!usb.NeedsRecovery && !usb.CanUndo) return;
            detail = usb.NeedsRecovery
                ? T("Проверить и вернуть состояние до прерванной операции?", "Check and restore the state before the interruption?")
                : T("Вернуть настройку из копии перед последним сохранением?", "Restore the setting from before the last save?");
        }
        else if (usb.NeedsRecovery) return;
        else if (bit == 0)
        {
            var plan = SelectedPlan;
            if (plan == null || !UsbSettings.CanSave(plan)) return;
            change = new(plan.Key, plan.After);
            string Describe(Assignment? a) => a == null ? T("По умолчанию", "Default") : ui.Describe(a);
            detail = $"{Keys108.Name(plan.Key)} · {Describe(plan.Before)} → {Describe(plan.After)}";
            if (!plan.UsbTested && !plan.ReadbackTested)
                detail += T("\nЭтот переход не проверялся на устройстве.", "\nThis transition has not been tested on hardware.");
        }
        else
        {
            if (bit is not (1 or 2 or 4)) return;
            change = new(0, null, bit.Value);
            detail = ((snapshot.Locks & bit.Value) == 0 ? T("Заблокировать ", "Lock ") : T("Разблокировать ", "Unlock ")) + ui.Locks(bit.Value);
        }

        string prompt = $"Retro 108 · {snapshot.Profile}\n{detail}\n\n" +
            T("Перед записью будет создана копия. Индикатор ♥ погашен, продолжить?",
              "A backup will be created before writing. Is ♥ off and do you want to proceed?");
        bool accepted = confirm?.Invoke(prompt) ?? MessageBox.Show(this, prompt, "8BitDo Manager",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        if (!accepted || !Ready() || device != connected || state != snapshot) return;

        writing = loading = true;
        BeginReading();
        RenderUsb();
        string? failure = null;
        KeyboardState? verified = null;
        try
        {
            verified = simulate != null ? await simulate(change) : await Task.Run(() => change == null
                ? usb.RestoreAsync(connected, snapshot, lifetime.Token)
                : usb.SaveAsync(connected, snapshot, change, lifetime.Token));
            AcceptDevice(verified);
        }
        catch (Exception ex) when (StorageError(ex) || ex is TimeoutException or System.ComponentModel.Win32Exception
            or ArgumentException or OperationCanceledException or NotSupportedException)
        {
            failure = ex.Message;
        }
        finally
        {
            writing = loading = false;
            await LoadAsync(true);
        }
        if (simulate != null || lifetime.IsCancellationRequested) return;
        if (verified != null && (state == null || connected != device || state.Firmware != verified.Firmware ||
            new BackupComparison(current, Backup.Capture(connected, verified, DateTimeOffset.UtcNow, true)).Changes.Count != 0))
            failure = T("При обновлении устройство или его настройки изменились.", "Device or settings changed during refresh.");
        string result = failure == null
            ? T("Настройка проверена повторным чтением.", "Setting verified by readback.")
            : T("Операция не подтверждена. Проверьте профиль и журнал восстановления.",
                "Operation unconfirmed. Check the profile and recovery journal.") + "\n" + failure;
        MessageBox.Show(this, result, "8BitDo Manager", MessageBoxButton.OK,
            failure == null ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }
}
