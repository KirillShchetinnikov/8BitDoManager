using BitDo.Devices;
using System.Text;
using NameResult = ProfileNameProbe.Result;

internal static partial class Offline
{
    // Reject every non-reader packet except a correctly framed, nonempty name.
    private sealed class NameHid(SimulatedKeyboard keyboard) : MemoryStream
    {
        private Reports? reading;
        private readonly List<byte> bytes = [];
        private bool ack;
        internal Action<int>? OnReading;
        internal Action? OnName;
        internal byte[] Reply = Packet(0xE4, 8);
        internal int Sent, Reads;
        internal int DisconnectAt;
        internal bool IgnoreName;
        internal bool Silent;

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> packet, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            var data = packet.Span;
            if (ack) throw new Exception("Missing name ACK read");
            if (data is [0x52, 0x70, ..])
            {
                if (data.Length != 33 || data[2] is 0 or > 29 || data[3] > 1 || data[3] == 1 && data[2] != 29 ||
                    data[(4 + data[2])..].ContainsAnyExcept((byte)0) || bytes.Count + data[2] > 60)
                    throw new Exception("Invalid name fragment or clear");
                if (++Sent == DisconnectAt) throw new IOException("Disconnected");
                bytes.AddRange(data.Slice(4, data[2]));
                if (data[3] == 0)
                {
                    if (!IgnoreName) keyboard.Name = new UnicodeEncoding(true, false, true).GetString(bytes.ToArray());
                    OnName?.Invoke();
                    ack = true;
                }
                return ValueTask.CompletedTask;
            }
            if (data is [0x52, 0x80, ..])
            {
                Reads++;
                OnReading?.Invoke(Reads);
                reading?.Dispose();
                reading = keyboard.ProfileReports();
            }
            return reading!.WriteAsync(packet, token);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (!ack) return await reading!.ReadAsync(buffer, token);
            ack = false;
            if (Silent) await Task.Delay(Timeout.Infinite, token);
            if (Reply.Length == 0) throw new IOException("Lost ACK");
            Reply.CopyTo(buffer);
            return Reply.Length;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) reading?.Dispose();
            base.Dispose(disposing);
        }
    }

    private static async Task CheckNameProbeAsync()
    {
        var temp = Directory.CreateTempSubdirectory("8bd-name-");
        try
        {
            var keyboard = new SimulatedKeyboard { Name = "", SuperA = F13 };
            var source = Backup.Capture(Usb, await keyboard.ProfileAsync(), DateTimeOffset.UtcNow, true);
            var store = new LocalProfiles(Path.Combine(temp.FullName, "Profiles"));
            var path = (await store.CreateAsync("Основной", source)).Path;
            var longName = new string('я', 13) + "🎮" + new string('ю', 15);
            var multi = (await store.CreateAsync(longName, source)).Path;
            var history = new BackupHistory(Path.Combine(temp.FullName, "Backups", "ProfileName"));
            static bool Yes(LocalProfile _) => true;
            static bool Never(LocalProfile _) => throw new Exception("Unexpected confirmation");
            ProfileNameProbe Probe(NameHid wire) => new(Usb, () => keyboard.Devices, wire, history);

            using var idle = new NameHid(keyboard);
            Check(await Probe(idle).RunAsync(path, null) == NameResult.Unchanged &&
                await Probe(idle).RunAsync(path, _ => false) == NameResult.Declined && idle.Sent == 0 &&
                !Directory.Exists(history.Folder), "verification and cancelled confirmation leave a blank keyboard alone");
            var pending = Path.Combine(temp.FullName, "Backups", "SuperA", "SuperA.pending");
            Directory.CreateDirectory(Path.GetDirectoryName(pending)!);
            File.WriteAllText(pending, "pending");
            await ExpectAsync<InvalidOperationException>("unfinished Super A recovery blocks naming",
                () => Probe(idle).RunAsync(path, Never));
            File.Delete(pending);
            await ExpectAsync<IOException>("block after a USB path change",
                () => Probe(idle).RunAsync(path, _ => { keyboard.Devices = [Usb with { Path = Usb.Path + "2" }]; return true; }));
            keyboard.Devices = [Usb];
            await ExpectAsync<InvalidDataException>("changes made while confirming block naming",
                () => Probe(idle).RunAsync(path, _ => { keyboard.Flags ^= 1; return true; }));
            keyboard.Flags ^= 1;
            await ExpectAsync<IOException>("failed checkpoint stops before sending a name",
                () => new ProfileNameProbe(Usb, () => [Usb], idle, new BackupHistory(path)).RunAsync(path, Yes));
            Check(idle.Sent == 0, "no name command after failed checks");

            using var swapped = new NameHid(keyboard);
            swapped.OnReading = n =>
            {
                if (n == 3) File.WriteAllText(Directory.GetFiles(history.Folder, "*.8bd.json").Single(), "broken");
            };
            await ExpectAsync<InvalidDataException>("damaged fresh checkpoint prevents naming",
                () => Probe(swapped).RunAsync(path, Yes));
            var otherStore = new LocalProfiles(Path.Combine(temp.FullName, "Other"));
            var other = await otherStore.CreateAsync("Основной", source with { CapturedAt = source.CapturedAt.AddDays(-1) });
            var original = File.ReadAllBytes(path);
            await ExpectAsync<InvalidDataException>("a valid replacement file after confirmation cannot be used",
                () => Probe(idle).RunAsync(path, _ => { File.Copy(other.Path, path, true); return true; }));
            File.WriteAllBytes(path, original);
            Check(swapped.Sent == 0 && idle.Sent == 0, "neither file substitution sends a command");

            using var wire = new NameHid(keyboard);
            var probe = Probe(wire);
            keyboard.Battery--;
            Check(await probe.RunAsync(multi, p => p.Name == longName) == NameResult.Applied &&
                wire.Sent == 3 && wire.Reads == 4 && keyboard.Name == longName &&
                (await BackupFile.OpenAsync(probe.Checkpoint!)).State.BatteryEstimate == keyboard.Battery &&
                (await history.ListAsync()).Count(e => e.Copy?.State.Profile == longName) == 1 &&
                BackupComparison.Differences(source.State, await keyboard.ProfileAsync()).SequenceEqual([new Change(Field.Profile)]),
                "three fragments including split emoji, one ACK and exact name-only change between two fresh backups");
            Check(await Probe(wire).RunAsync(multi, Never) == NameResult.Matches && wire.Sent == 3,
                "same profile on restart needs neither confirmation nor a second write");

            keyboard.Name = "";
            using var lost = new NameHid(keyboard) { Reply = [] };
            var interrupted = Probe(lost);
            await ExpectAsync<IOException>("no success after a lost name ACK", () => interrupted.RunAsync(path, Yes));
            await ExpectAsync<InvalidOperationException>("no retry on an interrupted name stream",
                () => interrupted.RunAsync(path, Yes));
            using var verify = new NameHid(keyboard);
            Check(await Probe(verify).RunAsync(path, null) == NameResult.Matches && verify.Sent == 0 &&
                lost.Sent == 1 && File.Exists(interrupted.Checkpoint), "verify name and settings read-only after reconnect");

            keyboard.Name = "";
            using var broken = new NameHid(keyboard) { DisconnectAt = 2 };
            await ExpectAsync<IOException>("disconnect between name fragments stops the sequence",
                () => Probe(broken).RunAsync(multi, Yes));
            Check(broken.Sent == 2 && keyboard.Name == "", "no retry or reset for an incomplete name");
            using var cancel = new CancellationTokenSource();
            using var cancelled = new NameHid(keyboard) { OnReading = n => { if (n == 3) cancel.Cancel(); } };
            await ExpectAsync<OperationCanceledException>("cancellation after checkpoint prevents naming",
                () => Probe(cancelled).RunAsync(path, Yes, cancel.Token));
            using var silent = new NameHid(keyboard) { Silent = true };
            await ExpectAsync<TimeoutException>("missing name ACK times out", () => Probe(silent).RunAsync(path, Yes));
            Check(cancelled.Sent == 0 && silent.Sent == 1, "no retry on cancellation or timeout");
            keyboard.Name = "";
            using var ignored = new NameHid(keyboard) { IgnoreName = true };
            await ExpectAsync<InvalidDataException>("ACK without an effect is not success",
                () => Probe(ignored).RunAsync(path, Yes));
            using var invalid = new NameHid(keyboard) { Reply = Packet(0xE4, 8, 1) };
            await ExpectAsync<InvalidDataException>("unexpected name ACK is not success",
                () => Probe(invalid).RunAsync(path, Yes));
            keyboard.Name = "";
            using var drift = new NameHid(keyboard) { OnName = () => keyboard.SuperA = null };
            await ExpectAsync<InvalidDataException>("name matches but settings changed after the command",
                () => Probe(drift).RunAsync(path, Yes));
            Check(ignored.Sent == 1 && invalid.Sent == 1 && drift.Sent == 1 && keyboard.Name == "Основной",
                "no clearing, repair or automatic retry when the result is uncertain");

            var factory = new SimulatedKeyboard { Name = "", NoOtherKeys = true, Flags = 0 };
            var blank = Backup.Capture(Usb, await factory.ProfileAsync(), DateTimeOffset.UtcNow, true);
            var simple = (await store.CreateAsync("Работа", blank)).Path;
            using var naming = new NameHid(factory);
            var setup = new ProfileNameProbe(Usb, () => factory.Devices, naming, history);
            Check(await setup.RunAsync(simple, Yes) == NameResult.Applied && naming.Sent == 1 &&
                factory.SuperA == null, "one short name on factory state, Super A still blank");
            using var mapping = new ProbeHid(factory);
            var trial = new SuperAProbe(Usb, () => factory.Devices, mapping, new BackupHistory(Path.GetDirectoryName(pending)!));
            bool paused = false;
            Check(await trial.RunAsync(false, _ => true, () => paused = factory.Name == "Работа" && factory.SuperA == F13)
                == TrialResult.Restored && paused && factory.Name == "Работа" && factory.SuperA == null &&
                BackupComparison.Differences(blank.State, await factory.ProfileAsync()).SequenceEqual([new Change(Field.Profile)]),
                "separate simulated Super A trial restores the empty key and retains the new profile name");
        }
        finally { temp.Delete(true); }
    }
}
