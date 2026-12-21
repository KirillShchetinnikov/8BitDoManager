using BitDo.Devices;
using System.Text;

internal static partial class Offline
{
    // Independent of the plan: generate fresh input reports from the simulated keys and
    // pass every request through Reports' strict read-only allowlist.
    private sealed class SimulatedKeyboard : ISuperASession
    {
        internal HidDevice[] Devices = [Usb];
        internal string Name = "Work";
        internal byte Flags = 5;
        internal byte Battery = 90;
        internal byte Macro;
        internal bool OtherFirmware;
        internal bool NoOtherKeys;
        internal bool Incomplete;
        internal Assignment? SuperA;
        internal Assignment OrdinaryA = new(4, 12, 0xCD);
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

        public Task SetSuperAAsync(Assignment? assignment, (string Path, Backup Copy) original, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (assignment != null && assignment.Key != Keys108.SuperA) throw new Exception("Wrong key");
            Attempts.Add(assignment);
            if (!IgnoreNext) SuperA = assignment;
            IgnoreNext = false;
            OnChanged?.Invoke(Attempts.Count);
            return Task.CompletedTask;
        }

        internal async Task<KeyboardState> ProfileAsync(CancellationToken token = default)
        {
            using var reports = ProfileReports();
            var state = await Retro108.ReadAsync(reports, token);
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
            var index = keys.SelectMany(a => new[] { a.Key, a.Type }).ToArray();
            var version = Version.ToArray();
            var tail = VersionTail.ToArray();
            if (OtherFirmware)
            {
                version[26]++; // 1.1.6r
                tail[12]++;    // matching checksum
            }
            return new Reports([
                .. pages, Packet(0x88, Flags), Packet(0x82, Macro),
                Packet([0x81, .. index]),
                .. keys.Select(a => Packet([0x83, a.Key, a.Type, .. BitConverter.GetBytes(a.Value)])),
                .. Keys108.Buttons.Except(keys.Select(a => a.Key)).Select(key => Packet(0x83, key)),
                version, tail, Packet(6, 26, 0, 0xC8, 0x2D, 9, 0x52, 20, 1, 0, Battery, 2)
            ]);
        }
    }
}
