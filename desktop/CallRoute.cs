using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// Sees to it that a call with its sound on this laptop is heard where everything else is: on the output you
/// chose in Windows. Windows itself carries the sound between the phone and the laptop, and is left alone while
/// that goes to the right place. When it doesn't, Nyx carries it there and silences Windows' way meanwhile.
/// </summary>
public sealed class CallRoute
{
    /// <summary>What it's heard on turned out to be something else.</summary>
    public event Action? Changed;
    /// <summary>The headset or speakers the call is on ("Some Headset"); empty when that's the laptop itself, or not known.</summary>
    public string On { get; private set; } = "";

    readonly Func<SoundPlace, bool> _isPhone;
    readonly object _gate = new();
    readonly AutoResetEvent _wake = new(false);
    readonly Way _voice, _mic;
    readonly Dictionary<string, (string Kind, float Peak)> _loudest = new();
    Thread? _work;
    volatile bool _on, _micOff;
    bool _ended;
    float _past;
    string _said = "";

    public CallRoute() : this(p => p.IsPhone) { }
    internal CallRoute(Func<SoundPlace, bool> isPhone)
    {
        _isPhone = isPhone;
        _voice = new Way("callMutedVoice", _wake);
        _mic = new Way("callMutedMic", _wake);
    }

    /// <summary>
    /// Where a call belongs: on the output you chose, like any other sound. Only when that's a program's own
    /// (which passes the sound on to who knows what) and Windows has a real headset for calls, on that directly.
    /// </summary>
    internal static SoundPlace? Belongs(SoundPlace? chosen, SoundPlace? calls)
    {
        if (calls is { IsPhone: true }) calls = null;
        if (chosen == null || chosen.IsPhone) return calls;
        return chosen.IsSoftware && calls is { IsSoftware: false, BuiltIn: false, IsScreen: false } ? calls : chosen;
    }

    /// <summary>What you chose in Windows, where a call belongs right now, and how much quieter it has to be for going past what you chose.</summary>
    internal static (SoundPlace? Chosen, SoundPlace? Best, float Gain) Best()
    {
        using var chosen = SoundDevice.Default(use: SoundDevice.Use.Normal);
        using var calls = SoundDevice.Default(use: SoundDevice.Use.Calls);
        var pick = chosen?.About();
        var best = Belongs(pick, calls?.About());
        return (pick, best, chosen != null && calls != null && best?.Id == calls.Id ? Past(chosen, calls) : 1);
    }

    /// <param name="on">A call's sound is on this laptop.</param>
    /// <param name="micOff">Your mic is switched off for it.</param>
    public void Follow(bool on, bool micOff)
    {
        lock (_gate)
        {
            _micOff = micOff;
            _mic.Gain = micOff ? 0 : 1; // at once, not at the next look
            if (on == _on || on && _ended) return;
            _on = on;
            if (on && _work == null) (_work = new Thread(Work) { IsBackground = true, Name = "call route" }).Start();
            _wake.Set();
        }
    }

    /// <summary>Nyx is about to end: Windows gets its way back first.</summary>
    public void Stop()
    {
        lock (_gate) _ended = true;
        Follow(false, false);
        _work?.Join(1500);
    }

    void Work()
    {
        while (true)
        {
            _voice.Begin(); _mic.Begin(); _loudest.Clear(); _said = ""; _past = 0;
            while (_on)
            {
                try { Look(); }
                catch (Exception ex) { Say("couldn't look where it plays (0x" + ex.HResult.ToString("X8") + ")"); }
                _wake.WaitOne(500);
            }
            _voice.Leave(); _mic.Leave();
            if (_loudest.Count > 0) Diag.Log("call sound: loudest during it: " + string.Join(", ", _loudest.Values.Select(x => x.Kind + " " + x.Peak.ToString("0.000"))));
            Heard("");
            lock (_gate) if (!_on) { _work = null; return; }
        }
    }

