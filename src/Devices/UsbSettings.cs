namespace BitDo.Devices;

// One mapping, lock bit or macro slot. A macro replacement requires two independent saves.
public sealed record UsbChange(byte Key, Assignment? Action, byte LockBit = 0)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public HardwareMacro? Macro { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool RemoveMacro { get; init; }

    internal byte? Direct => Key == 0 || Keys108.Buttons.Contains(Key) ? null : Key;

    internal KeyboardState Target(KeyboardState state)
    {
        if (Macro != null)
        {
            Macro.ValidateWrite();
            if (Macro.Key != Key || Action != null || LockBit != 0 || !Keys108.Buttons.Contains(Key) ||
                state.Assignments.Any(a => a.Key == Key))
                throw new InvalidDataException("Macro slot unavailable.");
            var list = (state.MacroData ?? []).ToList();
            var existing = list.SingleOrDefault(m => m.Key == Key);
            if (RemoveMacro && existing == Macro) list.Remove(Macro);
            else if (!RemoveMacro && existing == null && list.Count < 8) list.Add(Macro);
            else throw new InvalidDataException("Clear the previous macro first.");
            return state with { MacroKeys = list.Select(m => m.Key).ToArray(), MacroData = list.Count == 0 ? null : list };
        }
        if (Key == 0 && Action == null && LockBit is 1 or 2 or 4)
            return state with { Locks = (byte)(state.Locks ^ LockBit) };
        if (LockBit != 0 || Key is >= 234 || !KeyMappingTrial.CanEncode(Key, Action) ||
            !KeyMappingTrial.CanEncode(Key, state.Assignments.SingleOrDefault(a => a.Key == Key)))
            throw new InvalidDataException("Unsupported or irreversible mapping.");
        var keys = state.Assignments.Where(a => a.Key != Key).ToList();
        if (Action != null) keys.Add(Action);
        return state with { Assignments = keys };
    }

    internal byte[] Report(KeyboardState target) => Key == 0
        ? [0x52, 0x78, target.Locks, .. new byte[30]]
        : UsbReport.Report(Key, target.Assignments.SingleOrDefault(a => a.Key == Key));
}

public sealed class UsbSettings(BackupHistory history)
{
    private sealed record Receipt(string File, string Digest, string Connection, UsbChange Change);
    private string Pending => Path.Combine(history.Folder, "Manager.pending");
    private string Last => Path.Combine(history.Folder, "Manager.last");
    public bool NeedsRecovery => File.Exists(Pending);
    public bool CanUndo => File.Exists(Last);

    public static bool Supported(HidDevice device, KeyboardState state) =>
        device.CanRead && !device.IsReceiver && !string.IsNullOrWhiteSpace(state.Profile) &&
        ProfileNamePlan.CheckUsb(Backup.Capture(device, state, DateTimeOffset.UtcNow, true)) == null;

    public static bool MacroSupported(HidDevice device, KeyboardState state) =>
        state.MacroKeys.SequenceEqual((state.MacroData ?? []).Select(m => m.Key)) &&
        Supported(device, state with { MacroKeys = [], MacroData = null });

    public static bool CanSave(KeyMappingPlan plan) => plan.HasChange && plan.Key < 234 &&
        KeyMappingTrial.CanEncode(plan.Key, plan.Before) && KeyMappingTrial.CanEncode(plan.Key, plan.After);

    public static UsbChange[] PlanProfile(HidDevice device, KeyboardState displayed, Backup source,
        IReadOnlyCollection<Change>? selection = null)
    {
        if (!Supported(device, displayed) || source.Device != BackupDevice.From(device) ||
            ProfileNamePlan.CheckUsb(source) != null)
            throw new InvalidDataException("Incompatible USB profile.");
        return PlanChanges(displayed, source.State, selection);
    }

    // An editable target is not a capture. Only the live state provides USB identity and reports.
    public static UsbChange[] PlanLocal(HidDevice device, KeyboardState displayed, KeyboardState target)
    {
        if (!Supported(device, displayed) || target.Locks > 7 || target.MacroKeys.Count != 0 ||
            target.MacroData is { Count: > 0 } || target.Assignments.Any(a => !Keys108.IsKnown(a.Key) ||
            !KeyMappingTrial.KnownAction(a)) || target.Assignments.DistinctBy(a => a.Key).Count() != target.Assignments.Count)
            throw new InvalidDataException("Incompatible local profile.");
        return PlanChanges(displayed, target, null);
    }

