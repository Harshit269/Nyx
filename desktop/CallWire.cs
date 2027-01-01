using System.Buffers.Binary;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>How your mic gets into a call on the phone, in the order they're tried. (The phone's CallWay says what each one is.)</summary>
public enum CallWay { Music, MusicMicOn, Assistant, Voice, PhoneMic }

/// <summary>Where the phone waits with a call's sound: at its address on the Wi-Fi, or at this laptop's end of the cable.</summary>
/// <param name="Close">Takes down the way through the cable, once it isn't needed any more.</param>
public sealed record CallDoor(string Ip, int Port, Action? Close = null);

/// <summary>
/// A call's sound on this laptop without Bluetooth: over the cable or Wi-Fi, like everything else between the two.
/// Nyx on the phone sends what they say and takes what your mic hears, each sealed under a key of its own that's
/// made for this one call. (What the phone needs for it is in MainWindow.CallWire.cs.)
/// </summary>
public sealed class CallWire
{
    readonly Func<JsonObject, Task> _tell;
    readonly Func<int, Task<CallDoor?>> _door;
    readonly Func<CallSpeaker> _speaker;
    readonly Func<CallMic> _mic;
    Line? _line;
    volatile bool _muted;

    /// <summary>The sound came or went, or something about it is different. (On any thread.)</summary>
    public event Action? Changed;
    /// <summary>It's over: why, and whether you had heard them here by then. (On any thread.)</summary>
    public event Action<string, bool>? Ended;

    /// <param name="tell">Says something to the phone, over the link.</param>
    /// <param name="door">The way to a port of the phone's; null when there's none.</param>
    public CallWire(Func<JsonObject, Task> tell, Func<int, Task<CallDoor?>> door) : this(tell, door, () => new CallSpeaker(), () => new CallMic()) { }
    internal CallWire(Func<JsonObject, Task> tell, Func<int, Task<CallDoor?>> door, Func<CallSpeaker> speaker, Func<CallMic> mic) => (_tell, _door, _speaker, _mic) = (tell, door, speaker, mic);

    /// <summary>A call's sound is asked for, or here already.</summary>
    public bool On => Volatile.Read(ref _line) != null;
    /// <summary>It's here.</summary>
    public bool Here => Volatile.Read(ref _line) is { Heard: true };
    /// <summary>Which call this is; 0 without one.</summary>
    public int Call => Volatile.Read(ref _line)?.Id ?? 0;
    /// <summary>The headset it's on ("Some Headset"); empty when that's the laptop itself.</summary>
    public string Speaker => Volatile.Read(ref _line)?.Speaker?.Name ?? "";
    public CallWay Way { get; private set; }
    /// <summary>The phone takes your mic's sound this way, as far as it knows. (Whether they hear you, only they can say.)</summary>
    public bool Talking { get; private set; }

    /// <summary>Windows' privacy settings keep the mic from Nyx, so they hear nothing of you.</summary>
    public bool MicRefused => Volatile.Read(ref _line) is { MicRefused: true };

    /// <summary>
    /// Your mic is off for this call. (It stays off when the sound goes away and comes back.) The phone has to know:
    /// its own mic may be in the call as well, or instead.
    /// </summary>
    public bool Muted { get => _muted; set { _muted = value; TellMuted(); Changed?.Invoke(); } }

    void TellMuted() { if (Volatile.Read(ref _line) is { } l) _ = _tell(new JsonObject { ["t"] = "call_wire_mute", ["id"] = l.Id, ["off"] = _muted }); }

    /// <summary>The helper's key, made from what the pairing agreed on. (That itself never goes to it.)</summary>
    public static string HelperKey(byte[] secret) => Convert.ToBase64String(LinkCipher.Mac(secret, "C", Encoding.ASCII.GetBytes("nyx calls"), Array.Empty<byte>()));

    /// <summary>Asks for a call's sound. That may be a little before there is a call: the phone waits for it.</summary>
    /// <param name="sure"><paramref name="way"/> is known to work with this phone.</param>
    public void Begin(CallWay way, bool sure)
    {
        if (On) return;
        var l = new Line();
        (Way, Talking) = (way, false);
        Volatile.Write(ref _line, l);
        _ = _tell(new JsonObject
        {
            ["t"] = "call_wire", ["id"] = l.Id, ["key"] = Convert.ToBase64String(l.Key), ["mic"] = Convert.ToBase64String(l.MicKey),
            ["way"] = (int)way, ["sure"] = sure
        });
        _ = Task.Delay(8000, l.Stop.Token).ContinueWith(t => { if (!t.IsCanceled && l.Door == null) End(l, "silent", tell: true); }, TaskScheduler.Default);
        Changed?.Invoke();
    }

