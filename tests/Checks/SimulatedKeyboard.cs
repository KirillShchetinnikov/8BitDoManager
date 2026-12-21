using BitDo.Devices;
using System.Text;

internal static partial class Offline
{
    // Independent of the plan: generate fresh input reports from the simulated keys and
    // pass every request through Reports' strict read-only allowlist.
    private sealed class SimulatedKeyboard : IKeyMappingSession
    {
        internal HidDevice[] Devices = [Usb];
        internal string Name = "Work";
        internal byte Flags = 5;
        internal byte Battery = 90;
        internal byte Macro;
        internal byte[][] MacroReports = [];
        internal bool OtherFirmware;
        internal bool NoOtherKeys;
        internal bool Incomplete;
        internal Assignment? SuperA;
        internal Assignment OrdinaryA = new(4, 12, 0xCD);
        internal byte TrialKey = Keys108.SuperA;
        internal readonly Dictionary<byte, Assignment?> Overrides = [];
        internal byte? DirectKey => Keys108.Buttons.Contains(TrialKey) ? null : TrialKey;
        internal readonly List<Assignment?> Attempts = [];
        internal int Reads;
        internal Action<int>? OnRead;
        internal Action<int>? OnChanged;
        internal bool IgnoreNext;

        public async Task<(IReadOnlyList<HidDevice>, KeyboardState)> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Reads++;
            OnRead?.Invoke(Reads);
            return (Devices, await ProfileAsync(token));
        }

        public Task SetMappingAsync(byte key, Assignment? assignment, (string Path, Backup Copy) original, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (key != TrialKey || assignment != null && assignment.Key != key) throw new Exception("Wrong key");
            Attempts.Add(assignment);
            if (!IgnoreNext) SetSlot(key, assignment);
            IgnoreNext = false;
            OnChanged?.Invoke(Attempts.Count);
            return Task.CompletedTask;
        }

        internal void SetSlot(byte key, Assignment? value)
        {
            if (key == Keys108.SuperA) SuperA = value;
            else Overrides[key] = value;
        }

        internal async Task<KeyboardState> ProfileAsync(CancellationToken token = default)
        {
            using var reports = ProfileReports();
            var state = await Retro108.ReadAsync(reports, token, directKey: DirectKey, details: MacroReports.Length != 0);
            return Incomplete ? state with { Responses = state.Responses.Skip(1).ToArray() } : state;
        }

        internal Reports ProfileReports()
        {
            var name = Encoding.BigEndianUnicode.GetBytes(Name);
            byte[][] pages = name.Length == 0 ? [Packet(0x80)] :
                name.Chunk(29).Select((part, i) => Packet([0x80, (byte)part.Length,
                    (byte)((i + 1) * 29 < name.Length ? 1 : 0), .. part])).ToArray();
            List<Assignment> keys = NoOtherKeys ? [] : [OrdinaryA, new(232, 1, 2), new(240, 7, 0x2900)];
            if (SuperA != null) keys.Add(SuperA);
            foreach (var (key, value) in Overrides)
            {
                keys.RemoveAll(a => a.Key == key);
                if (value != null) keys.Add(value);
            }
            var index = keys.Chunk(15).Select((part, i) =>
            {
                var report = Packet([0x81, .. part.SelectMany(a => new[] { a.Key, a.Type })]);
                if ((i + 1) * 15 < keys.Count) report[32] = 1;
                return report;
            }).DefaultIfEmpty(Packet(0x81));
            var empty = Keys108.Buttons.Append(TrialKey).Except(keys.Select(a => a.Key));
            var version = Version.ToArray();
            var tail = VersionTail.ToArray();
            if (OtherFirmware)
            {
                version[26]++; // 1.1.6r
                tail[12]++;    // matching checksum
            }
            return new Reports([
                .. pages, Packet(0x88, Flags), Packet(0x82, Macro), .. MacroReports,
                .. index,
                .. keys.Select(a => Packet([0x83, a.Key, a.Type, .. BitConverter.GetBytes(a.Value)])),
                .. empty.Select(key => Packet(0x83, key)),
                version, tail, Packet(6, 26, 0, 0xC8, 0x2D, 9, 0x52, 20, 1, 0, Battery, 2)
            ]);
        }
    }
}
