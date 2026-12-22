using BitDo.Devices;

internal static partial class Offline
{
    private static async Task CheckUsbSettingsAsync(Func<BackupHistory> history)
    {
        await CheckMacroOffsetsAsync();
        const byte key = Keys108.SuperA;
        var empty = await new SimulatedKeyboard { NoOtherKeys = true }.ProfileAsync();
        int slots = 0;
        foreach (byte id in Keys108.Remappable.Where(id => id < 234))
        {
            foreach (var action in new Assignment[]
            {
                new(id, 7, 0x04E2), new(id, 12, 0xB5), new(id, 12, 0xB6), new(id, 12, 0xCD),
                new(id, 12, 0xE2), new(id, 12, 0xE9), new(id, 12, 0xEA),
                new(id, 1, 1), new(id, 1, 2), new(id, 1, 4)
            })
            {
                var keyboard = new SimulatedKeyboard { NoOtherKeys = true, TrialKey = id };
                using var wire = new ProbeHid(keyboard);
                var edit = new UsbChange(id, action);
                var assigned = edit.Target(empty);
                var reset = new UsbChange(id, null);
                await UsbReport.ExchangeAsync(wire, edit.Report(assigned), "test", default);
                await UsbReport.ExchangeAsync(wire, reset.Report(reset.Target(assigned)), "test", default);
                if (!wire.Changes.SequenceEqual([action, null])) throw new Exception($"USB mapping {id} {action.Hex}");
            }
            slots++;
        }
        Check(slots == 103, "103 keys × 10 shortcut, media and mouse mappings with reset on simulated HID");
        UsbChange[] changes =
        [
            new(key, new(key, 7, 0x06E0)), new(key, new(key, 12, 0xCD)), new(key, new(key, 1, 1)),
            new(key, null), new(0, null, 1), new(0, null, 2), new(0, null, 4), new(4, new(4, 7, 0x6800))
        ];
        foreach (var edit in changes)
        {
            var keyboard = new SimulatedKeyboard { SuperA = F13, TrialKey = edit.Key == 0 ? key : edit.Key };
            var copies = history();
            var baseline = await keyboard.ProfileAsync();
            using var wire = new ProbeHid(keyboard);
            Task Run(KeyboardState state, UsbChange? request) =>
                new UsbSettings(copies).RunAsync(Usb, state, request, wire, () => [Usb], default);
            await Run(baseline, edit);
            var saved = await keyboard.ProfileAsync();
            Check(!BackupComparison.Differences(edit.Target(baseline), saved).Any() &&
                new UsbSettings(copies).CanUndo && !new UsbSettings(copies).NeedsRecovery,
                $"Manager verified save {edit}");
            await Run(saved, null);
            Check(!BackupComparison.Differences(baseline, await keyboard.ProfileAsync()).Any() &&
                !new UsbSettings(copies).CanUndo && !new UsbSettings(copies).NeedsRecovery &&
                (await copies.ListAsync()).Count == 2, "Manager undo after restart with fresh checkpoint");
        }

        var macro = HardwareMacro.Create(233, "F13", 1, [MacroEvent.Key(104, true), MacroEvent.Key(104, false)]);
        var longMacro = HardwareMacro.Create(233, "Max", 99,
            Enumerable.Repeat(new[] { MacroEvent.Key(4, true), MacroEvent.Key(4, false) }, 100).SelectMany(p => p));
        var chunks = MacroWire.Frames(longMacro).Skip(1).ToArray();
        Check(chunks[0][6] == 25 && chunks[1][6] == 24 && chunks[^1][3] == 0 &&
            chunks.SelectMany(c => c.Skip(7).Take(c[6])).SequenceEqual(Convert.FromHexString(longMacro.Hex)),
            "604 byte macro without dropped bytes");
        foreach (int missing in new[] { 0, 1, 2, 3, 4 })
        {
            var board = new SimulatedKeyboard { NoOtherKeys = true };
            var copies = history();
            using var wire = new ProbeHid(board) { LoseAckAt = missing };
            var before = await board.ProfileAsync();
            Task<KeyboardState> Request(KeyboardState state, UsbChange? request) =>
                new UsbSettings(copies).RunAsync(Usb, state, request, wire, () => [Usb], default, temporary: true);
            try
            {
                var after = await Request(before, new(233, null) { Macro = macro });
                Check(after.MacroData?.Single() == macro, "readback before removal");
                await Request(after, null);
                if (missing != 0) throw new Exception("Expected lost ACK");
            }
            catch (IOException) when (missing != 0)
            {
                Check(new UsbSettings(copies).NeedsRecovery, "macro recovery receipt");
                if (missing == 3)
                {
                    try
                    {
                        await new UsbSettings(copies).RunAsync(Usb, await board.ProfileAsync(), null, wire,
                            () => [Usb], default, verifyOnly: true);
                        throw new Exception("Verification changed a macro");
                    }
                    catch (InvalidDataException) { Check(board.Macro == 233, "verification never restores by writing"); }
                }
                await Request(await board.ProfileAsync(), null);
            }
            Check(!new UsbSettings(copies).NeedsRecovery &&
                !BackupComparison.Differences(before, await board.ProfileAsync()).Any(), $"macro roundtrip lost ACK={missing}");
        }

        var removalBoard = new SimulatedKeyboard { NoOtherKeys = true };
        using (var wire = new ProbeHid(removalBoard))
        {
            var copies = history();
            var managerUsb = new UsbSettings(copies);
            var baseline = await removalBoard.ProfileAsync();
            var added = await managerUsb.RunAsync(Usb, baseline, new(233, null) { Macro = macro }, wire, () => [Usb], default);
            try
            {
                await managerUsb.RunAsync(Usb, added, new(233, null) { Macro = macro }, wire, () => [Usb], default);
                throw new Exception("Adding an existing macro must never remove it");
            }
            catch (InvalidDataException) { Check(removalBoard.Macro == 233, "duplicate add preserves macro"); }
            var removed = await managerUsb.RunAsync(Usb, added, new(233, null) { Macro = macro, RemoveMacro = true },
                wire, () => [Usb], default);
            var restored = await new UsbSettings(copies).RunAsync(Usb, removed, null, wire, () => [Usb], default);
            Check(restored.MacroData?.Single() == macro, "restore deleted macro from checkpoint after restart");
        }

        var batch = new SimulatedKeyboard();
        var desired = new SimulatedKeyboard { SuperA = F13, Flags = 2, Name = "Other" };
        var snapshot = Backup.Capture(Usb, await desired.ProfileAsync(), DateTimeOffset.UtcNow, false);
        var subset = new SimulatedKeyboard();
        using (var wire = new ProbeHid(subset))
        {
            var restore = new UsbSettings(history());
            var beforeSelection = await subset.ProfileAsync();
            Change[] selection = [new(Field.Assignment, Keys108.SuperA), new(Field.Lock, 2)];
            foreach (Change[] invalid in new Change[][] { [], [new(Field.Profile)], [new(Field.Assignment, Keys108.SuperB)],
                [selection[0], selection[0]] })
                await ExpectAsync<InvalidDataException>("refuse empty, name, stale or duplicate selection",
                    () => restore.RunProfileAsync(Usb, beforeSelection, snapshot, wire, () => [Usb], default, invalid));
            var changed = await restore.RunProfileAsync(Usb, beforeSelection, snapshot, wire, () => [Usb], default, selection);
            Check(BackupComparison.Differences(beforeSelection, changed).ToHashSet().SetEquals(selection) &&
                changed.Profile == beforeSelection.Profile && changed.Locks == (beforeSelection.Locks ^ 2),
                "restore only Super A and Alt+Tab, preserve name and other lock");
            await ExpectAsync<InvalidDataException>("refuse replay of selected changes",
                () => restore.RunProfileAsync(Usb, changed, snapshot, wire, () => [Usb], default, selection));
        }
        var manager = new UsbSettings(history());
        using (var wire = new ProbeHid(batch))
        {
            var baseline = await batch.ProfileAsync();
            var local = new KeyboardState("Local", 2, snapshot.State.Assignments, [], null, null);
            Check(UsbSettings.PlanLocal(Usb, baseline, local).SequenceEqual(UsbSettings.PlanProfile(Usb, baseline, snapshot)),
                "offline target without reports plans the same complete changes as verified backup");
            foreach (var invalid in new[] { local with { Locks = 8 }, local with { MacroKeys = [Keys108.SuperB] },
                local with { Assignments = [F13, F13] }, local with { Assignments = [F13, new(234, 7, 0x6900)] } })
                await ExpectAsync<InvalidDataException>("refuse entire incompatible local target before writing",
                    () => Task.FromResult(UsbSettings.PlanLocal(Usb, baseline, invalid)));
            var saved = await manager.RunProfileAsync(Usb, baseline, snapshot, wire, () => [Usb], default);
            Check(saved.Profile == baseline.Profile && saved.Locks == 2 && saved.Assignments.Contains(F13) &&
                UsbSettings.PlanProfile(Usb, saved, snapshot).Length == 0, "USB batch preserves name and verifies locks and mappings");
            await ExpectAsync<InvalidDataException>("USB batch refuses unchanged retry",
                () => manager.RunProfileAsync(Usb, saved, snapshot, wire, () => [Usb], default));
        }

        var interrupted = new SimulatedKeyboard();
        using (var wire = new ProbeHid(interrupted) { LoseAckAt = 2 })
        {
            var baseline = await interrupted.ProfileAsync();
            await ExpectAsync<IOException>("USB batch stops on second missing acknowledgement",
                () => manager.RunProfileAsync(Usb, baseline, snapshot, wire, () => [Usb], default));
            var partial = await interrupted.ProfileAsync();
            Check(manager.NeedsRecovery && partial.Locks == (baseline.Locks ^ 3) && wire.Changes.Count == 0,
                "USB batch preserves journal and skips remaining changes");
            await ExpectAsync<InvalidDataException>("USB batch blocks retry until recovery",
                () => manager.RunProfileAsync(Usb, partial, snapshot, wire, () => [Usb], default));
            var recovered = await manager.RunAsync(Usb, partial, null, wire, () => [Usb], default);
            Check(!manager.NeedsRecovery && recovered.Locks == (baseline.Locks ^ 1),
                "USB batch recovery only reverses ambiguous step");
        }

        var source = new SimulatedKeyboard();
        var original = await source.ProfileAsync();
        var folder = history();
        using var transport = new ProbeHid(source) { LoseAck = true };
        Task Execute(KeyboardState view, UsbChange? edit) =>
            new UsbSettings(folder).RunAsync(Usb, view, edit, transport, () => [Usb], default);
        await ExpectAsync<InvalidDataException>("external module cannot be written",
            () => Execute(original, new(240, null)));
        await ExpectAsync<IOException>("lost ACK leaves Manager journal", () => Execute(original, changes[0]));
        var live = await source.ProfileAsync();
        var moved = Usb with { Path = Usb.Path + "2" };
        await ExpectAsync<InvalidDataException>("recovery pinned to original port", () =>
            new UsbSettings(folder).RunAsync(moved, live, null, transport, () => [moved], default));
        await ExpectAsync<IOException>("pending blocks new changes", () => Execute(live, changes[1]));
        source.Flags ^= 1;
        var conflict = await source.ProfileAsync();
        await ExpectAsync<InvalidDataException>("recovery rejects unrelated lock change", () => Execute(conflict, null));
        source.Flags ^= 1;
        await ExpectAsync<IOException>("lost restore ACK", () => Execute(live, null));
        transport.LoseAck = false;
        await Execute(original, null);
        Check(transport.Changes.Count == 2 && !new UsbSettings(folder).NeedsRecovery,
            "restart after restoration is read-only");
        await Execute(original, changes[1]);
        var modified = await source.ProfileAsync();
        var path = (await folder.ListAsync()).First().Path;
        await File.WriteAllTextAsync(path, "{}");
        await ExpectAsync<InvalidDataException>("damaged original blocks undo", () => Execute(modified, null));
        Check(transport.Changes.Count == 3, "no writes on damaged recovery");
    }
}
