using BitDo.Devices;

internal static partial class Offline
{
    private static async Task CheckKeyProbesAsync(Func<BackupHistory> history)
    {
        static void Never() => throw new Exception("Unexpected pause");
        static bool Yes(string _) => true;
        foreach (var key in Keys108.Remappable)
        {
            if (KeyProtocol.Parse(Keys108.Name(key), "F13").Key != key ||
                KeyProtocol.Parse($"0x{key:X2}", "f13").Key != key)
                throw new Exception($"Ambiguous name {key:X2}");
            foreach (int fn in Enumerable.Range(13, 12))
            {
                var protocol = new KeyProtocol(key, fn);
                var set = protocol.Report(protocol.Target);
                var clear = protocol.Report(null);
                if (set.Length != 33 || set is not [0x52, 0xFA, 3, 12, 0, 0xAA, 9, 0x71, _, 7, 0, _, ..] ||
                    set[8] != key || set[11] != 0x68 + fn - 13 || set.Skip(12).Any(b => b != 0))
                    throw new Exception($"Wrong report {key:X2} F{fn}");
                set[11] = key;
                if (!clear.SequenceEqual(set)) throw new Exception($"Wrong reset {key:X2}");
            }
        }
        Check(KeyProtocol.Parse("SUPER-b", "F24").Target == new Assignment(232, 7, 0x7300) &&
            KeyProtocol.Parse("Num-Enter", "f14").Key == 0x58 &&
            KeyProtocol.Parse("enter", "F13").Key == 0x28, "111 unambiguous key names and codes, 1332 F13–F24 packets and resets");
        foreach (var (key, fn) in new[] { ("0x53", "F13"), ("Fn", "F13"), ("K9", "F13"),
                     ("A", "F12"), ("B", "F25"), ("K1", "F013") })
            await ExpectAsync<ArgumentException>($"reject {key} {fn}", () => Task.FromResult(KeyProtocol.Parse(key, fn)));
        await ExpectAsync<InvalidDataException>("refuse a report for the wrong external key", () =>
            Task.FromResult(KeyProtocol.Parse("K1", "F13").Report(new(241, 7, 0x6800))));

        foreach (bool occupied in new[] { false, true })
        {
            foreach (var key in Keys108.Remappable)
            {
                var keyboard = new SimulatedKeyboard { TrialKey = key, NoOtherKeys = true, Name = "Основной" };
                var protocol = new KeyProtocol(key, 13 + key % 12);
                Assignment? before = occupied ? new(key, 12, 0xCD) : null;
                keyboard.SetSlot(key, before);
                byte other = key == 4 ? (byte)5 : (byte)4;
                keyboard.SetSlot(other, new(other, 7, 0x06E0));
                var original = await keyboard.ProfileAsync();
                using var wire = new ProbeHid(keyboard);
                var files = history();
                var probe = new KeyProbe(Usb, () => keyboard.Devices, wire, files, protocol);
                bool pause = false;
                var result = await probe.RunAsync(false, question =>
                    question.Contains(protocol.Name) && question.Contains(protocol.Shortcut), () =>
                    {
                        if (pause || wire.Changes.Single() != protocol.Target) throw new Exception("Unexpected pause");
                        pause = true;
                    });
                var copies = await files.ListAsync();
                if (result != TrialResult.Restored || !pause || !wire.ChangedKeys.SequenceEqual([key, key]) ||
                    !wire.Changes.SequenceEqual([protocol.Target, before]) || copies.Count != 2 ||
                    copies.Any(c => c.Copy?.State.DirectKey != protocol.DirectKey || c.Copy == null) ||
                    BackupComparison.Differences(original, await keyboard.ProfileAsync()).Any() ||
                    File.Exists(Path.Combine(files.Folder, "SuperA.pending")))
                    throw new Exception($"Probe {key:X2} failed (occupied={occupied})");
            }
            Check(true, $"USB simulation and two verified checkpoints for all 111 keys (occupied={occupied})");
        }

        var board = new SimulatedKeyboard { TrialKey = 240, Name = "" };
        using var stream = new ProbeHid(board) { LoseAck = true };
        var folder = history();
        KeyProbe Probe(byte key = 240, int fn = 24) => new(Usb, () => board.Devices, stream, folder, new(key, fn));
        await ExpectAsync<InvalidDataException>("unnamed profile cannot activate a new key trial",
            () => Probe().RunAsync(false, Yes, Never));
        board.Name = "Основной";
        await ExpectAsync<IOException>("K1 lost acknowledgement keeps its receipt", () => Probe().RunAsync(false, Yes, Never));
        stream.LoseAck = false;
        await ExpectAsync<InvalidDataException>("K8 cannot recover K1", () => Probe(235).RunAsync(true, Yes, Never));
        await ExpectAsync<InvalidDataException>("wrong function cannot recover K1", () => Probe(240, 13).RunAsync(true, Yes, Never));
        await ExpectAsync<InvalidDataException>("legacy Super A cannot recover K1", () =>
            new KeyProbe(Usb, () => board.Devices, stream, folder).RunAsync(true, Yes, Never));
        board.SetSlot(232, null);
        await ExpectAsync<InvalidDataException>("another key changed while disconnected", () => Probe().RunAsync(true, Yes, Never));
        board.SetSlot(232, new(232, 1, 2));
        Check(await Probe().RunAsync(true, Yes, Never) == TrialResult.Restored &&
            stream.Changes.SequenceEqual([new Assignment(240, 7, 0x7300), new Assignment(240, 7, 0x2900)]) &&
            stream.ChangedKeys is [240, 240], "restart restores K1 only once and keeps Super B");

        var empty = new SimulatedKeyboard { TrialKey = 0x58, NoOtherKeys = true };
        var verifyFiles = history();
        var numEnter = KeyProtocol.Parse("Num-Enter", "F14");
        using var first = new ProbeHid(empty);
        var trial = new KeyProbe(Usb, () => empty.Devices, first, verifyFiles, numEnter);
        Check(await trial.RunAsync(false, Yes, () => { }) == TrialResult.Restored && trial.CompletedCopy != null,
            "completed trial identifies its original checkpoint");
        using var second = new ProbeHid(empty);
        var verify = new KeyProbe(Usb, () => empty.Devices, second, verifyFiles, numEnter);
        empty.Battery--;
        await verify.VerifyAsync(trial.CompletedCopy!);
        empty.SetSlot(0x58, numEnter.Target);
        await ExpectAsync<InvalidDataException>("detect a stale mapping after reconnect",
            () => verify.VerifyAsync(trial.CompletedCopy!));
        Check(second.Changes.Count == 0 && (await verifyFiles.ListAsync()).Count == 2,
            "reconnection verification never writes or starts another trial");

        var series = new SimulatedKeyboard { Name = "Work" };
        var baseline = await series.ProfileAsync();
        using var reports = new ProbeHid(series);
        var checkpoints = history();
        KeyProbe Step(int n) => new(Usb, () => series.Devices, reports, checkpoints, new(Keys108.SuperA, n));
        for (int n = 14; n <= 24; n++)
        {
            var probe = Step(n);
            var pause = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var run = probe.RunSeriesStepAsync(baseline, () => { pause.SetResult(); return next.Task; });
            await Task.WhenAny(pause.Task, run).WaitAsync(TimeSpan.FromSeconds(10));
            if (run.IsCompleted || series.SuperA != new Assignment(Keys108.SuperA, 7, (uint)(n + 91) << 8))
                throw new Exception($"Missing pause at F{n}");
            next.SetResult();
            if (await run != TrialResult.Restored || series.SuperA != null) throw new Exception("Series restore");
            await probe.VerifyAsync(probe.CompletedCopy!);
        }
        Check(reports.Changes.Count == 22 && (await checkpoints.ListAsync()).Count == 22,
            "F14–F24 wait for the operator and restore Super A before each next step");
        series.Flags ^= 1;
        await ExpectAsync<InvalidDataException>("series stops on changed settings before another write",
            () => Step(18).RunSeriesStepAsync(baseline, () => Task.CompletedTask));
        series.Flags ^= 1;
        series.SuperA = CopyAction;
        var occupiedState = await series.ProfileAsync();
        await ExpectAsync<InvalidOperationException>("series refuses occupied Super A",
            () => Step(18).RunSeriesStepAsync(occupiedState, () => Task.CompletedTask));
        await ExpectAsync<InvalidOperationException>("series refuses other source keys",
            () => Probe().RunSeriesStepAsync(baseline, () => Task.CompletedTask));
        Check(reports.Changes.Count == 22, "failed series guards send no assignment");
    }
}
