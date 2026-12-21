using System.Text;

namespace BitDo.Devices;

public enum ProfileNameStatus
{
    Ready, Matches, NoReading, WiredOnly, UnsupportedVersion, Incomplete, Macros, UnknownSettings,
    SettingsChanged, AlreadyNamed, InvalidName
}

// Compares already decoded snapshots only. No transport or hardware command belongs in Manager.
public static class ProfileNamePlan
{
    public static ProfileNameStatus Compare(LocalProfile profile, Backup? current)
    {
        if (LocalProfile.ValidName(profile.Name) != profile.Name) return ProfileNameStatus.InvalidName;
        var source = profile.Source;
        if (CheckUsb(source) is { } sourceError) return sourceError;
        if (current == null) return ProfileNameStatus.NoReading;
        if (CheckUsb(current) is { } error) return error;
        if (BackupComparison.Differences(source.State, current.State).Any(c => c.Field != Field.Profile))
            return ProfileNameStatus.SettingsChanged;
        if (current.State.Profile == profile.Name)
            return ExactName(current.State, profile.Name) ? ProfileNameStatus.Matches : ProfileNameStatus.InvalidName;
        if (source.State.Profile != "" || current.State.Profile != "") return ProfileNameStatus.AlreadyNamed;
        // A zero-length record and an existing entry decoded as an empty string are different.
        return ExactName(source.State, "") && ExactName(current.State, "")
            ? ProfileNameStatus.Ready : ProfileNameStatus.InvalidName;
    }

    private static bool ExactName(KeyboardState state, string name)
    {
        var remaining = Encoding.BigEndianUnicode.GetBytes(name).AsSpan();
        foreach (var hex in state.Responses)
        {
            var frame = Convert.FromHexString(hex);
            if (frame.Length != 33 || frame[0] != 0x54 || frame[1] != 0x80) return false;
            int count = Math.Min(remaining.Length, 29);
            if (frame[2] != count || !frame.AsSpan(4, count).SequenceEqual(remaining[..count])) return false;
            remaining = remaining[count..];
            if (remaining.IsEmpty) return frame[3] == 0;
            if (frame[3] != 1) return false;
        }
        return false;
    }

    internal static ProfileNameStatus? CheckUsb(Backup snapshot)
    {
        var state = snapshot.State;
        if (snapshot.Device is not { Vendor: 0x2DC8, Product: 0x5209, UsagePage: 0x8C, Usage: 1 })
            return ProfileNameStatus.WiredOnly;
        if (snapshot.Device.Revision != 0x0114 || state.Firmware != "1.1.5r")
            return ProfileNameStatus.UnsupportedVersion;
        if (state.Responses.Count == 0 || state.Responses[^1].Length != 66 || Convert.FromHexString(state.Responses[^1]) is not
            [0x54, 6, _, _, 0xC8, 0x2D, 9, 0x52, ..])
            return ProfileNameStatus.Incomplete;
        if (state.MacroKeys.Count != 0) return ProfileNameStatus.Macros;
        if (state.Locks > 7 || !state.Assignments.All(KeyMappingTrial.KnownAction))
            return ProfileNameStatus.UnknownSettings;
        foreach (var response in state.Responses.Where(s => s.StartsWith("5483", StringComparison.OrdinalIgnoreCase)))
        {
            if (Convert.FromHexString(response).AsSpan(8, 3).ContainsAnyExcept((byte)0))
                return ProfileNameStatus.UnknownSettings;
        }
        if (!IndexMatches(state)) return ProfileNameStatus.Incomplete;
        return null;
    }

    // 83 is also queried for buttons absent from 81. Refuse ambiguous readings even
    // when the usual read-only view can show an assignment from the direct query.
    private static bool IndexMatches(KeyboardState state)
    {
        var assignments = state.Assignments.ToDictionary(a => a.Key, a => a.Type);
        foreach (var hex in state.Responses.Where(s => s.StartsWith("5481", StringComparison.OrdinalIgnoreCase)))
        {
            var report = Convert.FromHexString(hex);
            for (int i = 2; i < 32; i += 2)
            {
                if (report[i] == 0) return assignments.Count == 0 && !report.AsSpan(i).ContainsAnyExcept((byte)0);
                if (!assignments.Remove(report[i], out byte type) || type != report[i + 1]) return false;
            }
            if (report[32] == 0) return assignments.Count == 0;
        }
        return false;
    }
}
