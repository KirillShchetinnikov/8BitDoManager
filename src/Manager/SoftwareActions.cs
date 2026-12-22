using BitDo.Devices;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Windows.Input;

namespace BitDo.Manager;

internal enum ActionKind { Keys, App, Open, Site, Command, Text, Window, Media, Mic, Audio, Macro, Profile, Home, Wait, Repeat, IfApp }

internal sealed record SoftwareAction(ActionKind Kind, string Value)
{
    internal static readonly string[] Windows = ["Minimize", "Maximize", "Restore", "Left", "Right", "Close"];
    internal static readonly string[] Media = ["PlayPause", "Next", "Previous", "Stop", "Mute", "VolumeUp", "VolumeDown"];
    internal static readonly string[] Mic = ["Toggle", "Mute", "Unmute"];
    internal static readonly string[] Audio = ["NextOutput", "PreviousOutput", "NextInput", "PreviousInput"];

    internal static string[] Options(ActionKind kind) => kind switch
    {
        ActionKind.Window => Windows, ActionKind.Media => Media, ActionKind.Mic => Mic, ActionKind.Audio => Audio, _ => []
    };

    internal static int[] KeyCodes(string text)
    {
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        int[] codes = parts.Select(part => part.ToUpperInvariant() switch
        {
            "CTRL" => 0x11, "ALT" => 0x12, "SHIFT" => 0x10, "WIN" => 0x5B,
            "ENTER" => 13, "ESC" => 27, "BACKSPACE" => 8, "DEL" => 46,
            _ when part.Length == 1 && char.IsAsciiDigit(part[0]) => part[0],
            _ when part.Length != 0 && char.IsAsciiLetter(part[0]) && Enum.TryParse<Key>(part, true, out var key)
                && Enum.IsDefined(key) => KeyInterop.VirtualKeyFromKey(key),
            _ => 0
        }).ToArray();
        if (codes.Length > 5 || codes.Any(v => v is <= 0 or >= 255) || codes.Distinct().Count() != codes.Length ||
            codes.SkipLast(1).Any(v => v is not (0x10 or 0x11 or 0x12 or 0x5B)))
            throw new InvalidDataException("Ctrl+Shift+A");
        return codes;
    }

