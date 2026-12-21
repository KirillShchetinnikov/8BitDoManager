using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;

namespace BitDo.Manager;

// The dispatcher owns gesture recognition and profile changes. Run external work off it.
internal sealed class ActionRunner(Action<string> switchProfile,
    Func<SoftwareAction, CancellationToken, Task>? execute = null, Func<string>? foreground = null)
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(10) };
    private readonly SemaphoreSlim gate = new(1, 1);

    private static string ActiveApp()
    {
        VolumeWheel.GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        if (pid == 0) return "";
        using var process = Process.GetProcessById((int)pid);
        return process.ProcessName + ".exe";
    }

    internal async Task RunAsync(SoftwareAction action, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            var steps = action.Steps();
            var app = steps.FirstOrDefault(s => s.Kind == ActionKind.IfApp)?.Value;
            int repeat = int.Parse(steps.FirstOrDefault(s => s.Kind == ActionKind.Repeat)?.Value ?? "1");
            var body = steps.SkipWhile(s => s.Kind is ActionKind.IfApp or ActionKind.Repeat).ToArray();
            int processed = 0;
            for (int i = 0; i < repeat; i++)
            foreach (var step in body)
            {
                token.ThrowIfCancellationRequested();
                if (++processed % 16 == 0)
                {
                    await Task.Delay(1, token);
                    token.ThrowIfCancellationRequested();
                }
                if (app != null && !string.Equals(app, (foreground ?? ActiveApp)(), StringComparison.OrdinalIgnoreCase)) return;
                if (step.Kind == ActionKind.Wait) await Task.Delay(int.Parse(step.Value), token);
                else if (step.Kind == ActionKind.Profile) switchProfile(step.Value);
                else if (execute != null) await execute(step, token);
                else await Task.Run(() => ExecuteAsync(step, token), token);
            }
        }
        finally { gate.Release(); }
    }

    private static async Task ExecuteAsync(SoftwareAction step, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (step.Kind)
        {
            case ActionKind.Window when step.Value is "Minimize" or "Maximize" or "Restore":
                var target = GetForegroundWindow();
                if (target == 0 || !ShowWindowAsync(target, step.Value switch { "Minimize" => 6, "Maximize" => 3, _ => 9 }))
                    throw new InvalidOperationException("Window");
                break;
            case ActionKind.Text:
            case ActionKind.Keys:
            case ActionKind.Media:
            case ActionKind.Window:
                Send(Sequence(step)); break;
            case ActionKind.Audio:
            case ActionKind.Mic:
                SystemAudio.Change(step); break;
            case ActionKind.Home:
                await CallServiceAsync(Client, step, Environment.GetEnvironmentVariable("HASS_URL"),
                    Environment.GetEnvironmentVariable("HASS_TOKEN"), token);
                break;
            default:
                using (Process.Start(StartInfo(step))) { }
                break;
        }
    }

    internal static ProcessStartInfo StartInfo(SoftwareAction step) => step.Kind switch
    {
        ActionKind.Open or ActionKind.Site => new(step.Value) { UseShellExecute = true },
        ActionKind.App => new(step.Value) { UseShellExecute = false, WorkingDirectory = System.IO.Path.GetDirectoryName(step.Value)! },
        ActionKind.Command => new(System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            "/d /s /c \"" + step.Value + "\"") { UseShellExecute = false, CreateNoWindow = true },
        _ => throw new ArgumentOutOfRangeException(nameof(step))
    };

    internal static async Task CallServiceAsync(HttpClient client, SoftwareAction action, string? server,
        string? token, CancellationToken cancel)
    {
        var (path, json) = action.Service();
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (!request.RequestUri!.IsAbsoluteUri)
        {
            // Compatibility with service calls saved before webhook support.
            if (string.IsNullOrWhiteSpace(token) || !Uri.TryCreate(server?.TrimEnd('/') + "/", UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0 || url.Query.Length != 0 || url.Fragment.Length != 0)
                throw new InvalidOperationException("HASS_URL / HASS_TOKEN");
            request.RequestUri = new Uri(url, path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
    }

    // INPUT contains a union with MOUSEINPUT as its largest member.
    [StructLayout(LayoutKind.Sequential)]
    internal struct Input
    {
        internal uint Type;
        internal KeyData Data;
    }
    [StructLayout(LayoutKind.Explicit, Size = 32)]
    internal struct KeyData
    {
        [FieldOffset(0)] internal ushort Key;
        [FieldOffset(2)] internal ushort Scan;
        [FieldOffset(4)] internal uint Flags;
        [FieldOffset(16)] internal nint ExtraInfo;
    }

    internal const int VolumeTag = 0x38424456;

    private static Input Key(int code, bool up, bool unicode = false) => new()
    {
        Type = 1,
        Data = new()
        {
            ExtraInfo = !unicode && code is 0xAE or 0xAF ? VolumeTag : 0,
            Key = (ushort)(unicode ? 0 : code), Scan = (ushort)(unicode ? code : 0),
            Flags = (up ? 2u : 0u) | (unicode ? 4u :
                code is >= 0x21 and <= 0x28 or 0x2D or 0x2E or 0x5B or 0x5C or >= 0xA6 and <= 0xB7 ? 1u : 0u)
        }
    };

    internal static Input[] Sequence(SoftwareAction step)
    {
        if (step.Kind == ActionKind.Text)
            return step.Value.ReplaceLineEndings("\r").SelectMany(c => new[] { Key(c, false, true), Key(c, true, true) }).ToArray();
        int[] codes = step.Kind switch
        {
            ActionKind.Keys => SoftwareAction.KeyCodes(step.Value),
            ActionKind.Media => [step.Value switch
            {
                "PlayPause" => 0xB3, "Stop" => 0xB2, "Next" => 0xB0, "Previous" => 0xB1,
                "Mute" => 0xAD, "VolumeDown" => 0xAE, "VolumeUp" => 0xAF, _ => throw new ArgumentException()
            }],
            ActionKind.Window => step.Value switch
            {
                "Left" => [0x5B, 0x25], "Right" => [0x5B, 0x27], "Close" => [0x12, 0x73],
                _ => throw new ArgumentException()
            },
            _ => throw new ArgumentException()
        };
        return [.. codes.Select(v => Key(v, false)), .. codes.Reverse().Select(v => Key(v, true))];
    }

    private static void Send(Input[] inputs)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent == inputs.Length) return;
        int error = Marshal.GetLastWin32Error();
        // Release only keys whose down event was accepted before a partial failure.
        int held = Math.Min((int)sent, inputs.Length - (int)sent);
        if (inputs[0].Data.Key == 0) held = (int)sent % 2;
        if (held > 0)
        {
            var releases = inputs[0].Data.Key == 0 ? new[] { inputs[sent] } : inputs[^held..];
            SendInput((uint)held, releases, Marshal.SizeOf<Input>());
        }
        throw new Win32Exception(error, "SendInput");
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(nint window, int command);
}