    void Look()
    {
        var mics = SoundDevice.All(mics: true);
        var outs = SoundDevice.All();
        var lines = new List<SoundSession>();
        try
        {
            // Windows' own way shows as a line in its volume mixer, on the device it plays on and named after the one it listens to
            (SoundPlace To, SoundPlace From, SoundSession Line)? voice = null, mic = null;
            var ears = mics.Select(d => d.About()).ToList();
            foreach (var d in outs)
            {
                var to = d.About();
                Loudest(to, d.Peak);
                foreach (var s in d.Sessions())
                {
                    lines.Add(s);
                    if (s.Pid == Environment.ProcessId || !s.Playing || s.Name is not { Length: > 0 } name) continue;
                    if (ears.Find(e => e.Name == name && _isPhone(e) != _isPhone(to)) is not { } from) continue;
                    if (_isPhone(to)) mic ??= (to, from, s); else voice ??= (to, from, s);
                }
            }

            if (voice is { } v)
            {
                var (pick, there, past) = Best();
                var best = there ?? v.To;
                bool right = best.Id == v.To.Id;
                Say("Windows plays it on " + v.To.Kind + (right ? ", as it should" : v.To.Id == pick?.Id ? ", your default; Nyx takes it to " + best.Kind : "; Nyx takes it to " + best.Kind));
                _voice.See(v.Line, v.To.Id, v.From.Id, right ? null : best.Id, Steady(past, _past));
                _past = past;
                Heard(best.IsLaptop ? "" : best.Unit);
            }
            else { _voice.Leave(); if (_said.Length == 0) Say("no line of Windows' for it yet"); }

            if (mic is { } m)
            {
                using var chosen = SoundDevice.Default(mic: true, SoundDevice.Use.Normal);
                var best = chosen?.About();
                bool right = best == null || best.Name == m.From.Name || _isPhone(best);
                if (!right) Say("Windows listens to " + m.From.Kind + "; Nyx takes your default, " + best!.Kind);
                _mic.See(m.Line, m.To.Id, right ? m.From.Id : best!.Id, right ? null : m.To.Id, _micOff ? 0 : 1);
            }
            else _mic.Leave();
        }
        finally
        {
            foreach (var s in lines) if (!_voice.Holds(s) && !_mic.Holds(s)) s.Dispose();
            foreach (var d in outs.Concat(mics)) d.Dispose();
        }
    }

    /// <summary>
    /// The volume keys turn your default up and down, and that has to count for a call that goes past it, too.
    /// (Some programs keep the headset's own volume in step with their device's: then it's in there already.)
    /// </summary>
    static float Past(SoundDevice chosen, SoundDevice headset) =>
        chosen.Id == headset.Id ? 1 : chosen.Muted ? 0 : Math.Abs(chosen.Volume - headset.Volume) < 0.02f ? 1 : chosen.Gain;

    /// <summary>Quieter only when it's quieter twice in a row: a look in between two sliders that move together shows a difference that isn't one.</summary>
    internal static float Steady(float past, float before) => past == 0 ? 0 : Math.Max(past, before);

    void Loudest(SoundPlace p, float peak)
    {
        if (peak > 0.0005f && peak > _loudest.GetValueOrDefault(p.Id).Peak) _loudest[p.Id] = (p.Kind, peak);
    }

    void Say(string what)
    {
        if (what == _said) return;
        _said = what;
        Diag.Log("call sound: " + what);
    }

    void Heard(string on)
    {
        if (on == On) return;
        On = on;
        Changed?.Invoke();
    }

    /// <summary>One direction of the call: the other side's voice, or yours.</summary>
    /// <param name="pref">
    /// Windows keeps a line's mute for the next call on that device, whoever set it. So it's written down until it's
    /// given back: if Nyx is ended halfway, the next call there does it.
    /// </param>
    sealed class Way(string pref, AutoResetEvent wake)
    {
        volatile SoundCarry? _carry;
        SoundSession? _silenced;
        int _fails;
        long _again;
        bool _letBe;
        string _note = "";

        public float Gain { set { if (_carry is { } c) c.Gain = value; } }
        public bool Holds(SoundSession s) => ReferenceEquals(s, _silenced);
        public void Begin() { _fails = 0; _again = 0; _letBe = false; }

        /// <param name="line">Windows' line in the mixer for this direction.</param>
        /// <param name="on">The device it's on.</param>
        /// <param name="to">Where to take it instead; null when Windows has it right.</param>
        public void See(SoundSession line, string on, string from, string? to, float gain)
        {
            if (_carry is { Wrong: { } wrong })
            {
                if (++_fails <= 3) Diag.Log("call sound: carrying it failed (" + wrong.GetType().Name + " 0x" + wrong.HResult.ToString("X8") + ")");
                _again = Environment.TickCount64 + 500 * Math.Min(_fails, 10);
                Leave();
            }
            if (to == null || _letBe || _carry != null && (_carry.From != from || _carry.To != to)) Leave();
            if (to != null && !_letBe && _carry == null && Environment.TickCount64 >= _again) _carry = new SoundCarry(from, to, wake) { Gain = gain };
            if (_carry is { } c) c.Gain = gain;
            string note = pref + ":" + on;
            if (_carry is { Flowing: true }) Silence(line, note);
            else { GiveBack(); if (AppPrefs.Get(note, false)) { line.Muted = false; AppPrefs.Set(note, false); } } // left over from a Nyx that was ended
        }

        void Silence(SoundSession line, string note)
        {
            bool muted = line.Muted;
            if (_silenced?.Id == line.Id)
            {
                if (!muted) { _letBe = true; Leave(); } // you switched it back on in the mixer: then that's how you want it
                return;
            }
            if (muted && !AppPrefs.Get(note, false)) return; // you had silenced it yourself
            GiveBack();
            AppPrefs.Set(note, true);
            line.Muted = true;
            (_silenced, _note) = (line, note);
        }

