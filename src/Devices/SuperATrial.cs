namespace BitDo.Devices;

// Implemented only in the offline checks. No transport, stream or HID packet is accepted here.
internal interface ISuperASimulation
{
    Task<(IReadOnlyList<HidDevice> Devices, KeyboardState State)> ReadAsync(CancellationToken token);
    void SimulateSuperA(Assignment? assignment);
}

internal enum TrialResult { ViewOnly, NoChange, NotApplied, Restored }

internal sealed class SuperATrial(SuperAPlan plan, BackupHistory history, ISuperASimulation simulation)
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private (string Path, Backup Copy)? original;
    private bool restoring;
    private TrialResult? result;

    // One instance represents one attempt. On interruption, resume by reading the current
    // profile first. A new instance never assumes ownership of a change it did not make.
    internal async Task<TrialResult> RunAsync(CancellationToken token = default)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return result ??= await RunOrResumeAsync(token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task<TrialResult> RunOrResumeAsync(CancellationToken token)
    {
        if (!plan.HasChange) return TrialResult.NoChange;
        if (!plan.Device.CanRead || plan.Device.IsReceiver || plan.Original.Firmware != "1.1.5r" ||
            !KnownAction(plan.After) || !plan.Original.Assignments.All(KnownAction))
            return TrialResult.ViewOnly;

        var baseline = Backup.Capture(plan.Device, plan.Original, DateTimeOffset.UtcNow, automatic: true);
        await BackupFile.ValidateAsync(baseline, token).ConfigureAwait(false);
        var current = await ReadAsync(baseline, token).ConfigureAwait(false);
        if (original == null)
        {
            if (current == null || !IsOriginal(current)) return TrialResult.ViewOnly;
            var saved = await PrepareAsync(current, token).ConfigureAwait(false);
            if (saved == null) return TrialResult.ViewOnly;
            token.ThrowIfCancellationRequested();
            original = saved;
            simulation.SimulateSuperA(plan.After);
            current = await ReadAsync(baseline, token).ConfigureAwait(false);
        }

        if (IsOriginal(current)) return restoring ? TrialResult.Restored : TrialResult.NotApplied;
        if (current == null || !IsExpected(current) || await PrepareAsync(current, token).ConfigureAwait(false) == null)
            throw new InvalidDataException("Unexpected profile after the Super A change.");
        var source = await BackupFile.OpenVerifiedAsync(original.Value.Path, original.Value.Copy, token).ConfigureAwait(false);
        var previous = source.State.Assignments.SingleOrDefault(a => a.Key == Keys108.SuperA);
        token.ThrowIfCancellationRequested();
        restoring = true;
        simulation.SimulateSuperA(previous); // null removes the assignment, including its index entry.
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
        var (devices, state) = await simulation.ReadAsync(token).ConfigureAwait(false);
        if (!devices.Contains(plan.Device) || devices.Count(d => d.CanRead && !d.IsReceiver) != 1) return null;
        var capture = Backup.Capture(plan.Device, state, DateTimeOffset.UtcNow, automatic: true);
        await BackupFile.ValidateAsync(capture, token).ConfigureAwait(false);
        return new BackupComparison(baseline, capture).CanPreview ? capture : null;
    }

    private bool IsOriginal(Backup? current) => current != null &&
        !BackupComparison.Differences(plan.Original, current.State).Any();

    private bool IsExpected(Backup current) => current.State.Profile == plan.Expected.Profile &&
        current.State.Locks == plan.Expected.Locks &&
        current.State.Assignments.OrderBy(a => a.Key).SequenceEqual(plan.Expected.Assignments.OrderBy(a => a.Key));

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
