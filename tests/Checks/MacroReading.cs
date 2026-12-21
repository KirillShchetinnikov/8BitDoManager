using BitDo.Devices;

internal static partial class Offline
{
    private static async Task CheckMacroReading()
    {
        byte[] value = [1, 1, 0, 8, .. Enumerable.Repeat(new byte[] { 129, 4, 0, 1, 4, 0 }, 4).SelectMany(a => a)];
        Reports Input(byte offset) => new([Profile, Locks, Packet(0x82, 233), Packet(0x84, 233, 2, 0, 4, 16),
            Packet([0x86, 233, 1, 0, 0, 26, .. value[..26]]), Packet([0x86, 233, 0, offset, 0, 2, .. value[26..]]),
            Index, .. Keys108.Buttons.Select(k => Packet(0x83, k)), Version, VersionTail, Packet(6, 0, 0, 200, 45, 9, 82)]);
        using var wire = Input(26);
        var state = await Retro108.ReadAsync(wire, default, details: true);
        var copy = Backup.Capture(Usb, state, DateTimeOffset.UtcNow, true);
        await BackupFile.ValidateAsync(copy, default);
        Check(state.MacroData?.Single() == new HardwareMacro(233, "А", Convert.ToHexString(value)) &&
            wire.Sent.Contains("5284E9") && wire.Sent.Contains("5286E9"), "macro name, split payload and capture replay");
        var bad = state with { MacroData = [state.MacroData!.Single() with { Name = "Fake" }] };
        try { await BackupFile.ValidateAsync(copy with { State = bad }, default); throw new Exception("macro mismatch"); }
        catch (InvalidDataException) { Check(BackupComparison.Differences(state, bad).Any(), "macro content in comparison"); }
        using var wrong = Input(25);
        try { await Retro108.ReadAsync(wrong, default, details: true); throw new Exception("offset"); }
        catch (InvalidDataException) { Check(true, "reject overlapping macro packets"); }
    }
}
