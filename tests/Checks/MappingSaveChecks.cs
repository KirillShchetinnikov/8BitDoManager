using BitDo.Devices;

internal static partial class Offline
{
    private static async Task CheckMappingSaveAsync(Func<BackupHistory> history)
    {
        var empty = await new SimulatedKeyboard { NoOtherKeys = true }.ProfileAsync();
        int tested = 0;
        foreach (byte key in Keys108.Remappable)
        {
            for (ushort usage = 0x6800; usage <= 0x7300; usage += 256)
            {
                var plan = new KeyMappingPlan(Usb, empty, key, usage);
                bool allowed = key == 233 || usage == 0x6800 && key is 232 or 4 or 88 or 228;
                if (plan.UsbTested != allowed) throw new Exception($"Unexpected USB status {key}/{usage}");
                if (!allowed) continue;
                var keyboard = new SimulatedKeyboard { NoOtherKeys = true, TrialKey = key };
                var copies = history();
                var save = new KeyMappingSave(plan, copies, keyboard);
                if (await save.UndoAsync() != TrialResult.ViewOnly ||
                    await save.SaveAsync() != TrialResult.Applied || await save.SaveAsync() != TrialResult.Applied ||
                    !(await keyboard.ProfileAsync()).Assignments.SequenceEqual([plan.After!]) ||
                    (await copies.ListAsync()).Count != 1 || keyboard.Attempts.Count != 1 ||
                    await save.UndoAsync() != TrialResult.Restored || await save.UndoAsync() != TrialResult.Restored ||
                    (await keyboard.ProfileAsync()).Assignments.Count != 0 || (await copies.ListAsync()).Count != 2 ||
                    !keyboard.Attempts.SequenceEqual([plan.After, null]))
                    throw new Exception($"Save/undo failed {key}/{usage}");
                tested++;
            }
        }
        Check(tested == 16, "only 16 USB-tested transitions persist until explicit undo, with two checkpoints");

        var blocked = new SimulatedKeyboard();
        var baseline = await blocked.ProfileAsync();
        foreach (var plan in new KeyMappingPlan[]
        {
            new(Usb, baseline, 240, 0x6800), new(Usb, baseline, 4, 0x6800),
            new(Usb, baseline, 233, 0x6801), new(Usb, baseline, 233, 0x06E0),
            new(Usb, empty, 232, 0x6900), new(Usb, empty with { Profile = "" }, 233, 0x6800)
        })
            if (await new KeyMappingSave(plan, history(), blocked).SaveAsync() != TrialResult.ViewOnly)
                throw new Exception("Unexpected save");
        Check(blocked.Reads == 0 && blocked.Attempts.Count == 0, "unsupported saves never open a session");

        var interrupted = new KeyMappingSave(new SuperAPlan(Usb, baseline, 0x6800), history(), blocked);
        blocked.OnChanged = _ => throw new IOException();
        await ExpectAsync<IOException>("lost save reply", () => interrupted.SaveAsync());
        blocked.OnChanged = null;
        Check(await interrupted.SaveAsync() == TrialResult.Applied && blocked.Attempts.Count == 1,
            "retry verifies the saved mapping without replay");
        blocked.Flags = 2;
        await ExpectAsync<InvalidDataException>("undo refuses unrelated edits", () => interrupted.UndoAsync());
        Check(blocked.Attempts.Count == 1 && blocked.SuperA == F13, "conflict preserves the saved mapping");
    }
}
