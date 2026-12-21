using BitDo.Devices;
using BitDo.Manager;
using System.Windows;
using System.Windows.Interop;

internal static partial class Program
{
    private static void PressChecks()
    {
        var input = new KeyLighting(null) { Foreground = false };
        var device = new HidDevice(@"\\?\hid#vid_2dc8&pid_5209&mi_02#test", 0x2dc8, 0x5209, 0x114, 140, 1, 33, 33);
        var window = new Window();
        var handle = new WindowInteropHelper(window).EnsureHandle();
        Verify(input.Enable(handle, device, testKeys: true), "diagnostic Raw Input registration");
        var test = new KeyTest();
        double time = 0;
        input.Observed += (scan, flags, vk) => test.Input(KeyLighting.Usage(scan, flags, vk), scan, flags, vk, time++);
        input.MediaKey += (id, down) => test.Input(id, 0, (ushort)(down ? 0 : 1), 0, time++);
        input.Dispatch(30, 0, 65);
        input.Dispatch(0, 1, 0x2C);
        Verify(test.Seen.SetEquals([70]) && test.Held.Count == 0 && test.Last.Contains("VK 2C"),
            "late Print Screen break counts without background letters or a stuck key");
        input.DispatchMedia(1, 2, [0xE2]);
        input.DispatchMedia(1, 2, [0xE2]);
        input.DispatchMedia(1, 3, [0xE9]);
        Verify(test.Held.SetEquals([RetroLayout.Mute]) && time == 2, "mute isolated from wheel and repeated reports");
        input.DispatchMedia(1, 2, []);
        input.DispatchMedia(1, 2, [0x192]);
        input.DispatchMedia(1, 2, []);
        Verify(test.Seen.SetEquals([70, RetroLayout.Mute, RetroLayout.Calculator]) &&
            test.Last.Contains("0192") && test.Held.Count == 0 && test.Peak == 1, "Consumer HID calculator and release");
        Verify(KeyLighting.Usage(0, 0, 0xAD) == RetroLayout.Mute &&
            KeyLighting.Usage(0, 0, 0xB7) == RetroLayout.Calculator, "media virtual keys with zero scan codes");
        Verify(input.Enable(handle, device, true), "background Raw Input registration");
        List<ButtonGesture> results = [];
        var detector = new Presses(_ => true, results.Add);
        long now = 0;
        input.FunctionKey += (key, down) => detector.Input(key, down, now);
        void Send(int key, bool pressed, long ms)
        {
            now = ms;
            input.Dispatch(0, (ushort)(pressed ? 0 : 1), (ushort)(0x6F + key));
        }
        foreach (var key in Enumerable.Range(13, 10))
        {
            results.Clear();
            Send(key, true, 0);
            Send(key, true, 15);
            Send(key, false, 40);
            detector.Tick(339);
            Verify(results.SequenceEqual([new ButtonGesture(key, Press.Release)]), $"F{key} repeat ignored and single delayed");
            detector.Tick(340);
            Send(key, true, 400);
            Send(key, false, 450);
            Send(key, true, 560);
            Send(key, false, 610);
            Send(key, true, 800);
            detector.Tick(1150);
            detector.Tick(1500);
            Send(key, true, 1600);
            Send(key, false, 1800);
            Verify(results.Select(t => t.Press).SequenceEqual([Press.Release, Press.Single, Press.Release, Press.Double,
                Press.Release, Press.Hold, Press.Long, Press.Release]) && !detector.Pending, $"F{key} gestures");
        }
        results.Clear();
        Send(14, true, 0);
        Send(13, true, 20);
        Send(14, false, 900);
        Send(13, false, 930);
        Send(15, true, 1000);
        detector.Reset();
        Send(15, false, 1020);
        Send(12, true, 1200);
        Send(23, true, 1200);
        Verify(results.SequenceEqual([ButtonGesture.Pair(13, 14)]) && !detector.Pending, "symmetric chord, disconnect and unrelated keys");
        input.Disable();
        window.Close();
    }
}
