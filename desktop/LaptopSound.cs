using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// This laptop's sound on the phone, while the phone is its second screen: whatever Windows is
/// playing, 48 kHz stereo, sealed 20 ms at a time with AES-256-GCM like the picture. The key is
/// fresh, made by the phone, and only ever travels inside Nyx's own encrypted link.
///
/// The sound moves to the phone, like plugging in headphones: the laptop's speakers are muted
/// meanwhile and come back when it ends (unless you unmuted them, or they were muted before).
/// </summary>
public sealed class LaptopSound : IDisposable
{
    public const int Rate = 48000, FrameBytes = Rate / 50 * 4; // 20 ms of 16-bit stereo
    const string MutedPref = "soundMutedDevice";

    readonly byte[] _key;
    readonly CancellationTokenSource _stop = new();
    TcpClient? _tcp;
    long _counter;

    /// <summary>It ended; null when it was stopped on purpose, otherwise why.</summary>
    public event Action<string?>? Ended;
    public static bool Ours;
    public bool Running { get; private set; }

    public LaptopSound(byte[] key) => _key = key;

    public async Task RunAsync(string phoneIp, int port)
    {
        Running = true;
        string? why = null;
        try
        {
            using var tcp = new TcpClient { NoDelay = true, SendBufferSize = 32 * 1024 };
            _tcp = tcp;
            using (var t = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
            {
                t.CancelAfter(TimeSpan.FromSeconds(8));
                await tcp.ConnectAsync(phoneIp, port, t.Token);
            }
            var net = tcp.GetStream();
            // a thread of its own: sound mustn't wait for anything else Nyx is doing
            await Task.Factory.StartNew(() => Pump(net), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (!_stop.IsCancellationRequested) why = "The phone stopped listening.";
        }
        catch (Exception ex)
        {
            why = "Windows couldn't share its sound (" + ex.Message + ").";
        }
        finally
        {
            Running = false;
            _tcp = null;
            Ended?.Invoke(_stop.IsCancellationRequested ? null : why);
        }
    }

    void Pump(NetworkStream net)
    {
        var frame = new byte[FrameBytes];
        int filled = 0;
        long lastSent = Environment.TickCount64;
        void Send(byte[] pcm)
        {
            byte[] sealedPcm = SecondScreen.Seal(_key, Interlocked.Increment(ref _counter), pcm);
            var packet = new byte[4 + sealedPcm.Length];
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(packet, sealedPcm.Length);
            sealedPcm.CopyTo(packet, 4);
            net.Write(packet);
            lastSent = Environment.TickCount64;
        }

        void Take(Capture cap)
        {
            foreach (var part in cap.Read())
            {
                int at = 0;
                while (at < part.Length)
                {
                    int n = Math.Min(part.Length - at, FrameBytes - filled);
                    Buffer.BlockCopy(part, at, frame, filled, n);
                    at += n;
                    filled += n;
                    if (filled < FrameBytes) continue;
                    Send(frame);
                    filled = 0;
                }
            }
            // nothing playing sends nothing, except now and then so the phone knows we're here
            if (Environment.TickCount64 - lastSent > 1000) { filled = 0; Send(new byte[FrameBytes]); }
            _stop.Token.WaitHandle.WaitOne(5);
        }

        using var all = AllBut(Environment.ProcessId);
        if (all == null) { PumpDevice(Take); return; }
        Device? muted = null; // the output we muted; null when it was muted already, or there's none
        string? seen = null;
        long checkedAt = 0;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                long now = Environment.TickCount64;
                if (now - checkedAt > 1000)
                {
                    checkedAt = now;
                    Device? cur = null;
                    try { cur = Device.Default(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
                    if (cur != null && cur.Id != seen) // the first look, or another output was chosen: follow it
                    {
                        if (muted != null) { Unmute(muted); muted.Dispose(); muted = null; }
                        seen = cur.Id;
                        if (MuteFor(cur)) { muted = cur; cur = null; }
                    }
                    cur?.Dispose();
                }
                Take(all);
            }
        }
        finally
        {
            if (muted != null) { Unmute(muted); muted.Dispose(); }
        }
    }

    /// <summary>
    /// Older Windows can only share what one output plays. Muting that output could silence what's
    /// captured too, so there the laptop keeps playing as well.
    /// </summary>
    void PumpDevice(Action<Capture> take)
    {
        int fails = 0;
        while (!_stop.IsCancellationRequested)
        {
            using var dev = Device.Default() ?? throw new InvalidOperationException("no speakers or headphones");
            try
            {
                using var cap = dev.Loopback();
                fails = 0;
                long checkedAt = Environment.TickCount64;
                while (!_stop.IsCancellationRequested)
                {
                    take(cap);
                    if (Environment.TickCount64 - checkedAt < 1000) continue;
                    checkedAt = Environment.TickCount64;
                    using var cur = Device.Default();
                    if (cur?.Id != dev.Id) break;
                }
            }
            catch (COMException) when (++fails < 10) { _stop.Token.WaitHandle.WaitOne(300); } // the output went away: take the next one
        }
    }

    // ------------------------------------------------------------ the laptop's own speakers

    static bool MuteFor(Device dev)
    {
        try
        {
            if (dev.Muted) return false; // muted by you: not ours to give back
            Remember(dev.Id, true); // if Nyx is ended halfway, the next start unmutes it
            dev.Muted = true;
            return true;
        }
        catch { return false; }
    }

    static void Unmute(Device dev)
    {
        try { dev.Muted = false; Remember(dev.Id, false); }
        catch { } // unplugged: still remembered, for when it's back
    }

    static readonly object _prefLock = new();

    static string[] Remembered() =>
        AppPrefs.GetText(MutedPref, "").Split('|', StringSplitOptions.RemoveEmptyEntries);

    static void Remember(string id, bool muted)
    {
        lock (_prefLock)
        {
            var ids = Remembered().Where(i => i != id);
            AppPrefs.SetText(MutedPref, string.Join('|', muted ? ids.Append(id) : ids));
        }
    }

    /// <summary>Nyx ended without unmuting (killed, or a power cut): give the laptop its sound back.</summary>
    public static void RestoreIfLeftMuted()
    {
        foreach (var id in Remembered())
            try
            {
                using var dev = Device.ById(id);
                if (dev != null) Unmute(dev); else Remember(id, false);
            }
            catch { }
    }

    public void Stop()
    {
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        try { _tcp?.Close(); } catch { } // unblocks a write the phone stopped reading
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------ Windows' sound (WASAPI)

    /// <summary>One sound output.</summary>
    internal sealed class Device : IDisposable
    {
        readonly IMMDevice _dev;
        public string Id { get; }

        Device(IMMDevice dev)
        {
            _dev = dev;
            Marshal.ThrowExceptionForHR(dev.GetId(out var id));
            Id = id;
        }

        public static Device? Default() => Get(e => e.GetDefaultAudioEndpoint(0, 1, out var d) == 0 ? d : null);
        public static Device? ById(string id) => Get(e => e.GetDevice(id, out var d) == 0 ? d : null);

        static Device? Get(Func<IMMDeviceEnumerator, IMMDevice?> pick)
        {
            var en = (IMMDeviceEnumerator)new DeviceEnumerator();
            try { return pick(en) is { } d ? new Device(d) : null; }
            finally { Marshal.ReleaseComObject(en); }
        }

        object Activate(Guid iid)
        {
            Marshal.ThrowExceptionForHR(_dev.Activate(ref iid, 23, IntPtr.Zero, out var o));
            return o;
        }

        public bool Muted
        {
            get
            {
                var v = (IAudioEndpointVolume)Activate(typeof(IAudioEndpointVolume).GUID);
                try { Marshal.ThrowExceptionForHR(v.GetMute(out int m)); return m != 0; }
                finally { Marshal.ReleaseComObject(v); }
            }
            set
            {
                var v = (IAudioEndpointVolume)Activate(typeof(IAudioEndpointVolume).GUID);
                try { var who = Guid.Empty; Marshal.ThrowExceptionForHR(v.SetMute(value ? 1 : 0, ref who)); }
                finally { Marshal.ReleaseComObject(v); }
            }
        }

        /// <summary>The slider in Windows' volume, 0 to 1.</summary>
        public float Volume
        {
            get
            {
                var v = (IAudioEndpointVolume)Activate(typeof(IAudioEndpointVolume).GUID);
                try { Marshal.ThrowExceptionForHR(v.GetMasterVolumeLevelScalar(out float f)); return f; }
                finally { Marshal.ReleaseComObject(v); }
            }
            set
            {
                var v = (IAudioEndpointVolume)Activate(typeof(IAudioEndpointVolume).GUID);
                try { var who = Guid.Empty; Marshal.ThrowExceptionForHR(v.SetMasterVolumeLevelScalar(Math.Clamp(value, 0, 1), ref who)); }
                finally { Marshal.ReleaseComObject(v); }
            }
        }

        public Capture Loopback() => new((IAudioClient)Activate(typeof(IAudioClient).GUID));

        public void Dispose() => Marshal.ReleaseComObject(_dev);
    }

    /// <summary>What an output is playing, as 48 kHz 16-bit stereo.</summary>
    internal sealed class Capture : IDisposable
    {
        readonly IAudioClient _client;
        readonly IAudioCaptureClient _cap;

        public Capture(IAudioClient client)
        {
            _client = client;
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1, nChannels = 2, nSamplesPerSec = Rate, wBitsPerSample = 16,
                nBlockAlign = 4, nAvgBytesPerSec = Rate * 4
            };
            const uint loopback = 0x00020000, convert = 0x80000000, goodConvert = 0x08000000;
            try
            {
                Marshal.ThrowExceptionForHR(client.Initialize(0 /* shared */, loopback | convert | goodConvert, 2_000_000 /* 200 ms */, 0, ref fmt, IntPtr.Zero));
                var iid = typeof(IAudioCaptureClient).GUID;
                Marshal.ThrowExceptionForHR(client.GetService(ref iid, out var o));
                _cap = (IAudioCaptureClient)o;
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
                var part = new byte[frames * 4];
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
    }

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
    internal static Capture? AllBut(int pid)
    {
        var ap = new ActivationParams { Type = 1 /* process loopback */, Pid = pid, Mode = 1 /* all but it */ };
        var mem = Marshal.AllocHGlobal(Marshal.SizeOf<ActivationParams>());
        try
        {
            Marshal.StructureToPtr(ap, mem, false);
            var v = new BlobVariant { vt = 65 /* VT_BLOB */, size = Marshal.SizeOf<ActivationParams>(), data = mem };
            var iid = typeof(IAudioClient).GUID;
            var h = new Handler();
            if (ActivateAudioInterfaceAsync(@"VAD\Process_Loopback", ref iid, ref v, h, out var op) != 0) return null;
            if (!h.Done.Wait(3000) || op.GetActivateResult(out int hr, out var o) != 0 || hr != 0 || o is not IAudioClient c) return null;
            return new Capture(c);
        }
        catch (Exception ex) when (ex is COMException or EntryPointNotFoundException or ArgumentException or NotImplementedException) { return null; }
        finally { Marshal.FreeHGlobal(mem); }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    internal struct WAVEFORMATEX { public ushort wFormatTag, nChannels; public int nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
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

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long buffer, long period, ref WAVEFORMATEX fmt, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long t);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, ref WAVEFORMATEX fmt, IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr fmt);
        [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong pos, out ulong qpc);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }
}
