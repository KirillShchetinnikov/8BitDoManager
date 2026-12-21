using System.Runtime.InteropServices;

namespace BitDo.Manager;

internal static class SystemAudio
{
    internal static float Adjust(float current, int delta) => Math.Clamp(current + delta / 100f, 0, 1);

    internal static int Volume(uint pid, int delta)
    {
        var endpoint = Create<IEnumeratorAudio>("BCDE0395-E52F-467C-8E3D-C4579291692E").Default(0, 0);
        if (pid == 0)
        {
            var id = typeof(IVolume).GUID;
            var master = (IVolume)endpoint.Activate(ref id, 23, 0);
            if (delta != 0) master.SetScalar(Adjust(master.GetScalar(), delta), 0);
            return (int)Math.Round(master.GetScalar() * 100);
        }
        var iid = typeof(ISessionManager).GUID;
        var sessions = ((ISessionManager)endpoint.Activate(ref iid, 23, 0)).Enumerate();
        int? level = null;
        int count = sessions.Count();
        for (int i = 0; i < count; i++)
        {
            var session = (ISession)sessions.Item(i);
            if (session.Pid() != pid) continue;
            var volume = (ISimpleVolume)session;
            if (delta != 0) volume.Set(Adjust(volume.Get(), delta), 0);
            level = (int)Math.Round(volume.Get() * 100);
        }
        return level ?? throw new InvalidOperationException("No audio session");
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessionManager { void Control(); void Simple(); ISessions Enumerate(); }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessions { int Count(); [return: MarshalAs(UnmanagedType.IUnknown)] object Item(int index); }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISession
    {
        void State(); void Name(); void SetName(); void Icon(); void SetIcon(); void Group(); void SetGroup();
        void Register(); void Unregister(); void Id(); void InstanceId(); uint Pid();
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleVolume { void Set(float value, nint context); float Get(); }

    internal static void Change(SoftwareAction step)
    {
        var devices = Create<IEnumeratorAudio>("BCDE0395-E52F-467C-8E3D-C4579291692E");
        if (step.Kind == ActionKind.Mic)
        {
            var volume = Microphone(devices);
            ChangeMute(step.Value, volume.GetMute, mute => volume.SetMute(mute, 0));
            return;
        }
        int flow = step.Value.EndsWith("Input", StringComparison.Ordinal) ? 1 : 0;
        var active = Active(devices, flow);
        var original = devices.Default(flow, 0).Id();
        var next = Next(active, original, step.Value.StartsWith("Previous", StringComparison.Ordinal));
        var policy = Create<IPolicyConfig>("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
        policy.SetDefaultEndpoint(next, 0);
        if (devices.Default(flow, 0).Id() != next) throw new InvalidOperationException("Audio endpoint");
    }

    internal static void ChangeMute(string mode, Func<bool> read, Action<bool> set)
    {
        bool before = read();
        bool mute = mode switch
        {
            "Mute" => true, "Unmute" => false, "Toggle" => !before, _ => throw new ArgumentException()
        };
        if (mute == before) return;
        set(mute);
        if (read() != mute) throw new InvalidOperationException("Microphone");
    }

    internal static string Next(string[] active, string current, bool previous)
    {
        int position = Array.IndexOf(active, current);
        if (position < 0 || active.Length < 2) throw new InvalidOperationException("No alternative audio endpoint");
        return active[(position + (previous ? -1 : 1) + active.Length) % active.Length];
    }

    internal static int Count(int flow) =>
        Active(Create<IEnumeratorAudio>("BCDE0395-E52F-467C-8E3D-C4579291692E"), flow).Length;

    internal static bool Muted() => Microphone(Create<IEnumeratorAudio>("BCDE0395-E52F-467C-8E3D-C4579291692E")).GetMute();

    private static string[] Active(IEnumeratorAudio devices, int flow)
    {
        var collection = devices.Active(flow, 1);
        return Enumerable.Range(0, collection.Count()).Select(i => collection.Item(i).Id()).ToArray();
    }

    private static IVolume Microphone(IEnumeratorAudio devices)
    {
        var id = typeof(IVolume).GUID;
        return (IVolume)devices.Default(1, 0).Activate(ref id, 23, 0);
    }

    private static T Create<T>(string id) =>
        (T)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid(id), true)!)!;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumeratorAudio
    {
        ICollectionAudio Active(int flow, uint mask);
        IEndpoint Default(int flow, int role);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICollectionAudio
    {
        int Count();
        IEndpoint Item(int index);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpoint
    {
        [return: MarshalAs(UnmanagedType.IUnknown)] object Activate(ref Guid id, uint context, nint parameters);
        void OpenPropertyStore();
        [return: MarshalAs(UnmanagedType.LPWStr)] string Id();
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVolume
    {
        void Register(); void Unregister(); void Channels();
        void SetLevel(); void SetScalar(float value, nint context); void GetLevel(); float GetScalar();
        void SetChannel(); void SetChannelScalar(); void GetChannel(); void GetChannelScalar();
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool value, nint context);
        [return: MarshalAs(UnmanagedType.Bool)] bool GetMute();
    }

    // Undocumented Windows policy interface. Use the console role only, leave communications alone.
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        void MixFormat(); void Format(); void ResetFormat(); void SetFormat();
        void GetPeriod(); void SetPeriod(); void GetShareMode(); void SetShareMode();
        void GetProperty(); void SetProperty();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
}