    private static UsbChange[] PlanChanges(KeyboardState displayed, KeyboardState target, IReadOnlyCollection<Change>? selection)
    {
        var requested = selection?.ToHashSet();
        if (requested != null && (requested.Count == 0 || requested.Count != selection!.Count ||
            requested.Any(c => c.Field is not (Field.Lock or Field.Assignment))))
            throw new InvalidDataException("Select distinct mappings or locks.");
        var edits = new List<UsbChange>();
        var expected = displayed;
        foreach (var difference in BackupComparison.Differences(displayed, target))
        {
            if (difference.Field == Field.Profile || requested != null && !requested.Contains(difference)) continue;
            var edit = difference.Field switch
            {
                Field.Assignment => new UsbChange(difference.Id,
                    target.Assignments.SingleOrDefault(a => a.Key == difference.Id)),
                Field.Lock => new UsbChange(0, null, difference.Id),
                _ => throw new InvalidDataException("Unsupported profile change.")
            };
            expected = edit.Target(expected); // preflight every forward and reverse mapping
            edits.Add(edit);
        }
        if (requested != null && edits.Count != requested.Count ||
            BackupComparison.Differences(expected, target).Any(c =>
                c.Field != Field.Profile && (requested == null || requested.Contains(c))))
            throw new InvalidDataException("Incomplete profile plan.");
        return edits.ToArray();
    }

    public async Task<KeyboardState> ApplyProfileAsync(HidDevice device, KeyboardState displayed, Backup source,
        CancellationToken token, IReadOnlyCollection<Change>? selection = null)
    {
        using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
        return await RunProfileAsync(device, displayed, source, stream, WindowsHid.Discover, token, selection).ConfigureAwait(false);
    }

    internal async Task<KeyboardState> RunProfileAsync(HidDevice device, KeyboardState displayed, Backup source,
        Stream stream, Func<IReadOnlyList<HidDevice>> discover, CancellationToken token,
        IReadOnlyCollection<Change>? selection = null)
    {
        var selected = selection?.ToArray();
        await BackupFile.ValidateAsync(source, token).ConfigureAwait(false);
        var edits = PlanProfile(device, displayed, source, selected);
        return await RunEditsAsync(device, displayed, edits, stream, discover, token).ConfigureAwait(false);
    }

    public async Task<KeyboardState> ApplyLocalAsync(HidDevice device, KeyboardState displayed, KeyboardState target,
        CancellationToken token)
    {
        var edits = PlanLocal(device, displayed, target);
        using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
        return await RunEditsAsync(device, displayed, edits, stream, WindowsHid.Discover, token).ConfigureAwait(false);
    }

    private async Task<KeyboardState> RunEditsAsync(HidDevice device, KeyboardState displayed, UsbChange[] edits,
        Stream stream, Func<IReadOnlyList<HidDevice>> discover, CancellationToken token)
    {
        if (edits.Length == 0 || NeedsRecovery) throw new InvalidDataException("No changes or recovery required.");
        var verified = displayed;
        foreach (var edit in edits)
            verified = await RunAsync(device, verified, edit, stream, discover, token).ConfigureAwait(false);
        return verified;
    }

    public Task<KeyboardState> SaveAsync(HidDevice device, KeyboardState displayed, UsbChange change, CancellationToken token) =>
        ExecuteAsync(device, displayed, change, token);

    public Task<KeyboardState> RestoreAsync(HidDevice device, KeyboardState displayed, CancellationToken token) =>
        ExecuteAsync(device, displayed, null, token);

    private async Task<KeyboardState> ExecuteAsync(HidDevice device, KeyboardState displayed, UsbChange? change, CancellationToken token)
    {
        using var stream = WindowsHid.OpenVerified(device, FileShare.Read);
        return await RunAsync(device, displayed, change, stream, WindowsHid.Discover, token).ConfigureAwait(false);
    }