    /// <summary>They can't hear you: the next way in, please. (After the last one it's the first one's turn again.)</summary>
    public CallWay NextWay()
    {
        (Way, Talking) = (After(Way), false);
        if (Volatile.Read(ref _line) is { } l) _ = _tell(new JsonObject { ["t"] = "call_wire_way", ["id"] = l.Id, ["way"] = (int)Way });
        Changed?.Invoke();
        return Way;
    }

    public static CallWay After(CallWay way) => way == CallWay.PhoneMic ? CallWay.Music : way + 1;

    /// <summary>Back to the phone.</summary>
    public void End() { if (Volatile.Read(ref _line) is { } l) End(l, "laptop", tell: true); }

    /// <summary>The call is over.</summary>
    public void Over() { End(); _muted = false; }

    /// <summary>What the phone says about it: {t:"call_wire_…"}.</summary>
    public void Said(string what, JsonObject m)
    {
        int Number(string key) => m[key] is JsonValue v && v.TryGetValue(out int n) ? n : -1;
        string words = m.ToJsonString();
        if (what == "call_wire_note") Diag.Log("call sound: on the phone " + (words.Length > 2000 ? words[..2000] : words)); // (its driver's complaints come after the call)
        if (Volatile.Read(ref _line) is not { } l || Number("id") != l.Id) return;
        switch (what)
        {
            case "call_wire_ready" when Number("port") is > 0 and < 65536 and var port && l.Door == null: _ = ConnectAsync(l, port); break;
            case "call_wire_end": End(l, m["why"]?.ToString() ?? "", tell: false); break;
            case "call_wire_note" when m["is"]?.ToString() == "begun": if (_muted) TellMuted(); break; // (from here on the phone's side can take it)
            case "call_wire_note" when m["is"]?.ToString() == "way" && Enum.IsDefined((CallWay)Number("way")):
                (Way, Talking) = ((CallWay)Number("way"), true);
                Changed?.Invoke();
                break;
        }
    }

    // ------------------------------------------------------------------ one call

    sealed class Line
    {
        public readonly int Id = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        public readonly byte[] Key = RandomNumberGenerator.GetBytes(32), MicKey = RandomNumberGenerator.GetBytes(32);
        // (what waits to be sent for longer than a sixth of a second comes too late anyway)
        public readonly TcpClient Tcp = new() { NoDelay = true, SendTimeout = 3000, SendBufferSize = 16 * 1024 };
        public readonly CancellationTokenSource Stop = new();
        public readonly long Began = Environment.TickCount64;
        public CallDoor? Door;
        public CallSpeaker? Speaker;
        public volatile bool Heard, MicRefused;
        public int Over, LoudestHeard, LoudestSaid;
    }

    async Task ConnectAsync(Line l, int port)
    {
        try
        {
            var door = await _door(port);
            l.Door = door ?? throw new StreamDoor.Closed(StreamDoor.Blocked);
            if (l.Over != 0) { door.Close?.Invoke(); return; }
            await StreamDoor.ConnectAsync(l.Tcp, door.Ip, door.Port, l.Stop.Token);
            var net = l.Tcp.GetStream();
            net.ReadTimeout = 20_000; // they may not have picked up yet
            SoundThread.Start("call sound in", () => Hear(l, net));
            SoundThread.Start("call sound out", () => Speak(l, net));
        }
        catch (Exception ex)
        {
            if (l.Over == 0 && ex is not StreamDoor.Closed) Diag.Log("call sound: no way to the phone (" + ex.GetType().Name + ")");
            End(l, "unreachable", tell: true);
        }
    }

    /// <summary>Their voice, piece by piece.</summary>
    void Hear(Line l, NetworkStream net)
    {
        using var speaker = _speaker();
        speaker.Moved = () => Changed?.Invoke();
        l.Speaker = speaker;
        string why = "";
        try
        {
            using var gcm = new AesGcm(l.Key, 16);
            var size = new byte[4];
            long last = 0;
            while (l.Over == 0)
            {
                net.ReadExactly(size);
                int len = BinaryPrimitives.ReadInt32BigEndian(size);
                if (len is < 28 or > 64 * 1024) throw new InvalidDataException("bad packet");
                var packet = new byte[len];
                net.ReadExactly(packet);
                var pcm = PhoneCamera.Open(gcm, packet, ref last);
                if (pcm.Length == 0) throw new InvalidDataException("an old packet");
                l.LoudestHeard = Math.Max(l.LoudestHeard, Loudest(pcm));
                if (!l.Heard) { l.Heard = true; net.ReadTimeout = 5000; Changed?.Invoke(); }
                speaker.Play(pcm);
            }
        }
        catch (Exception ex) { why = " (" + ex.GetType().Name + ")"; if (ex is IOException) AwaitWord(l); }
        if (l.Over == 0) Diag.Log("call sound: nothing comes any more" + why);
        End(l, "lost", tell: true);
    }

