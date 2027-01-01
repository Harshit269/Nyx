using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>What's known about one output or microphone.</summary>
/// <param name="Name">As Windows shows it: "Speakers (Some Headset)".</param>
/// <param name="Unit">The thing it belongs to: "Some Headset".</param>
/// <param name="Bus">How it's attached: "USB", "HDAUDIO", …</param>
/// <param name="Shape">Windows' number for its form: 1 speakers, 3 headphones, 4 microphone, 5 headset.</param>
/// <param name="BuiltIn">Part of the laptop itself (or a program on it), not something you plug in or connect.</param>
public sealed record SoundPlace(string Id, string Name, string Unit, string Bus, int Shape, bool BuiltIn)
{
    /// <summary>No hardware of its own: a program's, that passes the sound on.</summary>
    public bool IsSoftware => Bus is "ROOT" or "SWD";

    /// <summary>A phone's end of a call over Bluetooth: its "microphone" is the other side's voice. (A headset's two have the form of a headset.)</summary>
    public bool IsPhone => Bus == "BTHHFENUM" && Shape != 5;

    /// <summary>A monitor's or TV's speakers, or a digital output.</summary>
    public bool IsScreen => Shape is 8 or 9;
    /// <summary>The laptop's own speakers, socket or mic.</summary>
    public bool IsLaptop => BuiltIn && !IsSoftware;

    /// <summary>For the log, without anybody's names in it.</summary>
    public string Kind => (IsSoftware ? "a program's device" : IsPhone ? "the phone" : BuiltIn ? "the laptop's own" : "a separate device") + $" ({Bus} {Shape})";
}

/// <summary>One of this laptop's outputs or microphones (WASAPI).</summary>
internal sealed class SoundDevice : IDisposable
{
    public const int Rate = 48000;

    /// <summary>What Windows keeps a default for. Picking one in its settings sets the first two; the one for calls it mostly picks itself.</summary>
    public enum Use { Normal, Media, Calls }

    readonly IMMDevice _dev;
    public string Id { get; }

    SoundDevice(IMMDevice dev)
    {
        _dev = dev;
        Marshal.ThrowExceptionForHR(dev.GetId(out var id));
        Id = id;
    }

    public static SoundDevice? Default(bool mic = false, Use use = Use.Media) => With(e => e.GetDefaultAudioEndpoint(mic ? 1 : 0, (int)use, out var d) == 0 ? new SoundDevice(d) : null);
    public static SoundDevice? ById(string id) => With(e => e.GetDevice(id, out var d) == 0 ? new SoundDevice(d) : null);

    /// <summary>All that can be used right now.</summary>
    public static List<SoundDevice> All(bool mics = false) => With(e =>
    {
        var all = new List<SoundDevice>();
        if (e.EnumAudioEndpoints(mics ? 1 : 0, 1 /* active */, out var list) != 0) return all;
        list.GetCount(out uint n);
        for (uint i = 0; i < n; i++) if (list.Item(i, out var d) == 0) all.Add(new SoundDevice(d));
        Marshal.ReleaseComObject(list);
        return all;
    });

    static T With<T>(Func<IMMDeviceEnumerator, T> use)
    {
        var en = (IMMDeviceEnumerator)new DeviceEnumerator();
        try { return use(en); }
        finally { Marshal.ReleaseComObject(en); }
    }

    T Open<T>() where T : class
    {
        var iid = typeof(T).GUID;
        Marshal.ThrowExceptionForHR(_dev.Activate(ref iid, 23, IntPtr.Zero, out var o));
        return (T)o;
    }

    R Of<T, R>(Func<T, R> use) where T : class
    {
        var o = Open<T>();
        try { return use(o); }
        finally { Marshal.ReleaseComObject(o); }
    }

    static R Ok<R>(int hr, R value) { Marshal.ThrowExceptionForHR(hr); return value; }

    public bool Muted
    {
        get => Of((IAudioEndpointVolume v) => Ok(v.GetMute(out int m), m != 0));
        set => Of((IAudioEndpointVolume v) => { var who = Guid.Empty; return Ok(v.SetMute(value ? 1 : 0, ref who), 0); });
    }

