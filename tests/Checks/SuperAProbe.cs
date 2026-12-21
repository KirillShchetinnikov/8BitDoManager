using BitDo.Devices;
using System.Security.Cryptography;
using System.Text;

// The first USB trial is deliberately limited to Super A -> F13 -> its original setting.
internal sealed class SuperAProbe(HidDevice device, Func<IReadOnlyList<HidDevice>> discover,
    Stream stream, BackupHistory history) : IKeyMappingSession
{
    private string Pending => Path.Combine(history.Folder, "SuperA.pending");

    internal static HidDevice Select(IReadOnlyList<HidDevice> devices)
    {
        var wired = devices.Where(d => d.CanRead && !d.IsReceiver).ToArray();
        if (wired.Length != 1 || wired[0].Revision != 0x0114)
            throw new InvalidOperationException("Нужна одна проводная Retro 108 с USB-ревизией 0114.");
        return wired[0];
    }

    internal async Task<TrialResult> RunAsync(bool recover, Func<string, bool> confirm,
        Action checkButton, CancellationToken token = default)
    {
        if (!recover && File.Exists(Pending))
            throw new InvalidOperationException("Есть незавершённая проба. Сначала проверьте восстановление Super A.");

        TrialResult result;
        if (recover)
        {
            var source = await OpenPendingAsync(token);
            var plan = new SuperAPlan(device, source.Copy.State, SuperAProtocol.F13);
            if (!plan.HasChange) throw new InvalidDataException("Исходная копия уже содержит F13.");
            if (!confirm($"Восстановить Super A из {source.Path}?")) return TrialResult.ViewOnly;
            result = await KeyMappingTrial.RestoreAsync(plan, history, this, source, token);
        }
        else
        {
            var (_, state) = await ReadAsync(token);
            var plan = new SuperAPlan(device, state, SuperAProtocol.F13);
            if (!plan.HasChange) return TrialResult.NoChange;
            if (!confirm($"Временно назначить Super A на F13 и вернуть прежнее действие ({plan.Before?.Hex ?? "пусто"})?"))
                return TrialResult.ViewOnly;
            var trial = new KeyMappingTrial(plan, history, this);
            result = await trial.ApplyAsync(token);
            if (result == TrialResult.Applied)
            {
                checkButton();
                // Reread after the operator's pause, before saving a second checkpoint.
                result = await trial.RunAsync(token);
            }
        }
        if (result is TrialResult.Restored or TrialResult.NotApplied)
        {
            var completed = await OpenPendingAsync(token);
            File.Move(Pending, completed.Path + ".done");
        }
        return result;
    }

    public async Task<(IReadOnlyList<HidDevice>, KeyboardState)> ReadAsync(CancellationToken token)
    {
        var devices = discover();
        if (Select(devices) != device) throw new IOException("Изменилось подключение Retro 108.");
        var state = await Retro108.ReadAsync(stream, token);
        var snapshot = Backup.Capture(device, state, DateTimeOffset.UtcNow, true);
        if (SuperAProtocol.BlockReason(snapshot) is string reason) throw new InvalidDataException(reason);
        return (devices, state);
    }

    public async Task SetMappingAsync(byte key, Assignment? assignment, (string Path, Backup Copy) original, CancellationToken token)
    {
        if (key != Keys108.SuperA) throw new InvalidDataException("Invalid key.");
        if (assignment == SuperAProtocol.Target)
        {
            // Publish without replacing a pending receipt, even if a second process won the race.
            await BackupFile.WriteAtomicAsync(Pending, Encoding.UTF8.GetBytes(Receipt(original.Path, original.Copy)), token);
        }
        else if (assignment != original.Copy.State.Assignments.SingleOrDefault(a => a.Key == Keys108.SuperA))
            throw new InvalidOperationException("Недопустимое назначение для возврата Super A.");

        var pending = await OpenPendingAsync(token);
        if (pending.Path != original.Path || BackupFile.Digest(original.Copy) != BackupFile.Digest(pending.Copy))
            throw new InvalidDataException("Изменилась исходная копия.");
        if (Select(discover()) != device) throw new IOException("Перед операцией сменилось устройство.");
        await SuperAProtocol.ExchangeAsync(stream, assignment, token);
    }

    // Bind the receipt to the USB path without recording the path in the archive.
    private string Receipt(string path, Backup copy)
    {
        string identity = device.Path.ToUpperInvariant() + "\n" + BackupFile.Digest(copy);
        return Path.GetFileName(path) + "\n" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private async Task<(string Path, Backup Copy)> OpenPendingAsync(CancellationToken token)
    {
        if (new FileInfo(Pending).Length is <= 0 or > 256) throw new InvalidDataException("SuperA.pending");
        string receipt = await File.ReadAllTextAsync(Pending, token);
        string name = receipt.Split('\n')[0];
        if (!name.EndsWith(".8bd.json", StringComparison.Ordinal) ||
            name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')))
            throw new InvalidDataException("SuperA.pending");
        string path = Path.Combine(history.Folder, name);
        var copy = await BackupFile.OpenAsync(path, token);
        if (copy.Device != BackupDevice.From(device) || Receipt(path, copy) != receipt ||
            SuperAProtocol.BlockReason(copy) != null)
            throw new InvalidDataException("Устройство или копия не соответствуют незавершённой пробе.");
        return (path, copy);
    }
}