    /// <summary>What your mic hears. (With the mic off that's silence: the phone takes the call back when nothing comes at all.)</summary>
    void Speak(Line l, NetworkStream net)
    {
        string why = "";
        try
        {
            using var mic = _mic();
            for (long n = 1; l.Over == 0; n++)
            {
                var pcm = mic.Next();
                if (mic.Refused != l.MicRefused) { l.MicRefused = mic.Refused; Changed?.Invoke(); }
                if (_muted) Array.Clear(pcm);
                l.LoudestSaid = Math.Max(l.LoudestSaid, Loudest(pcm));
                net.Write(Packet(l.MicKey, n, pcm));
            }
        }
        catch (Exception ex) { why = " (" + ex.GetType().Name + ")"; if (ex is IOException) AwaitWord(l); }
        if (l.Over == 0) Diag.Log("call sound: the phone takes nothing any more" + why);
        End(l, "lost", tell: true);
    }

    /// <summary>
    /// The phone closes this line first, and why comes a moment later, through the other one. (Without that,
    /// "Talk on the phone" would look like a lost line, and Nyx would take the call back.)
    /// </summary>
    static void AwaitWord(Line l) { if (l.Over == 0) l.Stop.Token.WaitHandle.WaitOne(1000); }

    void End(Line l, string why, bool tell)
    {
        if (Interlocked.Exchange(ref l.Over, 1) != 0) return;
        Interlocked.CompareExchange(ref _line, null, l);
        l.Stop.Cancel();
        l.Tcp.Close();
        l.Door?.Close?.Invoke();
        if (tell) _ = _tell(new JsonObject { ["t"] = "call_wire_stop", ["id"] = l.Id });
        Diag.Log($"call sound: without Bluetooth, over after {(Environment.TickCount64 - l.Began) / 1000} s ({why}); way {Way}{(Talking ? "" : ", not taken")}, " +
                 $"loudest heard {l.LoudestHeard / 32768.0:0.000}, said {l.LoudestSaid / 32768.0:0.000}, ran dry {l.Speaker?.Dry ?? 0}, left out {l.Speaker?.LeftOut ?? 0} ms");
        Ended?.Invoke(why, l.Heard);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ the sound itself: 48 kHz, 16 bit; one ear on the way, two on this laptop

    /// <summary>20 ms of it, in bytes.</summary>
    internal const int Piece = SoundDevice.Rate / 50 * 2;

    /// <summary>One sealed piece: its length, then nonce, sound and tag.</summary>
    internal static byte[] Packet(byte[] key, long counter, byte[] pcm)
    {
        var sealedPcm = SecondScreen.Seal(key, counter, pcm);
        var o = new byte[4 + sealedPcm.Length];
        BinaryPrimitives.WriteInt32BigEndian(o, sealedPcm.Length);
        sealedPcm.CopyTo(o, 4);
        return o;
    }

    static Span<short> Samples(byte[] pcm) => MemoryMarshal.Cast<byte, short>(pcm.AsSpan());

    internal static byte[] Stereo(byte[] mono, float gain)
    {
        var from = Samples(mono);
        var o = new byte[from.Length * 4];
        var to = Samples(o);
        for (int i = 0; i < from.Length; i++) to[2 * i] = to[2 * i + 1] = (short)(from[i] * gain);
        return o;
    }

    internal static byte[] Mono(byte[] stereo)
    {
        var from = Samples(stereo);
        var o = new byte[from.Length / 2 * 2];
        var to = Samples(o);
        for (int i = 0; i < to.Length; i++) to[i] = (short)((from[2 * i] + from[2 * i + 1]) / 2);
        return o;
    }

    /// <summary>0 is silence, 32768 as loud as it gets.</summary>
    internal static int Loudest(byte[] pcm)
    {
        int m = 0;
        foreach (short s in Samples(pcm)) m = Math.Max(m, Math.Abs((int)s));
        return m;
    }
}

/// <summary>
/// What becomes of each piece of sound, by the same rule as on the phone (its Cushion): with too little waiting to be
/// heard it stutters, with too much you talk over each other. The delay a hiccup leaves is worked off between words.
/// </summary>
internal sealed class CallCushion
{
    /// <summary>In ms.</summary>
    public const int Good = 60, Most = 180;
    const int Quiet = 400;
    bool _skipping;