        void GiveBack()
        {
            if (_silenced is not { } s) return;
            _silenced = null;
            try { s.Muted = false; AppPrefs.Set(_note, false); } // (this works after the call is over, too)
            catch (Exception ex) when (ex is COMException or InvalidCastException) { } // still written down
            s.Dispose();
        }

        /// <summary>Windows has it again.</summary>
        public void Leave()
        {
            GiveBack();
            if (_carry is not { } c) return;
            _carry = null;
            c.Dispose();
            if (c.Seconds > 0) Diag.Log($"call sound: carried it for {c.Seconds} s (ran dry {c.Dry}, left out {c.LeftOut / 48} ms)");
        }
    }
}

/// <summary>Takes a call's sound from one device to another, on a thread of its own.</summary>
internal sealed class SoundCarry : IDisposable
{
    const int Ms = SoundDevice.Rate / 1000;
    /// <summary>How many samples may wait to be heard. With too few it stutters, with too many you talk over each other.</summary>
    internal const int Cushion = 40 * Ms, Most = 120 * Ms;

    public string From { get; }
    public string To { get; }
    readonly EventWaitHandle _told;
    readonly ManualResetEvent _stop = new(false);
    readonly Thread _thread;
    volatile float _gain = 1;
    volatile Exception? _wrong;
    long _first, _last = long.MinValue / 2;

    public float Gain { set => _gain = value; }
    /// <summary>Why it ended by itself.</summary>
    public Exception? Wrong => _wrong;
    /// <summary>Sound is coming in and going out.</summary>
    public bool Flowing => _wrong == null && Environment.TickCount64 - Interlocked.Read(ref _last) < 1500;
    public int Seconds => _first == 0 ? 0 : (int)((Interlocked.Read(ref _last) - _first) / 1000);
    public int Dry { get; private set; }
    public int LeftOut { get; private set; }

    /// <param name="told">Set when the sound begins to flow, and when something is wrong.</param>
    public SoundCarry(string from, string to, EventWaitHandle told)
    {
        (From, To, _told) = (from, to, told);
        _thread = SoundThread.Start("call sound", Run);
    }

    void Run()
    {
        try
        {
            using var from = SoundDevice.ById(From) ?? throw new InvalidOperationException("what it comes from is gone");
            using var to = SoundDevice.ById(To) ?? throw new InvalidOperationException("what it goes to is gone");
            using var ready = new AutoResetEvent(false);
            using var play = to.Play();
            using var ear = from.Listen(ready);
            var either = new WaitHandle[] { _stop, ready };
            int skip = 0;
            while (WaitHandle.WaitAny(either, 200) != 0)
                foreach (var part in ear.Read())
                {
                    int waiting = play.Queued;
                    if (waiting == 0) { play.Write(new byte[Cushion * 4]); if (_first != 0) Dry++; }
                    else if (waiting > Most) skip = waiting - Cushion; // the two devices' clocks are never quite the same
                    int cut = Math.Min(skip, part.Length / 4);
                    skip -= cut;
                    LeftOut += cut;
                    play.Write(Quieter(part, cut, _gain));
                    bool begun = !Flowing;
                    Interlocked.Exchange(ref _last, Environment.TickCount64);
                    if (_first == 0) _first = _last;
                    if (begun) _told.Set();
                }
        }
        catch (Exception ex) { _wrong = ex; _told.Set(); }
    }

    /// <summary>16-bit stereo without its first samples, turned down.</summary>
    internal static byte[] Quieter(byte[] pcm, int cut, float gain)
    {
        if (cut == 0 && gain >= 1) return pcm;
        var o = pcm.AsSpan(cut * 4).ToArray();
        if (gain < 1) foreach (ref short s in MemoryMarshal.Cast<byte, short>(o.AsSpan())) s = (short)(s * gain);
        return o;
    }

    public void Dispose()
    {
        _stop.Set();
        _thread.Join(500);
    }
}

/// <summary>A thread for a call's sound: a game on every core mustn't chop that up.</summary>
internal static class SoundThread
{
    public static Thread Start(string name, Action work)
    {
        var t = new Thread(() =>
        {
            uint task = 0;
            IntPtr boost = AvSetMmThreadCharacteristics("Pro Audio", ref task);
            try { work(); }
            finally { if (boost != IntPtr.Zero) AvRevertMmThreadCharacteristics(boost); }
        }) { IsBackground = true, Name = name, Priority = ThreadPriority.Highest };
        t.Start();
        return t;
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, EntryPoint = "AvSetMmThreadCharacteristicsW")] static extern IntPtr AvSetMmThreadCharacteristics(string task, ref uint index);
    [DllImport("avrt.dll")] static extern bool AvRevertMmThreadCharacteristics(IntPtr handle);
}