    /// <summary>The slider in Windows' volume, 0 to 1.</summary>
    public float Volume
    {
        get => Of((IAudioEndpointVolume v) => Ok(v.GetMasterVolumeLevelScalar(out float f), f));
        set => Of((IAudioEndpointVolume v) => { var who = Guid.Empty; return Ok(v.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 1), ref who), 0); });
    }

    /// <summary>What that slider does to the sound: 1 leaves it as it is, 0 is silence.</summary>
    public float Gain => Muted ? 0 : Of((IAudioEndpointVolume v) => Ok(v.GetMasterVolumeLevel(out float db), MathF.Pow(10, Math.Min(db, 0) / 20)));

    /// <summary>How loud it is this moment, 0 to 1.</summary>
    public float Peak => Of((IAudioMeterInformation m) => Ok(m.GetPeakValue(out float p), p));

    /// <summary>What it's playing, as 48 kHz 16-bit stereo.</summary>
    public SoundCapture Loopback() => new(Open<IAudioClient>(), loopback: true);
    /// <summary>What it hears, for a call. A phone's end is taken as it is: that's no mic that would need its echo and noise removed.</summary>
    /// <param name="ready">Set whenever there's something to read.</param>
    public SoundCapture Listen(EventWaitHandle ready) => new(About().IsPhone ? Open<IAudioClient>() : ForCall(Open<IAudioClient>()), loopback: false, ready);
    /// <summary>Plays a call on it.</summary>
    public SoundPlay Play() => new(ForCall(Open<IAudioClient>()));

    /// <summary>Marks it as a call, so Windows and the headset treat it as one (echo, noise).</summary>
    static IAudioClient ForCall(IAudioClient client)
    {
        var p = new ClientProperties { Size = Marshal.SizeOf<ClientProperties>(), Category = 3 /* communications */ };
        (client as IAudioClient2)?.SetClientProperties(ref p); // (it works without, too)
        return client;
    }

    public SoundPlace About()
    {
        Marshal.ThrowExceptionForHR(_dev.OpenPropertyStore(0 /* read */, out var store));
        try
        {
            object? Read(string set, int id)
            {
                var key = new PropertyKey { Set = new Guid(set), Id = id };
                if (store.GetValue(ref key, out var v) != 0) return null;
                try { return v.Type switch { 31 => Marshal.PtrToStringUni(v.Data), 19 => (int)v.Data, 72 => Marshal.PtrToStructure<Guid>(v.Data), _ => null }; }
                finally { PropVariantClear(ref v); }
            }
            const string device = "a45c254e-df1c-4efd-8020-67d146a850e0";
            return new(Id, Read(device, 14) as string ?? "", Read("026e516e-b814-414b-83cd-856d6fef4822", 2) as string ?? "", Read(device, 24) as string ?? "",
                Read("1da5d803-d492-4edd-8c23-e0c0ffee7f0e", 0) as int? ?? 0,
                Read("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c", 2) is Guid g && g == ThisComputer);
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    /// <summary>Windows' id for whatever is part of the computer itself.</summary>
    static readonly Guid ThisComputer = new("00000000-0000-0000-ffff-ffffffffffff");

    /// <summary>Who plays on it: one for each line in Windows' volume mixer (also those that are quiet now).</summary>
    public List<SoundSession> Sessions() => Of((IAudioSessionManager2 m) =>
    {
        var all = new List<SoundSession>();
        Marshal.ThrowExceptionForHR(m.GetSessionEnumerator(out var list));
        list.GetCount(out int n);
        for (int i = 0; i < n; i++) if (list.GetSession(i, out var s) == 0) all.Add(new SoundSession(s));
        Marshal.ReleaseComObject(list);
        return all;
    });

    public void Dispose() => Marshal.ReleaseComObject(_dev);

    // ------------------------------------------------------------ everything playing, before any speaker

    [StructLayout(LayoutKind.Sequential)] struct ActivationParams { public int Type, Pid, Mode; }
    [StructLayout(LayoutKind.Sequential)] struct BlobVariant { public ushort vt, r1, r2, r3; public int size; public IntPtr data; }

    [DllImport("Mmdevapi.dll", ExactSpelling = true)]
    static extern int ActivateAudioInterfaceAsync([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid iid,
        ref BlobVariant p, IActivateHandler handler, out IActivateOperation op);

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateOperation
    {
        [PreserveSig] int GetActivateResult(out int hr, [MarshalAs(UnmanagedType.IUnknown)] out object? o);
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateHandler { [PreserveSig] int ActivateCompleted(IActivateOperation op); }

    [ComImport, Guid("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }

    sealed class Handler : IActivateHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new();
        public int ActivateCompleted(IActivateOperation op) { Done.Set(); return 0; }
    }

    /// <summary>
    /// Everything but one program (Nyx itself, so nothing goes in circles), taken before it reaches
    /// the speakers: it isn't silenced by muting them, or by headset drivers that hide their sound.
    /// Null where Windows is too old for it.
    /// </summary>
    public static SoundCapture? AllBut(int pid) => Programs(pid, 1);

    /// <summary>
    /// Only one program (and what it started), as fine as Windows has it. Its line in the mixer counts (turned down
    /// there is turned down here), the output's volume doesn't. A call's sound is never in it.
    /// </summary>
    public static SoundCapture? Only(int pid) => Programs(pid, 0);

    static SoundCapture? Programs(int pid, int mode)
    {
        var ap = new ActivationParams { Type = 1 /* process loopback */, Pid = pid, Mode = mode };
        var mem = Marshal.AllocHGlobal(Marshal.SizeOf<ActivationParams>());
        try
        {
            Marshal.StructureToPtr(ap, mem, false);
            var v = new BlobVariant { vt = 65 /* VT_BLOB */, size = Marshal.SizeOf<ActivationParams>(), data = mem };
            var iid = typeof(IAudioClient).GUID;
            var h = new Handler();
            if (ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, ref v, h, out var op) != 0) return null;
            if (!h.Done.Wait(3000) || op.GetActivateResult(out int hr, out var o) != 0 || hr != 0 || o is not IAudioClient c) return null;
            return new SoundCapture(c, loopback: true, fine: mode == 0);
        }
        catch (Exception ex) when (ex is COMException or EntryPointNotFoundException or ArgumentException or NotImplementedException) { return null; }
        finally { Marshal.FreeHGlobal(mem); }
    }

    // ------------------------------------------------------------ Windows' own interfaces

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WaveFormat
    {
        public ushort Tag, Channels; public int Rate, BytesPerSecond; public ushort FrameBytes, Bits, Extra;
        public static WaveFormat Stereo => new() { Tag = 1, Channels = 2, Rate = SoundDevice.Rate, Bits = 16, FrameBytes = 4, BytesPerSecond = SoundDevice.Rate * 4 };
        /// <summary>The same with 32-bit fractions: nothing is lost in what's turned down very far.</summary>
        public static WaveFormat Fine => new() { Tag = 3, Channels = 2, Rate = SoundDevice.Rate, Bits = 32, FrameBytes = 8, BytesPerSecond = SoundDevice.Rate * 8 };
    }
    /// <summary>Windows converts between that and what the device wants, and does it well.</summary>
    internal const uint Convert = 0x80000000 | 0x08000000;

    [StructLayout(LayoutKind.Sequential)] struct ClientProperties { public int Size, Offload, Category, Options; }
    [StructLayout(LayoutKind.Sequential)] struct PropertyKey { public Guid Set; public int Id; }
    [StructLayout(LayoutKind.Sequential)] struct PropVariant { public ushort Type, r1, r2, r3; public IntPtr Data, More; }
    [DllImport("ole32.dll")] static extern int PropVariantClear(ref PropVariant v);

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int GetAt(uint i, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
        [PreserveSig] int GetChannelCount(out uint n);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid who);
        [PreserveSig] int SetMasterVolumeLevelScalar(float v, ref Guid who);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float v);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid who);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float v, ref Guid who);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float v);
        [PreserveSig] int SetMute(int mute, ref Guid who);
        [PreserveSig] int GetMute(out int mute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long period, ref WaveFormat fmt, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long t);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, ref WaveFormat fmt, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr fmt);
        [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("726778CD-F60A-4EDA-82DE-E47610CD78AA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient2
    {
        void A(); void B(); void C(); void D(); void E(); void F(); void G(); void H(); void I(); void J(); void K(); void L(); // IAudioClient's twelve
        [PreserveSig] int IsOffloadCapable(int category, out int can);
        [PreserveSig] int SetClientProperties(ref ClientProperties p);
    }
}

/// <summary>One program's sound on one output: its line in Windows' volume mixer.</summary>
internal sealed class SoundSession : IDisposable
{
    readonly IAudioSessionControl2 _s;
    internal SoundSession(IAudioSessionControl2 s) => _s = s;

    public uint Pid => _s.GetProcessId(out uint pid) >= 0 ? pid : 0;
    /// <summary>One of its kind: no other line, and not the same program's next one.</summary>
    public string Id => _s.GetSessionInstanceIdentifier(out var id) == 0 ? id ?? "" : "";
    public bool Playing => _s.GetState(out int s) == 0 && s == 1;
    /// <summary>The program has closed it. (Its volume can still be set, for when it's back.)</summary>
    public bool Over => _s.GetState(out int s) != 0 || s == 2;
    /// <summary>What Windows remembers its volume by: the same for this program's next line on this output.</summary>
    public string Key => _s.GetSessionIdentifier(out var id) == 0 ? id ?? "" : "";
    /// <summary>How far each channel (left, right) is turned up, beside the volume you see.</summary>
    public float[] Channels
    {
        get
        {
            var c = (IChannelAudioVolume)_s;
            if (c.GetChannelCount(out uint n) != 0 || n > 32) return [];
            var all = new float[n];
            for (uint i = 0; i < n; i++) if (c.GetChannelVolume(i, out all[i]) != 0) return [];
            return all;
        }
        set
        {
            var c = (IChannelAudioVolume)_s;
            var who = Guid.Empty;
            for (uint i = 0; i < value.Length; i++) c.SetChannelVolume(i, value[i], ref who); // (fails when it's over: nothing to do then)
        }
    }
    /// <summary>How loud it plays this moment, 0 to 1, before its own volume.</summary>
    public float Peak => ((SoundDevice.IAudioMeterInformation)_s).GetPeakValue(out float p) == 0 ? p : 0;
    /// <summary>What it calls itself. (Mostly nothing: the mixer shows the program's name then.)</summary>
    public string Name => _s.GetDisplayName(out var n) == 0 ? n ?? "" : "";

    public bool Muted
    {
        get => ((ISimpleAudioVolume)_s).GetMute(out bool m) == 0 && m;
        set { var who = Guid.Empty; Marshal.ThrowExceptionForHR(((ISimpleAudioVolume)_s).SetMute(value, ref who)); }
    }

    public float Volume
    {
        get => ((ISimpleAudioVolume)_s).GetMasterVolume(out float v) == 0 ? v : 1;
        set { var who = Guid.Empty; Marshal.ThrowExceptionForHR(((ISimpleAudioVolume)_s).SetMasterVolume(value, ref who)); }
    }

    public void Dispose() => Marshal.ReleaseComObject(_s);

    [ComImport, Guid("1C158861-B533-4B30-B1CF-E853E51C59B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IChannelAudioVolume
    {
        [PreserveSig] int GetChannelCount(out uint n);
        [PreserveSig] int SetChannelVolume(uint channel, float volume, ref Guid who);
        [PreserveSig] int GetChannelVolume(uint channel, out float volume);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    // IAudioSessionControl first (9 methods), then IAudioSessionControl2's own
    [PreserveSig] int GetState(out int s);
    [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string? name);
    [PreserveSig] int SetDisplayName(IntPtr v, ref Guid c);
    [PreserveSig] int GetIconPath(out IntPtr p);
    [PreserveSig] int SetIconPath(IntPtr v, ref Guid c);
    [PreserveSig] int GetGroupingParam(out Guid g);
    [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid c);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
    [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string? id);
    [PreserveSig] int GetProcessId(out uint pid);
}

/// <summary>Sound coming in, as 48 kHz 16-bit stereo ("fine": 32-bit fractions).</summary>
internal sealed class SoundCapture : IDisposable
{
    readonly SoundDevice.IAudioClient _client;
    readonly IAudioCaptureClient _cap;
    readonly int _frame;

    internal SoundCapture(SoundDevice.IAudioClient client, bool loopback, EventWaitHandle? ready = null, bool fine = false)
    {
        _client = client;
        var fmt = fine ? SoundDevice.WaveFormat.Fine : SoundDevice.WaveFormat.Stereo;
        _frame = fmt.FrameBytes;
        try
        {
            Marshal.ThrowExceptionForHR(client.Initialize(0 /* shared */, (loopback ? 0x00020000u : 0) | (ready != null ? 0x00040000u : 0) | SoundDevice.Convert, 2_000_000 /* 200 ms */, 0, ref fmt, IntPtr.Zero));
            var iid = typeof(IAudioCaptureClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out var o));
            _cap = (IAudioCaptureClient)o;
            if (ready != null) Marshal.ThrowExceptionForHR(client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle()));
            Marshal.ThrowExceptionForHR(client.Start());
        }
        catch
        {
            // not handed back to anyone: let go of it here
            if (_cap != null) Marshal.ReleaseComObject(_cap);
            Marshal.ReleaseComObject(client);
            throw;
        }
    }

    /// <summary>Everything captured since the last call.</summary>
    public List<byte[]> Read()
    {
        var parts = new List<byte[]>();
        while (true)
        {
            Marshal.ThrowExceptionForHR(_cap.GetNextPacketSize(out uint size));
            if (size == 0) return parts;
            Marshal.ThrowExceptionForHR(_cap.GetBuffer(out var data, out uint frames, out uint flags, out _, out _));
            var part = new byte[frames * _frame];
            if ((flags & 2 /* silent */) == 0) Marshal.Copy(data, part, 0, part.Length);
            Marshal.ThrowExceptionForHR(_cap.ReleaseBuffer(frames));
            parts.Add(part);
        }
    }

    public void Dispose()
    {
        try { _client.Stop(); } catch { }
        Marshal.ReleaseComObject(_cap);
        Marshal.ReleaseComObject(_client);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong pos, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}

/// <summary>Sound going out, as 48 kHz 16-bit stereo.</summary>
internal sealed class SoundPlay : IDisposable
{
    readonly SoundDevice.IAudioClient _client;
    readonly IAudioRenderClient _out;
    readonly int _room;

    internal SoundPlay(SoundDevice.IAudioClient client)
    {
        _client = client;
        var fmt = SoundDevice.WaveFormat.Stereo;
        try
        {
            Marshal.ThrowExceptionForHR(client.Initialize(0 /* shared */, SoundDevice.Convert, 3_000_000 /* 300 ms */, 0, ref fmt, IntPtr.Zero));
            Marshal.ThrowExceptionForHR(client.GetBufferSize(out uint room));
            _room = (int)room;
            var iid = typeof(IAudioRenderClient).GUID;
            Marshal.ThrowExceptionForHR(client.GetService(ref iid, out var o));
            _out = (IAudioRenderClient)o;
            Marshal.ThrowExceptionForHR(client.Start());
        }
        catch
        {
            if (_out != null) Marshal.ReleaseComObject(_out);
            Marshal.ReleaseComObject(client);
            throw;
        }
    }

    /// <summary>How much is still waiting to be heard, in samples (48 are a millisecond).</summary>
    public int Queued { get { Marshal.ThrowExceptionForHR(_client.GetCurrentPadding(out uint n)); return (int)n; } }

    /// <summary>Adds sound behind what's waiting. (What doesn't fit is left out.)</summary>
    public void Write(byte[] pcm)
    {
        int frames = Math.Min(pcm.Length / 4, _room - Queued);
        if (frames <= 0) return;
        Marshal.ThrowExceptionForHR(_out.GetBuffer((uint)frames, out var to));
        Marshal.Copy(pcm, 0, to, frames * 4);
        Marshal.ThrowExceptionForHR(_out.ReleaseBuffer((uint)frames, 0));
    }

    public void Dispose()
    {
        try { _client.Stop(); } catch { }
        Marshal.ReleaseComObject(_out);
        Marshal.ReleaseComObject(_client);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }
}