    /// <summary>Whether to play this piece, with that many ms still waiting before it.</summary>
    public bool Plays(int left, byte[] pcm)
    {
        if (left > Most) _skipping = true; else if (left <= Good) _skipping = false;
        return !_skipping && (left <= Good + 20 || CallWire.Loudest(pcm) > Quiet);
    }
}

/// <summary>Plays their voice where a call belongs (<see cref="CallRoute.Best"/>), and goes along when you pick something else.</summary>
internal class CallSpeaker : IDisposable
{
    const int Ms = SoundDevice.Rate / 1000;
    readonly CallCushion _cushion = new();
    SoundDevice? _on;
    SoundPlay? _play;
    float _gain = 1, _past = 1;
    long _look;

    /// <summary>The headset ("Some Headset"); empty when it's the laptop itself.</summary>
    public string Name { get; private set; } = "";
    /// <summary>Told when that's a different one.</summary>
    public Action? Moved { get; set; }
    /// <summary>How often there was nothing to play, and how much was skipped, in ms.</summary>
    public int Dry { get; private set; }
    public int LeftOut { get; private set; }

    public virtual void Play(byte[] pcm)
    {
        try
        {
            if (Environment.TickCount64 >= _look) { _look = Environment.TickCount64 + 1000; Look(); }
            if (_play == null) return;
            int left = _play.Queued / Ms;
            if (left == 0) { _play.Write(new byte[(CallCushion.Good - 20) * Ms * 4]); Dry++; }
            if (_cushion.Plays(left, pcm)) _play.Write(CallWire.Stereo(pcm, _gain)); else LeftOut += 20;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException) // it was pulled out: the next look finds another
        {
            Close();
            _look = Environment.TickCount64 + 300;
        }
    }

    void Look()
    {
        (_, var best, float past) = CallRoute.Best();
        _gain = CallRoute.Steady(past, _past);
        _past = past;
        if (best?.Id == _on?.Id) return;
        Close();
        if (best == null || (_on = SoundDevice.ById(best.Id)) == null) return;
        _play = _on.Play();
        Diag.Log("call sound: you hear them on " + best.Kind);
        string name = best.IsLaptop ? "" : best.Unit;
        if (name == Name) return;
        Name = name;
        Moved?.Invoke();
    }

    void Close()
    {
        _play?.Dispose(); _on?.Dispose();
        (_play, _on) = (null, null);
    }

    public void Dispose() => Close();
}

/// <summary>Your mic, 20 ms at a time: the one you chose in Windows, also when you choose another.</summary>
internal class CallMic : IDisposable
{
    readonly AutoResetEvent _ready = new(false);
    SoundDevice? _from;
    SoundCapture? _ear;
    byte[] _left = Array.Empty<byte>();
    long _look;

    /// <summary>Windows won't let Nyx have it (its privacy page for microphones).</summary>
    public bool Refused { get; protected set; }

    public virtual byte[] Next()
    {
        long until = Environment.TickCount64 + 100;
        while (_left.Length < CallWire.Piece)
        {
            if (Environment.TickCount64 >= until) return new byte[CallWire.Piece]; // no mic, or it says nothing: silence, so that the phone knows the laptop is still there
            try
            {
                if (Environment.TickCount64 >= _look) { _look = Environment.TickCount64 + 1000; Look(); }
                _ready.WaitOne(20);
                if (_ear != null) foreach (var part in _ear.Read()) _left = [.. _left, .. CallWire.Mono(part)];
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException)
            {
                Refused = ex is UnauthorizedAccessException;
                Close();
                _look = Environment.TickCount64 + 300;
            }
        }
        var piece = _left[..CallWire.Piece];
        _left = _left[CallWire.Piece..];
        return piece;
    }

    void Look()
    {
        var mic = SoundDevice.Default(mic: true, SoundDevice.Use.Normal);
        if (mic?.Id == _from?.Id || mic?.About() is { IsPhone: true }) { mic?.Dispose(); return; } // (never the phone's own end)
        Close();
        if (mic == null) return;
        _from = mic;
        _ear = mic.Listen(_ready);
        Refused = false;
        Diag.Log("call sound: your mic is " + mic.About().Kind);
    }

    void Close()
    {
        _ear?.Dispose(); _from?.Dispose();
        (_ear, _from) = (null, null);
    }

    public void Dispose() { Close(); _ready.Dispose(); }
}
