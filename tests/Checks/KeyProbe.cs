using BitDo.Devices;
using System.Security.Cryptography;
using System.Text;

// A single shared receipt also blocks concurrent legacy Super A and profile-name operations.
internal sealed class KeyProbe(HidDevice device, Func<IReadOnlyList<HidDevice>> discover,
    Stream stream, BackupHistory history, KeyProtocol? target = null) : IKeyMappingSession
{
    private readonly KeyProtocol mapping = target ?? KeyProtocol.SuperA;
    private string Pending => Path.Combine(history.Folder, "SuperA.pending");
    internal string? CompletedCopy { get; private set; }

    internal static HidDevice Select(IReadOnlyList<HidDevice> devices)
    {
        var wired = devices.Where(d => d.CanRead && !d.IsReceiver).ToArray();
        if (wired.Length != 1 || wired[0].Revision != 0x0114)
            throw new InvalidOperationException("Нужна одна проводная Retro 108 с USB-ревизией 0114.");
        return wired[0];
    }

    internal Task<TrialResult> RunAsync(bool recover, Func<string, bool> confirm,
        Action checkButton, CancellationToken token = default) =>
        RunCoreAsync(recover, confirm, () => { checkButton(); return Task.CompletedTask; }, token);

    // The operator starts the series and explicitly advances each step in the window.
    // Pin it to an empty Super A on the same initial profile throughout.
    internal Task<TrialResult> RunSeriesStepAsync(KeyboardState baseline, Func<Task> checkButton)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (mapping.Key != Keys108.SuperA || mapping.Function < 14 || baseline.Assignments.Any(a => a.Key == mapping.Key))
            throw new InvalidOperationException("Для серии F14–F24 нужна свободная Super A.");
        return RunCoreAsync(false, _ => true, checkButton, default, baseline);
    }

    private async Task<TrialResult> RunCoreAsync(bool recover, Func<string, bool> confirm,
        Func<Task> checkButton, CancellationToken token, KeyboardState? baseline = null)
    {
        if (File.Exists(Path.Combine(history.Folder, "..", "Manager.pending")))
            throw new InvalidOperationException("Сначала завершите восстановление в Manager.");
        if (!recover && File.Exists(Pending))
            throw new InvalidOperationException("Есть незавершённая проба. Сначала проверьте восстановление исходной клавиши.");

        TrialResult result;
        if (recover)
        {
            var source = await OpenReceiptAsync(Pending, token);
            var plan = Plan(source.Copy.State);
            if (!plan.HasChange) throw new InvalidDataException($"Исходная копия уже содержит {mapping.Shortcut}.");
            if (!confirm($"Восстановить {mapping.Name} из {source.Path}?")) return TrialResult.ViewOnly;
            result = await KeyMappingTrial.RestoreAsync(plan, history, this, source, token);
        }
        else
        {
            var (_, state) = await ReadAsync(token);
            if (baseline != null && (baseline.Firmware != state.Firmware || BackupComparison.Differences(baseline, state).Any()))
                throw new InvalidDataException("Настройки изменились с начала серии. Проба остановлена.");
            var plan = Plan(state);
            if (target != null && string.IsNullOrWhiteSpace(state.Profile))
                throw new InvalidDataException("Для проверки нажатия нужен именованный профиль. Имя не изменено.");
            if (!plan.HasChange) return TrialResult.NoChange;
            if (!confirm($"Временно назначить {mapping.Shortcut} на {mapping.Name} (0x{mapping.Key:X2}) и вернуть прежнее действие ({plan.Before?.Hex ?? "по умолчанию"})?"))
                return TrialResult.ViewOnly;
            var trial = new KeyMappingTrial(plan, history, this);
            result = await trial.ApplyAsync(token);
            if (result == TrialResult.Applied)
            {
                await checkButton();
                // Reread after the operator's pause, before saving a second checkpoint.
                result = await trial.RunAsync(token);
            }
        }
        if (result is TrialResult.Restored or TrialResult.NotApplied)
        {
            var completed = await OpenReceiptAsync(Pending, token);
            File.Move(Pending, completed.Path + ".done");
            CompletedCopy = completed.Path;
        }
        return result;
    }

    private KeyMappingPlan Plan(KeyboardState state) =>
        new(device, state, mapping.Key, checked((ushort)mapping.Target.Value));

    // A separate connection after unplugging. This path can only read a finished trial.
    internal async Task VerifyAsync(string originalPath, CancellationToken token = default)
    {
        string path = Path.GetFullPath(originalPath);
        if (File.Exists(Pending) || !string.Equals(Path.GetDirectoryName(path), history.Folder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Для сверки нужна завершённая проба из текущей папки.");
        var source = await OpenReceiptAsync(path + ".done", token);
        if (!string.Equals(path, source.Path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Копия не соответствует завершённой пробе.");
        var (_, state) = await ReadAsync(token);
        var snapshot = Backup.Capture(device, state, DateTimeOffset.UtcNow, true);
        await BackupFile.ValidateAsync(snapshot, token);
        var comparison = new BackupComparison(snapshot, source.Copy);
        if (!comparison.CanPreview || comparison.Changes.Count != 0)
            throw new InvalidDataException($"Настройки отличаются от исходной копии. Расхождений — {comparison.Changes.Count}.");
    }

    public async Task<(IReadOnlyList<HidDevice>, KeyboardState)> ReadAsync(CancellationToken token)
    {
        var devices = discover();
        if (Select(devices) != device) throw new IOException("Изменилось подключение Retro 108.");
        var state = await Retro108.ReadAsync(stream, token, directKey: mapping.DirectKey);
        if (Select(discover()) != device) throw new IOException("Во время чтения сменилось устройство.");
        var snapshot = Backup.Capture(device, state, DateTimeOffset.UtcNow, true);
        if (mapping.BlockReason(snapshot) is string reason) throw new InvalidDataException(reason);
        return (devices, state);
    }

    public async Task SetMappingAsync(byte key, Assignment? assignment, (string Path, Backup Copy) original, CancellationToken token)
    {
        if (key != mapping.Key) throw new InvalidDataException("Invalid key.");
        if (assignment == mapping.Target)
        {
            // Publish without replacing a pending receipt, even if a second process won the race.
            await BackupFile.WriteAtomicAsync(Pending, Encoding.UTF8.GetBytes(Receipt(original.Path, original.Copy)), token);
        }
        else if (assignment != original.Copy.State.Assignments.SingleOrDefault(a => a.Key == mapping.Key))
            throw new InvalidOperationException($"Недопустимое назначение для возврата {mapping.Name}.");

        var pending = await OpenReceiptAsync(Pending, token);
        if (pending.Path != original.Path || BackupFile.Digest(original.Copy) != BackupFile.Digest(pending.Copy))
            throw new InvalidDataException("Изменилась исходная копия.");
        if (Select(discover()) != device) throw new IOException("Перед операцией сменилось устройство.");
        await mapping.ExchangeAsync(stream, assignment, token);
    }

    // Bind the receipt to the USB path without recording the path in the archive.
    private string Receipt(string path, Backup copy)
    {
        string identity = device.Path.ToUpperInvariant() + "\n" + BackupFile.Digest(copy);
        // Keep the original two-line receipt valid only for Super A → F13. New receipts
        // bind both the source key and function to the snapshot and the device path.
        string suffix = mapping.Target == KeyProtocol.SuperA.Target ? "" : $"\n0x{mapping.Key:X2} {mapping.Shortcut}";
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(identity + suffix));
        return Path.GetFileName(path) + "\n" + Convert.ToHexString(digest) + suffix;
    }

    private async Task<(string Path, Backup Copy)> OpenReceiptAsync(string marker, CancellationToken token)
    {
        if (new FileInfo(marker).Length is <= 0 or > 256) throw new InvalidDataException("Повреждена запись о пробе.");
        string receipt = await File.ReadAllTextAsync(marker, token);
        string name = receipt.Split('\n')[0];
        if (!name.EndsWith(".8bd.json", StringComparison.Ordinal) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')))
            throw new InvalidDataException("Недопустимое имя исходной копии.");
        string path = Path.Combine(history.Folder, name);
        var copy = await BackupFile.OpenAsync(path, token);
        if (copy.Device != BackupDevice.From(device) || Receipt(path, copy) != receipt ||
            copy.State.DirectKey != mapping.DirectKey || mapping.BlockReason(copy) != null)
            throw new InvalidDataException("Проверьте устройство, копию, клавишу и действие пробы.");
        return (path, copy);
    }
}
