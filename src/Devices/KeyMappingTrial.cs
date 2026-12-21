namespace BitDo.Devices;

// Implementations live in the checks projects. One source key per trial, including when restoring an empty slot.
internal interface IKeyMappingSession
{
    Task<(IReadOnlyList<HidDevice> Devices, KeyboardState State)> ReadAsync(CancellationToken token);
    Task SetMappingAsync(byte key, Assignment? assignment, (string Path, Backup Copy) original, CancellationToken token);
}

internal enum TrialResult { ViewOnly, NoChange, NotApplied, Applied, Restored }

internal sealed class KeyMappingTrial(KeyMappingPlan plan, BackupHistory history, IKeyMappingSession session)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private (string Path, Backup Copy)? original;
    private bool restoring;
    private TrialResult? result;

    // One instance represents one attempt. On interruption, resume by reading the current
    // profile first. A new instance never assumes ownership of a change it did not make.
    internal Task<TrialResult> RunAsync(CancellationToken token = default) => StepAsync(false, token);

    // Let the operator check the physical button only after a full readback.
    internal Task<TrialResult> ApplyAsync(CancellationToken token = default) => StepAsync(true, token);

    internal Task<TrialResult> UndoAsync(CancellationToken token) => StepAsync(false, token, undoOnly: true);

    internal static Task<TrialResult> RestoreAsync(KeyMappingPlan plan, BackupHistory history, IKeyMappingSession session,
        (string Path, Backup Copy) source, CancellationToken token)
    {
        if (source.Copy.Device != BackupDevice.From(plan.Device) || source.Copy.State.Firmware != plan.Original.Firmware ||
            BackupComparison.Differences(source.Copy.State, plan.Original).Any())
            throw new InvalidDataException("Recovery source does not match the trial.");
        // A recovery can only return to the original state. Never apply the trial key on restart.
        return new KeyMappingTrial(plan, history, session) { original = source, restoring = true }.RunAsync(token);
    }

    private async Task<TrialResult> StepAsync(bool pause, CancellationToken token, bool undoOnly = false)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (undoOnly && original == null) return TrialResult.ViewOnly;
            if (result.HasValue) return result.Value;
            var step = await RunOrResumeAsync(pause, token).ConfigureAwait(false);
            if (step != TrialResult.Applied) result = step;
            return step;
        }
        finally { gate.Release(); }
    }

    private async Task<TrialResult> RunOrResumeAsync(bool pause, CancellationToken token)
    {
        if (!plan.HasChange) return TrialResult.NoChange;
        if (!plan.Device.CanRead || plan.Device.IsReceiver || plan.Original.Firmware != "1.1.5r" ||
            !CanEncode(plan.Key, plan.After) || !CanEncode(plan.Key, plan.Before))
            return TrialResult.ViewOnly;

        var baseline = Backup.Capture(plan.Device, plan.Original, DateTimeOffset.UtcNow, automatic: true);
        await BackupFile.ValidateAsync(baseline, token).ConfigureAwait(false);
        if (ProfileNamePlan.CheckUsb(baseline) != null) return TrialResult.ViewOnly;
        var current = await ReadAsync(baseline, token).ConfigureAwait(false);
        if (original == null)
        {
            if (current == null || !IsOriginal(current)) return TrialResult.ViewOnly;
            var saved = await PrepareAsync(current, token).ConfigureAwait(false);
            if (saved == null) return TrialResult.ViewOnly;
            token.ThrowIfCancellationRequested();
            original = saved;
            await session.SetMappingAsync(plan.Key, plan.After, saved.Value, token).ConfigureAwait(false);
            current = await ReadAsync(baseline, token).ConfigureAwait(false);
        }

        if (IsOriginal(current)) return restoring ? TrialResult.Restored : TrialResult.NotApplied;
        if (current == null || !IsExpected(current))
            throw new InvalidDataException("Unexpected profile after the key change.");
        if (pause) return TrialResult.Applied;
        if (await PrepareAsync(current, token).ConfigureAwait(false) == null)
            throw new InvalidDataException("Profile changed before key recovery.");
        var source = await BackupFile.OpenVerifiedAsync(original.Value.Path, original.Value.Copy, token).ConfigureAwait(false);
        var previous = source.State.Assignments.SingleOrDefault(a => a.Key == plan.Key);
        token.ThrowIfCancellationRequested();
        restoring = true;
        await session.SetMappingAsync(plan.Key, previous, original.Value, token).ConfigureAwait(false);
        if (!IsOriginal(await ReadAsync(baseline, token).ConfigureAwait(false)))
            throw new InvalidDataException("Original profile not confirmed.");
        return TrialResult.Restored;
    }

    private async Task<(string Path, Backup Copy)?> PrepareAsync(Backup snapshot, CancellationToken token)
    {
        var saved = await history.SaveCheckpointAsync(snapshot, token).ConfigureAwait(false);
        // Either the device or the file may change while the other one is being checked.
        var latest = await ReadAsync(snapshot, token).ConfigureAwait(false);
        if (latest == null || BackupComparison.Differences(snapshot.State, latest.State).Any()) return null;
        await BackupFile.OpenVerifiedAsync(saved.Path, saved.Copy, token).ConfigureAwait(false);
        return saved;
    }

    private async Task<Backup?> ReadAsync(Backup baseline, CancellationToken token)
    {
        var (devices, state) = await session.ReadAsync(token).ConfigureAwait(false);
        if (!devices.Contains(plan.Device) || devices.Count(d => d.CanRead && !d.IsReceiver) != 1) return null;
        var capture = Backup.Capture(plan.Device, state, DateTimeOffset.UtcNow, automatic: true);
        await BackupFile.ValidateAsync(capture, token).ConfigureAwait(false);
        if (ProfileNamePlan.CheckUsb(capture) != null ||
            !Keys108.Buttons.Contains(plan.Key) && state.DirectKey != plan.Key) return null;
        return new BackupComparison(baseline, capture).CanPreview ? capture : null;
    }

    private bool IsOriginal(Backup? current) => current != null &&
        !BackupComparison.Differences(plan.Original, current.State).Any();

    private bool IsExpected(Backup current) => current.State.Profile == plan.Expected.Profile &&
        current.State.Locks == plan.Expected.Locks &&
        current.State.Assignments.OrderBy(a => a.Key).SequenceEqual(plan.Expected.Assignments.OrderBy(a => a.Key));

    // FF is skipped by the slot merge. A stored self-mapping cannot be replayed as data
    // because firmware interprets the same bytes as a request to clear the slot.
    internal static bool CanEncode(byte key, Assignment? action) => Keys108.IsKnown(key) &&
        (action == null || action.Key == key && KnownAction(action) &&
         !BitConverter.GetBytes(action.Value).Contains((byte)0xFF) &&
         (action.Value & 0x00FFFFFF) != (uint)key << 8);

    // Restrict the trial to actions with known meanings, even if a generic preview can show the raw code.
    internal static bool KnownAction(Assignment action) => action.Type switch
    {
        7 => action.Value is > 0 and <= 0xFFFF && (byte)action.Value is 0 or >= 0xE0 and <= 0xE7 &&
            (action.Value >> 8) is 0 or >= 4 and <= 0x63 or 0x65 or >= 0x68 and <= 0x73 or >= 0xE0 and <= 0xE7,
        12 => action.Value is 0xB5 or 0xB6 or 0xCD or 0xE2 or 0xE9 or 0xEA,
        1 => action.Value is 1 or 2 or 4 or 0x01000000 or 0xFF000000,
        _ => false
    };
}
