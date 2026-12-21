using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;

internal static partial class Program
{
    private sealed class HomeHandler : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (request.RequestUri?.AbsolutePath == "/api/webhook/desk_1")
            {
                Verify(request.Method == HttpMethod.Post && request.Headers.Authorization == null &&
                    await request.Content!.ReadAsStringAsync(token) == (Calls == 2 ? "{}" : "{\"a\":1}"), "Webhook POST");
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            Verify(request.Method == HttpMethod.Post && request.RequestUri?.AbsoluteUri ==
                "https://example.invalid/ha/api/services/light/toggle" &&
                request.Headers.Authorization?.ToString() == "Bearer test" &&
                await request.Content!.ReadAsStringAsync(token) == "{\"entity_id\":\"light.desk\"}", "Home Assistant service, body and token");
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static async Task SoftwareChecks()
    {
        var temp = Directory.CreateTempSubdirectory("8bd-actions-");
        try
        {
            string path = Path.Combine(temp.FullName, "actions.json");
            var store = new ActionStore(path);
            var profiles = store.Load() with { Profiles = ["Default", "Second"] };
            var home = new SoftwareAction(ActionKind.Home, "light.toggle {\"entity_id\":\"light.desk\"}");
            var macro = new SoftwareAction(ActionKind.Macro, "Keys Ctrl+C\nWait 1\nText Привет\nProfile Second");
            profiles = profiles.Edit(new(13, Press.Single), macro)
                .Edit(new(14, Press.Hold), new(ActionKind.Profile, "Second"))
                .Edit(new(14, Press.Release), new(ActionKind.Profile, "Default"))
                .Edit(ButtonGesture.Pair(13, 14), home);
            store.Save(profiles);
            var loaded = store.Load();
            Verify(loaded.Rules.SequenceEqual(profiles.Rules) && loaded.Edit(new(13, Press.Single), null).Rules.Length == 3,
                "load, edit and remove software rules");
            foreach (var invalid in new SoftwareAction[]
            {
                new(ActionKind.Macro, "Repeat 0\nKeys A"), new(ActionKind.Macro, "Repeat 2"),
                new(ActionKind.Macro, "Text A\nIfApp a.exe"), new(ActionKind.Macro, "IfApp x\nText B"),
                new(ActionKind.Repeat, "3"), new(ActionKind.IfApp, "test.exe"),
                new(ActionKind.Keys, "Ctrl+bad"), new(ActionKind.Home, "../test {}"), new(ActionKind.Home, "https://host/api/webhook/../bad"), new(ActionKind.Site, "file:///test"),
                new(ActionKind.Profile, "unknown"), new(ActionKind.Macro, "Text A\nWait -1"), new(ActionKind.Macro, "Macro Text test")
            })
            {
                try { store.Save(loaded.Edit(new(22, Press.Long), invalid)); throw new Exception("Invalid rule accepted"); }
                catch (InvalidDataException) { }
            }
            Verify(store.Load().Rules.SequenceEqual(profiles.Rules), "invalid actions cannot replace saved settings");
            await File.WriteAllTextAsync(path, "{}");
            try { store.Load(); throw new Exception("Accepted damaged settings"); }
            catch (JsonException) { Verify(true, "reject malformed action file"); }

            var routes = SoftwareSession.Routes(Sample(true, 0x7100), false);
            var conflict = Sample(true, 0x7100) with { Assignments = [new(233, 7, 0x7100), new(4, 7, 0x7100)] };
            Verify(routes.Count == 1 && routes[22] == 13 && SoftwareSession.Routes(conflict, false).Count == 0 &&
                SoftwareSession.Routes(null, true).Count == 10 && SoftwareSession.Routes(null, false).Count == 0,
                "actual function code, ambiguous mapping and BLE convention");
            var external = Sample(true) with
            {
                Assignments = Keys108.Buttons.Select((key, index) =>
                    new Assignment(key, 7, (uint)(0x6A + index) << 8)).ToArray()
            };
            var diagnostic = SoftwareSession.Routes(external, false, diagnostics: true);
            Verify(Keys108.Buttons.Select((key, i) => diagnostic.TryGetValue(i + 15, out int slot) &&
                Keys108.Buttons[slot - 13] == key).All(v => v) &&
                SoftwareSession.Routes(external, false).Count == 8,
                "tester maps both Super and K1-K8 including F23/F24 without extending software actions");
            List<SoftwareAction> executed = [];
            var guarded = new ActionRunner(_ => { }, (step, _) => { executed.Add(step); return Task.CompletedTask; },
                () => executed.Count < 3 ? "TEST.exe" : "other.exe");
            var loop = new SoftwareAction(ActionKind.Macro, "Repeat 3\nIfApp test.exe\nText A\nText B");
            loop.Validate(loaded.Profiles);
            await guarded.RunAsync(loop, default);
            Verify(executed.Select(s => s.Value).SequenceEqual(["A", "B", "A"]), "check foreground before each repeated step");
            executed.Clear();
            using var stop = new CancellationTokenSource();
            var repeated = new ActionRunner(_ => { }, (step, _) =>
            {
                executed.Add(step);
                if (executed.Count == 2) stop.Cancel();
                return Task.CompletedTask;
            });
            try
            {
                await repeated.RunAsync(new(ActionKind.Macro, "Repeat 4\nText go"), stop.Token);
                throw new Exception("Repeat ignored cancellation");
            }
            catch (OperationCanceledException) { Verify(executed.Count == 2, "cancel repeated macro"); }
            executed.Clear();
            var runtime = new SoftwareSession((step, _) => { executed.Add(step); return Task.CompletedTask; });
            runtime.Configure(loaded);
            runtime.Input(14, true, 0);
            runtime.Tick(400);
            Verify(runtime.Settings.Active == "Second", "hold switches software profile");
            runtime.Input(14, false, 500);
            Verify(runtime.Settings.Active == "Default", "release uses the source profile");
            runtime.Input(13, true, 600);
            runtime.Input(14, true, 650);
            runtime.Input(14, false, 700);
            runtime.Input(13, false, 710);
            Verify(executed.SequenceEqual([home]), "one service action per chord");
            var switched = new TaskCompletionSource();
            runtime.ProfileChanged += _ => switched.TrySetResult();
            runtime.Input(13, true, 900);
            runtime.Input(13, false, 910);
            await switched.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Verify(executed.SequenceEqual([home, new(ActionKind.Keys, "Ctrl+C"), new(ActionKind.Text, "Привет")])
                && runtime.Settings.Active == "Second", "ordered macro with delay, Unicode text and profile switch");
            runtime.Configure(loaded.Edit(new(13, Press.Single), new(ActionKind.Macro, "Wait 30\nText unexpected")));
            runtime.Input(13, true, 1000);
            runtime.Input(13, false, 1010);
            runtime.Stop();
            await Task.Delay(60);
            Verify(executed.Count == 3, "stop cancels queued macro steps");
            runtime.Configure((loaded with { Rules = [] })
                .Edit(new(13, Press.Single), new(ActionKind.Text, "First"))
                .Edit(new(13, Press.Double), home)
                .Edit(new(13, Press.Release), new(ActionKind.Profile, "Second")));
            runtime.Input(13, true, 1200);
            runtime.Input(13, false, 1220);
            runtime.Tick(1520);
            Verify(runtime.Settings.Active == "Second" && executed.Last().Value == "First",
                "release profile switch cannot redirect delayed single");

            var keys = ActionRunner.Sequence(new(ActionKind.Keys, "Ctrl+Shift+A"));
            Verify(Marshal.SizeOf<ActionRunner.Input>() == 40 && keys.Select(i => (int)i.Data.Key).SequenceEqual([17,16,65,65,16,17]) &&
                keys.Skip(3).All(i => i.Data.Flags == 2), "Win64 SendInput layout and reverse key releases");
            var text = ActionRunner.Sequence(new(ActionKind.Text, "Ё😀"));
            Verify(text.Length == 6 && text[0].Data.Scan == 'Ё' && text[1].Data.Flags == 6, "UTF-16 input without clipboard");
            Verify(ActionRunner.Sequence(new(ActionKind.Media, "PlayPause"))[0].Data.Key == 0xB3 &&
                ActionRunner.Sequence(new(ActionKind.Window, "Left"))[1].Data.Key == 0x25, "media and window commands");
            Verify(ActionRunner.StartInfo(new(ActionKind.Open, temp.FullName)).UseShellExecute &&
                ActionRunner.StartInfo(new(ActionKind.Site, "https://example.invalid")).UseShellExecute &&
                !ActionRunner.StartInfo(new(ActionKind.App, Environment.ProcessPath!)).UseShellExecute,
                "file, URL and application launch modes");
            var marker = Path.Combine(temp.FullName, "marker.txt");
            var runner = new ActionRunner(_ => throw new Exception());
            await runner.RunAsync(new(ActionKind.Command, $"echo ok>\"{marker}\""), default);
            for (int i = 0; i < 100 && !File.Exists(marker); i++) await Task.Delay(20);
            Verify(File.Exists(marker), "real command creates only a temporary test marker");
            using var handler = new HomeHandler();
            using var client = new HttpClient(handler);
            await ActionRunner.CallServiceAsync(client, home, "https://example.invalid/ha", "test", default);
            const string hook = "https://example.invalid/api/webhook/desk_1";
            await ActionRunner.CallServiceAsync(client, new(ActionKind.Home, hook), null, null, default);
            await ActionRunner.CallServiceAsync(client, new(ActionKind.Home, hook + " {\"a\":1}"), null, "secret", default);
            Verify(handler.Calls == 3, "one request per Home action");
            Verify(SystemAudio.Next(["a","b","c"], "c", false) == "a" &&
                SystemAudio.Next(["a","b","c"], "a", true) == "c", "cycle playback and capture endpoints");
            bool muted = false;
            List<bool> changes = [];
            foreach (string mode in new[] { "Mute", "Mute", "Unmute", "Toggle", "Toggle" })
                SystemAudio.ChangeMute(mode, () => muted, value => changes.Add(muted = value));
            Verify(changes.SequenceEqual([true, false, true, false]) && !muted, "mic actions are idempotent and verified");
            try { SystemAudio.ChangeMute("Mute", () => false, _ => { }); throw new Exception("Missing mute check"); }
            catch (InvalidOperationException) { Verify(true, "detect ignored audio changes"); }
        }
        finally { temp.Delete(true); }
    }
}
