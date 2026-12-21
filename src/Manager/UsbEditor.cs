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

    private void RenderUsb()
    {
        bool ready = UsbReady;
        bool recovery = usb?.NeedsRecovery == true;
        bool available = ready && !recovery;
        var plan = SelectedPlan;
        var view = LayoutView;
        ReadOnlyLabel.Text = writing ? T("Проверка USB…", "Checking USB…") :
            recovery ? T("Восстановление", "Recovery") :
            ready ? T("Запись по USB", "USB editing") : T("Только чтение", "Read only");
        view.SaveKey.Content = T("Сохранить клавишу", "Save key");
        view.SaveKey.IsEnabled = available && plan != null && UsbSettings.CanSave(plan);
        view.RestoreUsb.Content = recovery ? T("Восстановить", "Recover") : T("Вернуть последнее", "Undo last save");
        view.RestoreUsb.IsEnabled = ready && (recovery || usb!.CanUndo);
        view.LockTitle.Text = T("Блокировки", "Locks");
        void Lock(Button button, byte bit)
        {
            bool active = state != null && (state.Locks & bit) != 0;
            button.IsEnabled = available;
            button.Content = (state == null ? "" : active ? "✓ " : "○ ") + ui.Locks(bit);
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
            !ready ? T("Для записи нужна одна Retro 108 по USB, прошивка 1.15 и именованный профиль без макросов с известными настройками.",
                "Saving requires one wired Retro 108, firmware 1.15 and a named profile with known settings and no macros.") :
            plan?.Key >= 234 ? T("K1–K8 доступны только в черновике.", "K1–K8 are draft only.") :
            plan != null && !view.SaveKey.IsEnabled ? T("Нельзя гарантировать возврат назначения.", "Cannot safely restore this mapping.") :
            T("Погасите ♥ перед записью. Сохраняется одна клавиша или блокировка. Для применения включите ♥.",
                "Turn ♥ off before saving one key or lock. Turn ♥ on to use the profile.");
    }

    internal async Task ChangeUsbAsync(byte? bit, Func<string, bool>? confirm = null,
        Func<UsbChange?, Task<KeyboardState>>? simulate = null)
    {
        if (!UsbReady || usb == null || state == null || device == null) return;
        var snapshot = state;
        var connected = device;
        UsbChange? change = null;
        string detail;
        if (bit == null)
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
        if (!accepted || !UsbReady || device != connected || state != snapshot) return;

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
            LayoutView.Accept(verified);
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
