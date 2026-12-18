using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Serialization;

namespace BitDo.Devices;

public sealed record KeyboardState(string Profile, byte Locks,
    IReadOnlyList<Assignment> Assignments, IReadOnlyList<byte> MacroKeys,
    string? Firmware, byte? BatteryEstimate)
{
    [JsonRequired]
    public IReadOnlyList<string> Responses { get; init; } = [];
}

public sealed record Assignment(byte Key, byte Type, uint Value)
{
    [JsonIgnore]
    public string Hex => $"{Type:X2} {Value & 255:X2} {Value >> 8 & 255:X2} {Value >> 16 & 255:X2} {Value >> 24:X2}";
}

// Wire reference: OpenBitdo, dossiers/5209/jp108_hid.toml. No mode change or handshake.
internal sealed class Retro108(Stream stream, CancellationToken token)
{
    private readonly List<string> responses = [];
    private enum Query : byte { Battery = 0x06, Profile = 0x80, Index = 0x81, Macros = 0x82, Mapping = 0x83, Locks = 0x88 }

    public static async Task<KeyboardState> ReadAsync(Stream stream, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            return await new Retro108(stream, limit.Token).ReadProfileAsync();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("HID");
        }
    }

    private async Task<byte[]> QueryAsync(Query command, byte key = 0)
    {
        if (command == Query.Mapping ? !Keys108.IsKnown(key) :
            key != 0 || command is not (Query.Battery or Query.Profile or Query.Index or Query.Macros or Query.Locks))
            throw new InvalidDataException("Unsupported HID request.");

        token.ThrowIfCancellationRequested();
        var request = new byte[33];
        request[0] = 0x52;
        request[1] = (byte)command;
        request[2] = key;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(1000);
        await stream.WriteAsync(request, timeout.Token);
        return await ReceiveAsync(command, key);
    }

    private async Task<byte[]> ReadReportAsync(CancellationToken cancellation)
    {
        var report = new byte[33];
        int length = await stream.ReadAsync(report, cancellation);
        if (length > 0) responses.Add(Convert.ToHexString(report, 0, length));
        if (length != report.Length) throw new InvalidDataException("HID report length");
        return report;
    }

    private async Task<byte[]> ReceiveAsync(Query command, byte key = 0)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(1000);
        var report = await ReadReportAsync(timeout.Token);
        if (report[0] != 0x54 || report[1] != (byte)command ||
            (command == Query.Mapping && report[2] != key))
            throw new InvalidDataException($"HID 0x{(byte)command:X2} / 0x{key:X2}");
        return report;
    }

    private async Task<KeyboardState> ReadProfileAsync()
    {
        string profile = await ReadNameAsync();
        byte locks = (await QueryAsync(Query.Locks))[2];
        var macros = await ReadMacrosAsync();
        var assignments = new List<Assignment>();
        var index = await ReadIndexAsync();
        // Verify all ten accessory buttons directly, even with an empty mapping index.
        foreach (byte key in index.Keys.Union(Keys108.Buttons))
        {
            var data = await QueryAsync(Query.Mapping, key);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4));
            if (index.TryGetValue(key, out byte type) && data[3] != type)
                throw new InvalidDataException($"HID 0x83 / 0x{key:X2}");
            if (data[3] != 0 || value != 0) assignments.Add(new(key, data[3], value));
        }
        // Optional telemetry may differ between revisions. Stop on an unexpected response.
        string? firmware = null;
        byte? estimate = null;
        try
        {
            firmware = await ReadFirmwareAsync();
            var battery = await QueryAsync(Query.Battery);
            if (BinaryPrimitives.ReadUInt16LittleEndian(battery.AsSpan(4)) == 0x2DC8 &&
                BinaryPrimitives.ReadUInt16LittleEndian(battery.AsSpan(6)) == 0x5209 && battery[11] <= 100)
                estimate = battery[11];
        }
        catch (InvalidDataException) { }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        return new(profile, locks, assignments.AsReadOnly(), macros.AsReadOnly(), firmware, estimate)
        {
            Responses = responses.AsReadOnly()
        };
    }

    // Exact read-version request used by the vendor's -r mode. Never accept a command or payload from callers.
    private async Task<string> ReadFirmwareAsync()
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(1000);
        byte[] request = [0xB2, 0xAA, 0x55, 0x03, 0xFC, 0x01, 0x60, 0x60, .. new byte[25]];
        await stream.WriteAsync(request, limit.Token);
        var first = await ReadReportAsync(limit.Token);
        if (first is not [0xB1, 0xAA, 0x55, 40, 0xD7, _, 0xA3, 1, 0x60, 0, ..])
            throw new InvalidDataException("HID 0xB1");
        var tail = await ReadReportAsync(limit.Token);
        if (tail[0] != 0xB1) throw new InvalidDataException("HID 0xB1");

        byte[] data = [.. first, .. tail.AsSpan(1)];
        int sum = 0;
        for (int i = 6; i < 44; i++) sum += data[i];
        if (sum != BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(44)))
            throw new InvalidDataException("HID 0xB1 checksum");
        var version = Encoding.ASCII.GetString(data, 22, 10).TrimEnd('\0');
        if (version.Length == 0 || version.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-')))
            throw new InvalidDataException("HID 0xB1 version");
        return version;
    }

    private async Task<string> ReadNameAsync()
    {
        var report = await QueryAsync(Query.Profile);
        var raw = new List<byte>();
        for (int page = 0; page < 9; page++)
        {
            int length = report[2];
            bool more = report[3] != 0;
            if (length > 29 && !more || more && length == 0) throw new InvalidDataException("HID 0x80");
            raw.AddRange(report.AsSpan(4, Math.Min(29, length)));
            if (!more)
            {
                if (raw.Count % 2 != 0 || raw.Count > 254) throw new InvalidDataException("HID 0x80");
                // Ultimate uses UTF-16BE. Older OpenBitdo profiles may contain UTF-16LE ASCII.
                bool little = raw.Where((_, i) => i % 2 == 1).All(b => b == 0);
                return new UnicodeEncoding(!little, false, true).GetString(raw.ToArray()).TrimEnd('\0');
            }
            report = await ReceiveAsync(Query.Profile);
        }
        throw new InvalidDataException("HID 0x80");
    }

    private async Task<Dictionary<byte, byte>> ReadIndexAsync()
    {
        Dictionary<byte, byte> keys = [];
        var report = await QueryAsync(Query.Index);
        for (int page = 0; page < 8; page++)
        {
            for (int i = 2; i < 32; i += 2)
            {
                byte key = report[i];
                if (key == 0)
                {
                    if (report[32] != 0) throw new InvalidDataException("HID 0x81");
                    return keys;
                }
                if (!Keys108.IsKnown(key) || !keys.TryAdd(key, report[i + 1]))
                    throw new InvalidDataException($"HID 0x81 / 0x{key:X2}");
            }
            if (report[32] == 0) return keys;
            report = await ReceiveAsync(Query.Index);
        }
        throw new InvalidDataException("HID 0x81");
    }

    private async Task<List<byte>> ReadMacrosAsync()
    {
        List<byte> keys = [];
        var report = await QueryAsync(Query.Macros);
        for (int i = 2; i < 30 && report[i] != 0; i += 4) keys.Add(report[i]);
        if (report[30] != 0)
        {
            if (keys.Count != 7) throw new InvalidDataException("HID 0x82");
            report = await ReceiveAsync(Query.Macros);
            if (report[6] != 0 || report[30] != 0) throw new InvalidDataException("HID 0x82");
            keys.Add(report[2]);
        }
        if (keys.Any(k => !Keys108.IsKnown(k)) || keys.Distinct().Count() != keys.Count)
            throw new InvalidDataException("HID 0x82");
        return keys;
    }
}
