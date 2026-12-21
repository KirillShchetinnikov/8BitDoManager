using BitDo.Devices;
using System.Text;

internal static partial class Offline
{
    internal static async Task CheckProfileNameAsync()
    {
        var keyboard = new SimulatedKeyboard { Name = "", SuperA = F13 };
        async Task<Backup> Read() => Backup.Capture(Usb, await keyboard.ProfileAsync(), DateTimeOffset.UtcNow, true);
        var source = await Read();
        var profile = new LocalProfile("Игры", DateTimeOffset.UtcNow, source);
        var plan = ProfileNameProtocol.Describe(profile, source);
        Check(plan.EndsWith("52700800041804330440044B" + new string('0', 42)) &&
            !plan.Contains("52FA") && !plan.Contains("527000") && keyboard.Attempts.Count == 0,
            "only one nonempty big-endian name command for Игры, no key changes or clear");
        foreach (var name in new[] { "", " ", " Игры ", "\0", "\uD800", "A\u00ff", "A\u0100", new string('я', 31) })
            await ExpectAsync<InvalidDataException>("no packet for a blank, noncanonical or lossy name",
                () => Task.FromResult(ProfileNameProtocol.Reports(name)));

        foreach (var length in new[] { 1, 14, 15, 29, 30 })
        {
            var name = new string('Ф', length);
            var pages = ProfileNameProtocol.Reports(name);
            var expected = Encoding.BigEndianUnicode.GetBytes(name);
            keyboard.Name = name;
            Check(pages.Count == (length * 2 + 28) / 29 && pages.Select((p, i) => p.Length == 33 &&
                p[0] == 0x52 && p[1] == 0x70 && p[2] == Math.Min(29, expected.Length - i * 29) &&
                p[3] == (i == pages.Count - 1 ? 0 : 1) && p.Skip(4 + p[2]).All(b => b == 0)).All(v => v) &&
                pages.SelectMany(p => p.Skip(4).Take(p[2])).SequenceEqual(expected) &&
                ProfileNamePlan.Compare(profile with { Name = name }, await Read()) == ProfileNameStatus.Matches,
                $"exact UTF-16BE bytes, padding and readback for {length} units in {pages.Count} reports");
        }

        ProfileNameStatus Compare(Backup? current) => ProfileNamePlan.Compare(profile, current);
        keyboard.Name = "";
        keyboard.Battery--;
        Check(Compare(await Read()) == ProfileNameStatus.Ready && Compare(null) == ProfileNameStatus.NoReading,
            "new telemetry permitted, cached or missing reading cannot approve a plan");
        keyboard.SuperA = null;
        Check(Compare(await Read()) == ProfileNameStatus.SettingsChanged, "loss of stored F13 blocks the name plan");
        keyboard.SuperA = F13;
        keyboard.Flags ^= 1;
        Check(Compare(await Read()) == ProfileNameStatus.SettingsChanged, "lock drift blocks the name plan");
        keyboard.Flags ^= 1;
        keyboard.Name = "Work";
        var named = await Read();
        Check(Compare(named) == ProfileNameStatus.AlreadyNamed &&
            ProfileNamePlan.Compare(profile with { Source = named }, source) == ProfileNameStatus.AlreadyNamed,
            "never replace an existing name or reinterpret a named source as blank");
        keyboard.Name = "\0";
        Check(Compare(await Read()) == ProfileNameStatus.InvalidName, "NUL in a nonempty record is not a blank profile");
        keyboard.Name = "";
        keyboard.Macro = 241;
        Check(Compare(await Read()) == ProfileNameStatus.Macros, "macro bodies unavailable");
        keyboard.Macro = 0;
        keyboard.OrdinaryA = new(4, 99, 123);
        Check(Compare(await Read()) == ProfileNameStatus.UnknownSettings, "unknown mapping prevents preparation");
        Check(Compare(source with { Device = source.Device with { Product = 0x520A } }) == ProfileNameStatus.WiredOnly &&
            Compare(source with { Device = source.Device with { Revision = 0x113 } }) == ProfileNameStatus.UnsupportedVersion &&
            Compare(source with { State = source.State with { Firmware = null } }) == ProfileNameStatus.UnsupportedVersion &&
            Compare(source with { State = source.State with { Responses = source.State.Responses.SkipLast(1).ToArray() } }) ==
                ProfileNameStatus.Incomplete, "require full USB data with a known keyboard and firmware");
        await CheckNameProbeAsync();
    }
}
