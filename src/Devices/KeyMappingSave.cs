namespace BitDo.Devices;

// Keep the verified mapping until a separate undo request. Reuse the trial's
// checkpoint and readback logic, including read-only retries after lost replies.
internal sealed class KeyMappingSave(KeyMappingPlan plan, BackupHistory history, IKeyMappingSession session)
{
    private readonly KeyMappingTrial operation = new(plan, history, session);

    internal Task<TrialResult> SaveAsync(CancellationToken token = default) =>
        plan.UsbTested && !string.IsNullOrWhiteSpace(plan.Original.Profile)
            ? operation.ApplyAsync(token)
            : Task.FromResult(TrialResult.ViewOnly);

    internal Task<TrialResult> UndoAsync(CancellationToken token = default) =>
        operation.UndoAsync(token);
}
