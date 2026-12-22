using BitDo.Devices;
using BitDo.Manager;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;

internal static partial class Program
{
    private static async Task ActionEditorChecks(string? shots)
    {
        static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var filter = new VolumeWheel();
        Verify(VolumeWheel.Accept(0x11, 0, 0), "Retro 108 Consumer volume event (flags 11, scan 0)");
        var own = ActionRunner.Sequence(new(ActionKind.Media, "VolumeUp"));
        Verify(own.All(k => !VolumeWheel.Accept(0x11, 0, k.Data.ExtraInfo)) &&
            !VolumeWheel.Accept(0x10, 0, 0) && !VolumeWheel.Accept(0x11, 1, 0) &&
            VolumeWheel.Accept(0x31, 0, 0) && VolumeWheel.Accept(1, 0x30, 0), "wheel input filtering and Alt");
        Verify(!filter.IsSecondPulse(0xAE, 0x11, 0, 100) && filter.IsSecondPulse(0xAE, 0x11, 0, 102) &&
            !filter.IsSecondPulse(0xAE, 0x11, 0, 105) && filter.IsSecondPulse(0xAE, 0x11, 0, 106) &&
            !filter.IsSecondPulse(0xAE, 0x11, 0, 109) && !filter.IsSecondPulse(0xAF, 0x11, 0, 110) &&
            !filter.IsSecondPulse(0xAF, 0x11, 1, 111) && !filter.IsSecondPulse(0xAF, 0x11, 1, 150) &&
            !filter.IsSecondPulse(0xAF, 1, 1, 151), "wheel pairs, fast turns, direction and modifier changes");
        Verify(!filter.IsSecondPulse(0xAE, 0x11, 0, 22785406) && filter.IsSecondPulse(0xAE, 0x11, 0, 22785421) &&
            !filter.IsSecondPulse(0xAF, 0x11, 0, 22787906) && filter.IsSecondPulse(0xAF, 0x11, 0, 22787906),
            "wheel USB trace with 15 ms and simultaneous pulses");
        var wheel = new WheelOptions { Reverse = true, Step = 5 };
        Verify(wheel.Resolve(1, true) == (WheelTarget.Application, -5) &&
            wheel.Resolve(4, false) == (WheelTarget.Tracks, 5) && wheel.Resolve(3, true).Target == WheelTarget.Native &&
            SystemAudio.Adjust(.99f, 5) == 1 && SystemAudio.Adjust(.02f, -5) == 0, "wheel modifiers, inversion and bounds");
        var temp = Directory.CreateTempSubdirectory("8bd-editor-");
        try
        {
            var usb = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
            HidDevice[] connected = [usb];
            List<SoftwareAction> calls = [];
            var runtime = new SoftwareSession((step, _) => { calls.Add(step); return Task.CompletedTask; });
            var host = new MainWindow(new(), () => connected, (_, _) => Task.FromResult(Sample(true, 0x6900)), actions: runtime);
            new WindowInteropHelper(host).EnsureHandle();
            await host.LoadAsync(true);
            var binding = new SoftwareAction(ActionKind.Keys, "Ctrl+V");
            var config = ActionSettings.Empty.Edit(new(13, Press.Single), binding);
            var profiles = config.ChangeName("Games", true).Edit(new(13, Press.Single), null)
                .Edit(new(14, Press.Single), new(ActionKind.Macro, "Profile Default\nWait 1")) with
                { BaseProfile = "Default", Apps = [new(@"C:\Games\play.exe", "Games")] };
            Verify(profiles.Find(new(13, Press.Single)) == null && profiles.ForApp(@"c:\games\PLAY.exe") == "Games"
                && profiles.ForApp("") == "Default", "independent profiles and executable routing");
            var renamed = (profiles with { Active = "Default" }).ChangeName("Main", false);
            Verify(renamed.BaseProfile == "Main" && renamed.Rules.Last().Action.Steps()[0].Value == "Main",
                "rename updates macro targets and base");
            host.ApplyActions(config, true);
            var input = host.InputSource;
            Verify(!input.Foreground && input.Accepts(usb.Path.Replace("mi_02", "mi_00")) &&
                !input.Accepts(usb.Path.Replace("2dc8", "0001")), "background registration filters unrelated keyboards");
            string? observed = null;
            input.WheelReport += value => observed = value;
            input.Dispatch(0x30, 2, 0xAF);
            Verify(observed == "VK AF · Scan 30" && calls.Count == 0, "passive volume diagnostics");
            void Tap()
            {
                input.Dispatch(0, 0, 0x7D);
                input.Dispatch(0, 1, 0x7D);
            }
            Tap();
            Verify(calls.SequenceEqual([binding]), "inactive window routes F14 to actual Super A mapping");
            if (shots != null) await RenderWindowAsync(host, shots, "software-running", 1100, 750);
            connected = [usb, usb with { Path = usb.Path + "2" }];
            await host.LoadAsync(true);
            Tap();
            Verify(!input.Accepts(usb.Path) && calls.Count == 1, "two identical devices suspend actions");
            connected = [usb];
            await host.LoadAsync(true);
            input.Dispatch(0, 0, 0x7D);
            connected = [];
            await host.LoadAsync(true);
            connected = [usb];
            await host.LoadAsync(true);
            input.Dispatch(0, 1, 0x7D);
            Verify(!runtime.Pending && calls.Count == 1, "unplug cancels pending gestures");
            Tap();
            host.ApplyActions(config, false);
            Tap();
            Verify(calls.Count == 2 && !input.Accepts(usb.Path), "reconnect resumes and disable unregisters");
            var arrow = new SoftwareAction(ActionKind.Keys, "Up");
            host.ApplyActions(config.Edit(new(13, Press.Layer, 26), arrow), true);
            input.Dispatch(0, 0, 0x7D);
            input.Dispatch(17, 0, 87);
            input.Dispatch(17, 0, 87);
            input.Dispatch(17, 1, 87);
            input.Dispatch(0, 1, 0x7D);
            input.Dispatch(17, 0, 87);
            Verify(calls.SequenceEqual([binding, binding, arrow]), "layer consumes tap, filters repeat and ends on release");
            var hook = new VolumeWheel();
            bool Filter(int flags) => hook.FilterLayer(87, 17, flags, runtime.CaptureLayer);
            Verify(!Filter(0), "unbound W passes");
            input.Dispatch(0, 0, 0x7D);
            Verify(!Filter(0) && !Filter(128) && !Filter(16), "pass held and injected W");
            Verify(Filter(0) && Filter(0) && calls.Count == 3, "block layer W before dispatch and filter repeat");
            input.Dispatch(0, 1, 0x7D);
            Verify(Filter(128) && !Filter(0), "consume paired release only");
            await System.Windows.Threading.Dispatcher.Yield();
            Verify(calls.SequenceEqual([binding, binding, arrow, arrow]), "execute captured layer once");
            host.Close();
            foreach (bool english in new[] { false, true })
            {
                var store = new ActionStore(Path.Combine(temp.FullName, $"{english}.json"));
                var owner = new MainWindow(new Preferences(english, english), () => [], (_, _) => throw new Exception());
                var editor = new ActionsWindow(owner, new Presentation(english), store.Load(), store,
                    new Dictionary<int, int> { [13] = 13, [14] = 14 }, 14, false, false);
                Verify(editor.SourceButton.SelectedIndex == 1 && editor.Kind.Items.Count == 13 &&
                    editor.Mode.Items.Count == 7 && !editor.Run, "software editor starts on selected key with actions off");
                editor.NewName.Text = "Work";
                Click(editor.Create);
                editor.Mode.SelectedIndex = (int)Press.Chord;
                editor.Partner.SelectedIndex = 0;
                editor.Kind.SelectedIndex = (int)ActionKind.Media;
                editor.Option.SelectedIndex = 1;
                Click(editor.Assign);
                Verify(editor.Settings.Active == "Work" && editor.Settings.Find(ButtonGesture.Pair(13, 14)) ==
                    new SoftwareAction(ActionKind.Media, "Next"), "profile and chord created in editor");
                editor.Mode.SelectedIndex = (int)Press.Single;
                editor.Kind.SelectedIndex = (int)ActionKind.Macro;
                var macro = new MacroWindow(editor, new Presentation(english), editor.Settings.Profiles, "");
                var selectors = new[] { editor.Profile, editor.Executables, editor.SourceButton, editor.Mode,
                    editor.LayerKey, editor.Partner, editor.Step, editor.Kind, editor.Option, macro.Kind, macro.Options };
                foreach (var box in selectors.Concat(editor.Targets.Children.OfType<ComboBox>()))
                {
                    box.ApplyTemplate();
                    Verify(box.Template.FindName("Field", box) is Border field && field.Background == owner.FindResource("Page")
                        && box.Foreground == owner.FindResource("Ink"), "themed selector " + box.Name);
                }
                macro.Capture(Key.B, ModifierKeys.None, 1);
                Click(macro.Record);
                macro.Capture(Key.C, ModifierKeys.Control, 10);
                macro.Capture(Key.V, ModifierKeys.Control, 210);
                macro.Capture(Key.Escape, ModifierKeys.None, 220);
                macro.Capture(Key.A, ModifierKeys.None, 300);
                Verify(macro.Build().Value == "Keys Ctrl+C\nWait 200\nKeys Ctrl+V", "explicit recording, delay and Esc");
                macro.Rows.SelectedIndex = 1;
                macro.Value.Text = "123";
                Click(macro.Replace);
                Click(macro.Up);
                macro.Times.Text = "2";
                Verify(macro.Build().Value == "Repeat 2\nWait 123\nKeys Ctrl+C\nKeys Ctrl+V", "replace and move a step");
                macro.CheckDraft(macro.Build());
                var encoded = MacroCompiler.Compile(macro.Build(), 233, "Test");
                Verify(encoded.Count == 9 && encoded.Hex.StartsWith("010200090F7B0083E00081060001060003E000"),
                    "USB counts down, up and pause");
                var f13 = MacroCompiler.Compile(new(ActionKind.Macro, "Keys F13"), 233, "F13");
                Verify(f13.Hex == "01010002816800016800" && f13.Decode()[1] == MacroEvent.Key(104, false),
                    "F13 macro round trip");
                try { macro.CheckDraft(new(ActionKind.Macro, "Command echo test")); throw new Exception("Unsafe draft"); }
                catch (InvalidDataException) { }
                var maxDraft = new SoftwareAction(ActionKind.Macro, string.Join("\n", Enumerable.Repeat("Keys A", 100)));
                macro.CheckDraft(maxDraft);
                try { macro.CheckDraft(maxDraft with { Value = maxDraft.Value + "\nWait 1" }); throw new Exception("Oversized draft"); }
                catch (InvalidDataException) { }
                Click(macro.Delete);
                macro.Kind.SelectedItem = ActionKind.Wait;
                Click(macro.Add);
                macro.Times.Text = "1";
                if (shots != null) await RenderWindowAsync(macro, shots, english ? "macro-en" : "macro-ru", 740, 600);
                editor.Argument.Text = macro.Build().Value;
                Verify(editor.Argument.Text.ReplaceLineEndings("\n") == "Keys Ctrl+C\nWait 200\nKeys Ctrl+V", "delete and insert");
                macro.Close();
                var hardware = new MacroWindow(owner, new Presentation(english), [], "Keys F13", 233);
                hardware.AppName.Text = "F13";
                Verify(hardware.PrepareUsb() == new UsbChange(233, null) { Macro = f13 } &&
                    hardware.Kind.Items.Count == 2 && hardware.Count.Text.Contains("2 / 200"), "USB editor F13 and event count");
                if (shots != null) await RenderWindowAsync(hardware, shots, english ? "usb-en" : "usb-ru", 740, 600);
                hardware.ShowEvents(f13, false);
                Verify(hardware.PrepareUsb().Macro == f13 && !hardware.PrepareUsb().RemoveMacro, "restore preview");
                hardware.Close();
                var stored = new MacroWindow(owner, new Presentation(english), [], "", 233, f13);
                Verify(stored.PrepareUsb().RemoveMacro && stored.Events.Items.Count == 2, "remove only after preview");
                if (shots != null) await RenderWindowAsync(stored, shots, english ? "stored-en" : "stored-ru", 740, 600);
                stored.Close();
                Click(editor.Assign);
                editor.EnabledBox.IsChecked = true;
                Verify(editor.Settings.Rules.Length == 2 && editor.Run && store.Load().Rules.Length == 0,
                    "software edits staged until save");
                if (shots != null)
                    await RenderWindowAsync(editor, shots, english ? "actions-en" : "actions-ru", english ? 710 : 840, english ? 460 : 610);
                editor.Rules.SelectedIndex = 0;
                Click(editor.Remove);
                Verify(editor.Settings.Rules.Length == 1 && editor.Settings.Find(ButtonGesture.Pair(13, 14)) == null,
                    "remove the selected chord");
                editor.Mode.SelectedIndex = (int)Press.Layer;
                editor.LayerKey.SelectedIndex = Array.IndexOf(ActionSettings.LayerKeys, 26);
                editor.Kind.SelectedIndex = (int)ActionKind.Keys;
                editor.Argument.Text = "Up";
                Click(editor.Assign);
                editor.NewName.Text = "Copy";
                Click(editor.Duplicate);
                editor.NewName.Text = "Renamed";
                Click(editor.Rename);
                editor.Step.SelectedIndex = 6;
                editor.Reverse.IsChecked = true;
                Verify(editor.Settings.Active == "Renamed" && editor.Settings.Find(new(13, Press.Layer, 26)) == arrow &&
                    !editor.CaptureWheel, "layer survives editor copy and rename with wheel capture off");
                editor.SourceButton.SelectedIndex = 9;
                editor.Mode.SelectedIndex = (int)Press.Long;
                editor.Kind.SelectedIndex = (int)ActionKind.Profile;
                editor.Option.SelectedIndex = 0;
                editor.Opacity = 0;
                editor.ShowInTaskbar = false;
                editor.ContentRendered += (_, _) => { Click(editor.Confirm); if (editor.IsVisible) editor.Close(); };
                Verify(editor.ShowDialog() == true && store.Load().Find(new(22, Press.Long)) ==
                    new SoftwareAction(ActionKind.Profile, "Default"), "save last edit, including K8, without USB");
                Verify(store.Load().Wheel is { Step: 7, Reverse: true }, "wheel settings persisted separately from consent");
                owner.Close();
            }
        }
        finally { temp.Delete(true); }
    }
}