    internal async Task<KeyboardState> RunAsync(HidDevice device, KeyboardState displayed, UsbChange? change, Stream stream,
        Func<IReadOnlyList<HidDevice>> discover, CancellationToken token, bool temporary = false, bool verifyOnly = false)
    {
        void CheckDevice()
        {
            token.ThrowIfCancellationRequested();
            var connected = discover().Where(d => d.CanRead && !d.IsReceiver).ToArray();
            if (connected.Length != 1 || connected[0] != device)
                throw new IOException("USB connection changed.");
        }

        static void Match(KeyboardState expected, KeyboardState actual)
        {
            if (expected.Firmware != actual.Firmware || BackupComparison.Differences(expected, actual).Any())
                throw new InvalidDataException("Profile mismatch.");
        }

        CheckDevice();
        await BackupFile.ValidateAsync(Backup.Capture(device, displayed, DateTimeOffset.UtcNow, true), token);

        if (File.Exists(Path.Combine(history.Folder, "SuperA", "SuperA.pending")))
            throw new IOException("USB probe pending.");

        bool restore = change == null;
        bool pending = NeedsRecovery;
        if (pending && !restore) throw new IOException("Recovery required.");
        var receipt = restore ? await CheckedJson.OpenAsync<Receipt>(pending ? Pending : Last, token) : null;
        var connection = CheckedJson.Digest(device.Path.ToUpperInvariant());
        if (receipt != null && receipt.Connection != connection) throw new InvalidDataException("USB path changed.");
        var edit = change ?? receipt!.Change;
        bool Compatible(KeyboardState state) => edit.Macro == null ? Supported(device, state) : MacroSupported(device, state);
        if (!Compatible(displayed)) throw new InvalidDataException("Unsupported profile.");
        async Task<Backup> ReadAsync()
        {
            CheckDevice();
            var state = await Retro108.ReadAsync(stream, token, directKey: edit.Direct, details: edit.Macro != null);
            CheckDevice();
            var copy = Backup.Capture(device, state, DateTimeOffset.UtcNow, true);
            await BackupFile.ValidateAsync(copy, token);
            if (!Compatible(state)) throw new InvalidDataException("Incomplete USB profile.");
            return copy;
        }

        async Task<KeyboardState> OriginalAsync(Receipt record)
        {
            if (record.File != Path.GetFileName(record.File) || !record.File.EndsWith(".8bd.json", StringComparison.Ordinal) ||
                record.File.Contains(':')) throw new InvalidDataException("Checkpoint path.");
            var saved = await BackupFile.OpenAsync(Path.Combine(history.Folder, record.File), token);
            if (saved.Device != BackupDevice.From(device) || saved.State.DirectKey != edit.Direct ||
                BackupFile.Digest(saved) != record.Digest || !Compatible(saved.State))
                throw new InvalidDataException("Checkpoint mismatch.");
            return saved.State;
        }

        var current = await ReadAsync();
        Match(displayed, current.State);
        var original = restore ? await OriginalAsync(receipt!) : current.State;
        var changed = edit.Target(original);
        if (!BackupComparison.Differences(original, changed).Any()) throw new InvalidDataException("No change.");
        var target = restore ? original : changed;
        if (restore && pending && !BackupComparison.Differences(original, current.State).Any())
        {
            File.Move(Pending, Pending + "." + Guid.NewGuid().ToString("N") + ".done");
            return current.State;
        }
        if (verifyOnly) throw new InvalidDataException("Original not confirmed.");
        Match(restore ? changed : original, current.State);
        var checkpoint = await history.SaveCheckpointAsync(current, token);
        if (!restore)
        {
            receipt = new(Path.GetFileName(checkpoint.Path), BackupFile.Digest(checkpoint.Copy), connection, edit);
            await CheckedJson.SaveAsync(Pending, receipt, token);
        }
        else if (!pending) File.Move(Last, Pending);

        Match(current.State, (await ReadAsync()).State);
        await BackupFile.OpenVerifiedAsync(checkpoint.Path, checkpoint.Copy, token);
        if (await CheckedJson.OpenAsync<Receipt>(Pending, token) != receipt)
            throw new InvalidDataException("Journal mismatch.");
        await OriginalAsync(receipt!);
        CheckDevice();
        if (edit.Macro is { } macro)
            await MacroWire.SendAsync(stream, macro, !target.MacroKeys.Contains(edit.Key), CheckDevice, token);
        else
            await UsbReport.ExchangeAsync(stream, edit.Report(target), edit.Key == 0 ? "Locks" : Keys108.Name(edit.Key), token);
        // A 1.15 keyboard returned incomplete telemetry immediately after 77.
        // Allow the device to settle. Never repeat the write on a failed read.
        if (edit.Macro != null) await Task.Delay(250, token);
        var verified = await ReadAsync();
        Match(target, verified.State);
        if (restore) File.Move(Pending, checkpoint.Path + ".done");
        else if (!temporary) File.Move(Pending, Last, overwrite: true);
        return verified.State;
    }
}
