using BitDo.Devices;

// A single verified connection, one explicit decision, no retry and no clearing the name.
internal sealed class ProfileNameProbe(HidDevice device, Func<IReadOnlyList<HidDevice>> discover,
    Stream stream, BackupHistory history)
{
    internal enum Result { Declined, Unchanged, Matches, Applied }
    private int started;
    internal string? Checkpoint { get; private set; }

    internal async Task<Result> RunAsync(string path, Func<LocalProfile, bool>? confirm, CancellationToken token = default)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("Для повторной проверки требуется новое подключение.");
        var profile = await LocalProfiles.OpenFileAsync(path, token);
        var first = await ReadAsync(token);
        if (Check(profile, first) == ProfileNameStatus.Matches) return Result.Matches;
        // A verification run cannot proceed to a write, even if the device is still unnamed.
        if (confirm == null) return Result.Unchanged;
        EnsureNoTrial();
        if (!confirm(profile)) return Result.Declined;

        var fresh = await ReadAsync(token);
        if (Check(profile, fresh) == ProfileNameStatus.Matches) return Result.Matches;
        var saved = await history.SaveCheckpointAsync(fresh, token);
        Checkpoint = saved.Path;
        var latest = await ReadAsync(token);
        if (Check(profile, latest) == ProfileNameStatus.Matches) return Result.Matches;
        await BackupFile.OpenVerifiedAsync(saved.Path, saved.Copy, token);
        var reopened = await LocalProfiles.OpenFileAsync(path, token);
        if (CheckedJson.Digest(profile) != CheckedJson.Digest(reopened))
            throw new InvalidDataException("После подтверждения изменился файл профиля.");
        EnsureNoTrial();
        await SendNameAsync(profile.Name, token);

        var after = await ReadAsync(token);
        await history.SaveCheckpointAsync(after, token);
        if (Check(profile, after) != ProfileNameStatus.Matches)
            throw new InvalidDataException("Подтверждение получено, но при чтении имя осталось пустым.");
        return Result.Applied;
    }

    private static ProfileNameStatus Check(LocalProfile profile, Backup current)
    {
        var status = ProfileNamePlan.Compare(profile, current);
        if (status is not (ProfileNameStatus.Ready or ProfileNameStatus.Matches))
            throw new InvalidDataException(ProfileNameProtocol.Reason(status));
        return status;
    }

    private void EnsureNoTrial()
    {
        var pending = Path.Combine(history.Folder, "..", "SuperA", "SuperA.pending");
        if (File.Exists(pending) || File.Exists(Path.Combine(history.Folder, "..", "Manager.pending")))
            throw new InvalidOperationException("Сначала завершите возврат исходного назначения клавиши.");
    }

    private void EnsureDevice()
    {
        if (KeyProbe.Select(discover()) != device)
            throw new IOException("Изменилось подключение Retro 108.");
    }

    private async Task<Backup> ReadAsync(CancellationToken token)
    {
        EnsureDevice();
        var state = await Retro108.ReadAsync(stream, token);
        EnsureDevice();
        return Backup.Capture(device, state, DateTimeOffset.UtcNow, automatic: true);
    }

    private async Task SendNameAsync(string name, CancellationToken token)
    {
        var reports = ProfileNameProtocol.Reports(name);
        EnsureDevice();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(1));
        try
        {
            foreach (var report in reports)
            {
                limit.Token.ThrowIfCancellationRequested();
                await stream.WriteAsync(report, limit.Token);
            }
            // writeName sends all fragments on the same handle before checking a single ACK.
            var reply = new byte[33];
            int length = await stream.ReadAsync(reply, limit.Token);
            if (length != reply.Length || reply is not [0x54, 0xE4, 8, ..] || reply.AsSpan(3).ContainsAnyExcept((byte)0))
                throw new InvalidDataException("Неожиданный ответ на запись имени.");
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Время ожидания подтверждения имени истекло.");
        }
    }
}