    internal (string Path, string Json) Service()
    {
        var parts = Value.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (Uri.TryCreate(parts[0], UriKind.Absolute, out var hook))
        {
            if (hook.Scheme is not ("http" or "https") || hook.UserInfo.Length != 0 ||
                hook.Query.Length != 0 || hook.Fragment.Length != 0 ||
                !Regex.IsMatch(hook.AbsolutePath, @"/api/webhook/[A-Za-z0-9_-]+\z"))
                throw new InvalidDataException("https://host/api/webhook/ID");
            var body = parts.Length == 2 ? parts[1] : "{}";
            using var payload = JsonDocument.Parse(body);
            if (payload.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("JSON object");
            return (hook.AbsoluteUri, body);
        }
        if (parts.Length != 2 || !Regex.IsMatch(parts[0], @"\A[a-z0-9_]+\.[a-z0-9_]+\z"))
            throw new InvalidDataException("light.toggle {\"entity_id\":\"light.desk\"}");
        using var data = JsonDocument.Parse(parts[1]);
        if (data.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("JSON object");
        return ("api/services/" + parts[0].Replace('.', '/'), parts[1]);
    }

    internal SoftwareAction[] Steps()
    {
        if (Kind != ActionKind.Macro) return [this];
        var steps = Value.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line =>
        {
            var fields = line.Split(' ', 2);
            if (fields.Length != 2 || !Enum.GetNames<ActionKind>().Contains(fields[0], StringComparer.OrdinalIgnoreCase) ||
                !Enum.TryParse<ActionKind>(fields[0], true, out var kind) || kind == ActionKind.Macro)
                throw new InvalidDataException("Keys Ctrl+C\nWait 200\nKeys Ctrl+V");
            return new SoftwareAction(kind, fields[1]);
        }).ToArray();
        var body = steps.SkipWhile(s => s.Kind is ActionKind.Repeat or ActionKind.IfApp);
        if (!body.Any() || body.Any(s => s.Kind is ActionKind.Repeat or ActionKind.IfApp) ||
            steps.Count(s => s.Kind == ActionKind.Repeat) > 1 || steps.Count(s => s.Kind == ActionKind.IfApp) > 1)
            throw new InvalidDataException("Repeat 3\nIfApp notepad.exe\nKeys Ctrl+C");
        return steps;
    }

    internal void Validate(IReadOnlyCollection<string> profiles)
    {
        if (!Enum.IsDefined(Kind) || string.IsNullOrEmpty(Value) || Value.Contains('\0') ||
            Kind != ActionKind.Text && string.IsNullOrWhiteSpace(Value)) throw new InvalidDataException(Kind.ToString());
        var choices = Options(Kind);
        if (choices.Length != 0 && !choices.Contains(Value)) throw new InvalidDataException(string.Join(", ", choices));
        switch (Kind)
        {
            case ActionKind.Keys: KeyCodes(Value); break;
            case ActionKind.Open:
            case ActionKind.App:
                if (!Path.IsPathFullyQualified(Value) ||
                    Kind == ActionKind.App && !Value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(@"C:\Program Files\…");
                break;
            case ActionKind.Site:
                if (!Uri.TryCreate(Value, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
                    throw new InvalidDataException("https://…");
                break;
            case ActionKind.Wait:
                if (!int.TryParse(Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                    out var ms) || ms < 0) throw new InvalidDataException("Wait 200");
                break;
            case ActionKind.Macro:
                foreach (var step in Steps()) step.Validate(profiles);
                break;
            case ActionKind.Repeat:
                if (!int.TryParse(Value, System.Globalization.NumberStyles.None, null, out var count) || count < 1)
                    throw new InvalidDataException("Repeat 3");
                break;
            case ActionKind.IfApp:
                if (!Value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || Value.Length <= 4 ||
                    Value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new InvalidDataException("IfApp notepad.exe");
                break;
            case ActionKind.Profile:
                if (!profiles.Contains(Value)) throw new InvalidDataException("Profile");
                break;
            case ActionKind.Home: Service(); break;
        }
    }
}

internal sealed record Rule(string Profile, ButtonGesture Gesture, SoftwareAction Action);

internal sealed record AppProfile(string Path, string Profile);

internal sealed record ActionSettings(string Active, string[] Profiles, Rule[] Rules)
{
    // Only the unified library owns hardware configurations. Old Actions.json stays separate.
    public Dictionary<string, DateTimeOffset> Modified { get; init; } = [];
    public Dictionary<string, KeyboardState> Hardware { get; init; } = [];
    public Dictionary<string, WheelOptions> Wheels { get; init; } = [];
    internal WheelOptions WheelFor(string name) => Wheels.GetValueOrDefault(name) ?? new();
    public string? BaseProfile { get; init; }
    public AppProfile[] Apps { get; init; } = [];

    internal string? ForApp(string path) => Apps.FirstOrDefault(a =>
        a.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Profile ?? BaseProfile;

    internal ActionSettings ChangeName(string name, bool copy)
    {
        if (Profiles.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("Profile");
        string Replace(string value) => value == Active ? name : value;
        SoftwareAction Rewrite(SoftwareAction action) => action.Kind switch
        {
            ActionKind.Profile => action with { Value = Replace(action.Value) },
            ActionKind.Macro when action.Steps().Any(s => s.Kind == ActionKind.Profile && s.Value == Active) =>
                action with { Value = string.Join("\n", action.Steps().Select(s => $"{s.Kind} {Rewrite(s).Value}")) },
            _ => action
        };
        var result = copy ? this with
        {
            Active = name, Profiles = [.. Profiles, name],
            Rules = [.. Rules, .. Rules.Where(r => r.Profile == Active).Select(r => r with { Profile = name })]
        } : this with
        {
            Active = name, Profiles = Profiles.Select(Replace).ToArray(),
            BaseProfile = BaseProfile == null ? null : Replace(BaseProfile),
            Apps = Apps.Select(a => a with { Profile = Replace(a.Profile) }).ToArray(),
            Rules = Rules.Select(r => r with { Profile = Replace(r.Profile), Action = Rewrite(r.Action) }).ToArray()
        };
        if (Hardware.TryGetValue(Active, out var hardware))
        {
            result = result with { Hardware = new(Hardware), Wheels = new(Wheels), Modified = new(Modified) };
            if (!copy) { result.Hardware.Remove(Active); result.Wheels.Remove(Active); result.Modified.Remove(Active); }
            result.Modified[name] = DateTimeOffset.Now;
            result.Hardware[name] = hardware with { Profile = name };
            result.Wheels[name] = WheelFor(Active);
        }
        result.Validate();
        return result;
    }

    public WheelOptions Wheel { get; init; } = new();
    internal static readonly int[] LayerKeys = RetroLayout.Board.Where(k => k.Editable && k.Id < 224)
        .Select(k => k.Id).Distinct().Order().ToArray();
    internal static ActionSettings Empty => new("Default", ["Default"], []);
    internal SoftwareAction? Find(ButtonGesture gesture) =>
        Rules.FirstOrDefault(r => r.Profile == Active && r.Gesture == gesture)?.Action;

    internal ActionSettings Edit(ButtonGesture gesture, SoftwareAction? action)
    {
        var updated = Rules.Where(r => r.Profile != Active || r.Gesture != gesture).ToList();
        if (action != null) updated.Add(new(Active, gesture, action));
        return this with { Rules = updated.ToArray() };
    }

    internal void Validate()
    {
        if (BaseProfile != null && !Profiles.Contains(BaseProfile) || Apps.Any(a => a == null ||
            !Profiles.Contains(a.Profile) || !Path.IsPathFullyQualified(a.Path) ||
            !a.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) ||
            Apps.DistinctBy(a => a.Path, StringComparer.OrdinalIgnoreCase).Count() != Apps.Length)
            throw new InvalidDataException("Application");
        if (Wheels.Values.Append(Wheel).Any(w => w == null || w.Step is < 1 or > 20 || w.Targets.Length != 4 || w.Targets.Any(t => !Enum.IsDefined(t))))
            throw new InvalidDataException("Wheel");
        if (Hardware.Count > 0 && (Hardware.Count != Profiles.Length || Profiles.Any(name =>
            string.IsNullOrWhiteSpace(name) || !Hardware.TryGetValue(name, out var h) || h == null || h.Profile != name || h.Locks > 7 ||
            h.Responses.Count != 0 || h.Assignments.Any(a => a == null || !Keys108.IsKnown(a.Key)) ||
            h.Assignments.DistinctBy(a => a.Key).Count() != h.Assignments.Count ||
            h.MacroKeys.Any(k => !Keys108.Buttons.Contains(k)) || h.MacroKeys.Distinct().Count() != h.MacroKeys.Count ||
            h.MacroData != null && (h.MacroData.Any(m => m == null) || !h.MacroKeys.SequenceEqual(h.MacroData.Select(m => m.Key))))))
            throw new InvalidDataException("Profile settings");
        if (Profiles.Length == 0 && Active == "" && Rules.Length == 0) return;
        if (!Profiles.Contains(Active) || Profiles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != Profiles.Length ||
            Profiles.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 64 || p.Trim() != p || p.Any(char.IsControl)) ||
            Rules.Any(r => r == null) || Rules.DistinctBy(r => (r.Profile, r.Gesture)).Count() != Rules.Length)
            throw new InvalidDataException("Profile");
        foreach (var rule in Rules)
        {
            var g = rule.Gesture;
            if (!Profiles.Contains(rule.Profile) || !Enum.IsDefined(g.Press) || g.Key is < 13 or > 22 ||
                (g.Press == Press.Layer ? !LayerKeys.Contains(g.Other) : g.Press == Press.Chord ? g.Other <= g.Key || g.Other > 22 : g.Other != 0) ||
                rule.Action == null || rule.Action.Kind is ActionKind.Wait or ActionKind.Repeat or ActionKind.IfApp)
                throw new InvalidDataException("Gesture");
            rule.Action.Validate(Profiles);
        }
    }
}

internal sealed class ActionStore(string path)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter() }
    };

    private const int MaxBytes = 4 * 1024 * 1024;

    internal bool IsLibraryPath(string file) => Path.GetFullPath(path).Equals(Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase);

    internal ActionSettings? LoadLibrary()
    {
        if (!File.Exists(path)) return null;
        var data = Load();
        if (data.Profiles.Any(n => LocalProfile.ValidName(n) != n || !data.Hardware.ContainsKey(n) ||
            !data.Modified.ContainsKey(n))) throw new InvalidDataException("Invalid library");
        foreach (var hardware in data.Hardware.Values)
            foreach (var macro in hardware.MacroData ?? []) macro.ValidateWrite();
        return data;
    }

    internal ActionSettings Load()
    {
        if (!File.Exists(path)) return ActionSettings.Empty;
        using var file = File.OpenRead(path);
        if (file.Length > MaxBytes) throw new InvalidDataException("Actions.json > 4 MiB");
        var data = JsonSerializer.Deserialize<ActionSettings>(file, Options) ??
            throw new InvalidDataException("JSON");
        data.Validate();
        return data;
    }

    internal void Save(ActionSettings settings)
    {
        settings.Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, settings, Options);
                if (file.Length > MaxBytes) throw new InvalidDataException("Actions.json > 4 MiB");
                file.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
