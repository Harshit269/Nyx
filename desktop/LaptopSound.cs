using System.Drawing;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>One program that plays something on this laptop, and where you hear it.</summary>
/// <param name="Id">Its file's name, without ".exe".</param>
/// <param name="Set">What you chose for it: true the phone, false the laptop, null nothing of its own.</param>
/// <param name="Call">A call: Windows lets nobody pick that up, so it stays here.</param>
public sealed record SoundApp(string Id, string Name, bool OnPhone, bool? Set, bool Call, bool Kept, bool Silent);

/// <summary>
/// This laptop's sound on the phone, 48 kHz stereo, sealed 20 ms at a time with AES-256-GCM like the picture. The key
/// is fresh, made by the phone, and only ever travels inside Nyx's own encrypted link.
///
/// Each program goes its own way (<see cref="SoundSplit"/>): one whose sound is on the phone is turned down here, in
/// Windows' mixer, so far that nobody hears it (not muted: then there'd be nothing to pick up), and what's picked up is made as loud as it was. The rest just plays on.
/// The laptop's own volume is never touched.
/// </summary>
public sealed class LaptopSound : IDisposable
{
    public const int FrameBytes = SoundDevice.Rate / 50 * 4; // 20 ms of 16-bit stereo

    readonly byte[] _key;
    readonly CancellationTokenSource _stop = new();
    TcpClient? _tcp;
    Task _pump = Task.CompletedTask;
    volatile bool _asked; // stopped on purpose, not by a lost connection
    long _counter;

    /// <summary>It ended; null when it was stopped on purpose, otherwise why.</summary>
    public event Action<string?>? Ended;
    /// <summary>Another program plays, or one goes another way now. (On a thread of its own.)</summary>
    public event Action? Changed;
    public static bool Ours;
    static long _playedThere = -60_000;
    /// <summary>Something of this laptop is heard on the phone right now.</summary>
    public static bool PlaysThere => Environment.TickCount64 - Interlocked.Read(ref _playedThere) < 2000;
    public bool Running { get; private set; }
    /// <summary>This Windows can tell programs apart. If not, everything plays on both.</summary>
    public bool CanSplit { get; private set; } = true;

    SoundWay _way = SoundWay.Phone;
    Func<Rectangle?> _screen = () => null;
    /// <summary>How it's shared out. <paramref name="screen"/>: where the phone's part of the desktop is right now, while it's a second screen.</summary>
    public void Follow(SoundWay way, Func<Rectangle?> screen) { lock (_gate) { _way = way; _screen = screen; } _lookNow.Set(); }

    public LaptopSound(byte[] key) => _key = key;

    public async Task RunAsync(string phoneIp, int port)
    {
        Running = true;
        string? why = null;
        System.Diagnostics.Process? guard = null;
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
            guard = StartGuard();
            // a thread of its own: sound mustn't wait for anything else Nyx is doing
            var pump = Task.Factory.StartNew(() => Pump(net), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            _pump = pump;
            await pump;
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (!_asked) why = "The phone stopped listening.";
        }
        catch (Exception ex)
        {
            Diag.Log("laptop sound: " + ex);
            why = "Windows couldn't share its sound (" + ErrorText.Plain(ex) + ").";
        }
        finally
        {
            Running = false;
            _tcp = null;
            try { guard?.Kill(); } catch { }
            guard?.Dispose();
            Ended?.Invoke(_asked ? null : why);
        }
    }

    void Pump(NetworkStream net)
    {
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

        using (var able = SoundDevice.Only(Environment.ProcessId))
            if (able == null) { CanSplit = false; Changed?.Invoke(); PumpDevice(Send, () => lastSent); return; }

        var looking = Task.Factory.StartNew(LookOn, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        var mix = new SoundMix();
        var pcm = new byte[FrameBytes];
        int quiet = 0;
        long metered = Environment.TickCount64;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                long now = Environment.TickCount64;
                bool meter = now - metered >= 50, changed = false;
                List<byte[]>? go = null;
                lock (_gate)
                {
                    foreach (var s in _sources) s.Take(now);
                    if (meter) foreach (var s in _sources) changed |= s.Meter((int)Math.Min(now - metered, 100), _sources);
                    while (mix.Next(_sources.Where(s => s.Goes).Select(s => s.Part).ToList(), now, pcm, out bool silent))
                    {
                        quiet = silent ? quiet + 1 : 0;
                        if (quiet < 25) (go ??= new()).Add((byte[])pcm.Clone()); // half a second of nothing: then it rests
                    }
                }
                if (meter) metered = now;
                if (changed) _lookNow.Set();
                foreach (var f in go ?? []) Send(f);
                // nothing playing sends nothing, except now and then so the phone knows we're here
                if (now - lastSent > 1000) Send(new byte[FrameBytes]);
                _stop.Token.WaitHandle.WaitOne(5);
            }
        }
        finally
        {
            _stop.Cancel();
            _lookNow.Set();
            try { looking.Wait(5000); } catch (AggregateException) { }
            lock (_gate)
            {
                foreach (var s in _sources) s.Dispose();
                _sources.Clear();
                _apps = [];
            }
        }
    }

    /// <summary>Older Windows can only share all that one output plays. There the laptop keeps playing as well.</summary>
    void PumpDevice(Action<byte[]> send, Func<long> lastSent)
    {
        var frame = new byte[FrameBytes];
        int filled = 0, fails = 0;
        void Take(SoundCapture cap)
        {
            foreach (var part in cap.Read())
                for (int at = 0; at < part.Length;)
                {
                    int n = Math.Min(part.Length - at, FrameBytes - filled);
                    Buffer.BlockCopy(part, at, frame, filled, n);
                    at += n;
                    filled += n;
                    if (filled < FrameBytes) continue;
                    send(frame);
                    filled = 0;
                }
            if (Environment.TickCount64 - lastSent() > 1000) { filled = 0; send(new byte[FrameBytes]); }
            _stop.Token.WaitHandle.WaitOne(5);
        }
        while (!_stop.IsCancellationRequested)
        {
            using var dev = SoundDevice.Default() ?? throw new InvalidOperationException("no speakers or headphones");
            try
            {
                using var cap = dev.Loopback();
                fails = 0;
                long checkedAt = Environment.TickCount64;
                while (!_stop.IsCancellationRequested)
                {
                    Take(cap);
                    if (Environment.TickCount64 - checkedAt < 1000) continue;
                    checkedAt = Environment.TickCount64;
                    using var cur = SoundDevice.Default();
                    if (cur?.Id != dev.Id) break;
                }
            }
            catch (COMException) when (++fails < 10) { _stop.Token.WaitHandle.WaitOne(300); } // the output went away: take the next one
        }
    }

    // ------------------------------------------------------------ one program's sound

    readonly object _gate = new(); // the sources, and where they go
    readonly List<Source> _sources = new();
    readonly AutoResetEvent _lookNow = new(false);
    SoundApp[] _apps = [];

    /// <summary>Who plays something, or has a place of its own.</summary>
    public IReadOnlyList<SoundApp> Apps { get { lock (_gate) return _apps; } }

    /// <summary>
    /// One line in Windows' mixer. It's turned down by its channels (left, right): its own volume, the one you and the
    /// program see and move, stays as it is.
    /// </summary>
    sealed class Line : IDisposable
    {
        /// <summary>80 dB down: nobody hears it, and the fractions Windows counts in still have it whole.</summary>
        internal const float Low = 0.0001f;
        public readonly string Id;
        /// <summary>The output it plays on.</summary>
        public readonly string On;
        readonly SoundSession _session;
        readonly SoundDevice? _output;
        readonly string _key;
        float[] _own = [];
        bool _down;

        public Line(SoundSession session, string output)
        {
            (_output, On) = (SoundDevice.ById(output), output);
            (_session, Id, _key) = (session, session.Id, session.Key);
            GiveBack(session, TurnedDown()); // it was closed while it was turned down, and Windows remembered that
        }

        public bool IsDown => _down;
        public bool Over => _session.Over;
        /// <summary>How loud it would be without Nyx.</summary>
        public float Shown => _session.Muted ? 0 : _session.Peak * _session.Volume;
        /// <summary>How loud the output is that it plays on, everybody together.</summary>
        public float? Output => _output?.Peak;

        public void Down()
        {
            if (_down)
            {
                if (!_session.Channels.Zip(_own).Any(c => c.First > c.Second * Low * 2)) return;
                Remember(_key, _own);
                _session.Channels = Lowered(_own);
                return;
            }
            _own = _session.Channels;
            if (_own.Length == 0 || _own.All(c => c < 0.001f)) return; // nothing to turn down
            lock (_prefLock)
            {
                Remember(_key, _own); // if Nyx is ended halfway, it's turned up again from this
                DownNow[_key] = DownNow.GetValueOrDefault(_key) + 1;
            }
            _session.Channels = Lowered(_own);
            _down = true;
        }

        public void Up()
        {
            if (!_down) return;
            _down = false;
            lock (_prefLock) if (--DownNow[_key] == 0) DownNow.Remove(_key);
            // a program that's closed is seen to where Windows remembers its volume
            if (_session.Over) { Task.Run(RestoreIfLeftDown); return; }
            _session.Channels = _own;
            Forget(_key);
        }

        public void Dispose()
        {
            Up();
            _session.Dispose();
            _output?.Dispose();
        }
    }

    sealed class Source(string app, int pid) : IDisposable
    {
        /// <summary>Louder than anything that's turned down can be: this came before it was, or the program turned itself up.</summary>
        const float TooLoud = 1.5f * Line.Low;
        public readonly string App = app;
        public readonly int Pid = pid;
        public readonly List<Line> Lines = new();
        public readonly SoundMix.Part Part = new();
        CallGuess _guess = new();
        SoundCapture? _cap;
        bool _wanted, _down;
        long _fullUntil;
        float _heard, _heardBefore;

        /// <summary>It should play on the phone, and isn't picked up yet (or no longer: the output went away).</summary>
        public bool Unheard => _wanted && _cap == null;
        /// <summary>When something last came out of it.</summary>
        public long LoudAt { get; private set; } = -60_000;
        /// <summary>It plays, but Windows gives none of it: a call, or a program that doesn't allow it.</summary>
        public bool Kept => _guess.Kept;
        /// <summary>Its own volume is at 0: there's nothing to hear anywhere.</summary>
        public bool Silent => _guess.Silent;
        /// <summary>It plays on the phone.</summary>
        public bool Goes => _wanted && !_guess.Is && _cap != null;

        public void Want(bool phone)
        {
            _wanted = phone;
            if (!phone) Leave(); // what stays here isn't touched, or listened to
        }

        public void PickUp(SoundCapture cap) => _cap = cap;

        void Leave()
        {
            Up();
            _cap?.Dispose();
            _cap = null;
            _guess = new();
        }

        public void Take(long now)
        {
            if (_cap == null) return;
            try
            {
                foreach (var part in _cap.Read())
                {
                    var pcm = MemoryMarshal.Cast<byte, float>(part);
                    float top = 0;
                    foreach (float f in pcm) top = Math.Max(top, Math.Abs(f));
                    if (Goes && !_down && top > 0.00001f) // now that something is there to be heard, not before
                    {
                        _down = true;
                        foreach (var l in Lines) l.Down();
                        now = Environment.TickCount64;
                        _fullUntil = now + 120; // what's already on its way is as loud as it was
                    }
                    if (_down && top > TooLoud) _fullUntil = Math.Max(_fullUntil, now + 50); // on its way down
                    float gain = _down && now >= _fullUntil ? 1 / Line.Low : 1;
                    _heard = Math.Max(_heard, top * gain);
                    if (Goes) Part.Add(pcm, gain, now);
                }
            }
            catch (COMException) { Leave(); }
        }

        /// <summary>Compares what the mixer shows with what's picked up. True: it turned out to be a call, or no longer is one.</summary>
        public bool Meter(int ms, List<Source> all)
        {
            float shown = 0, others = 0;
            float? output = null;
            try
            {
                Line? loudest = null;
                foreach (var l in Lines) if (l.Shown is var s && s > shown) (shown, loudest) = (s, l);
                if (_guess.Is && loudest != null)
                {
                    others = all.Where(s => s != this).SelectMany(s => s.Lines).Where(l => l.On == loudest.On && !l.IsDown).Sum(l => l.Shown);
                    output = loudest.Output;
                }
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException) { }
            if (shown > 0.001f)
            {
                LoudAt = Environment.TickCount64;
                if (Goes) Interlocked.Exchange(ref _playedThere, LoudAt);
            }
            if (_cap == null) return false;
            var was = (_guess.Is, _guess.Silent, _guess.Kept);
            _guess.Look(shown, Math.Max(_heard, _heardBefore), ms, output, others); // (what's picked up comes a moment later than it shows)
            (_heardBefore, _heard) = (_heard, 0);
            if (was == (_guess.Is, _guess.Silent, _guess.Kept)) return false;
            if (!Goes) Up();
            return true;
        }

        /// <summary>A line that was picked up with another process of the same program until now. It stays as it is: no jump.</summary>
        public void Adopt(Line line, long now)
        {
            Lines.Add(line);
            if (!line.IsDown || _down) return;
            _down = true;
            _fullUntil = now + 120;
        }

        public void Check()
        {
            foreach (var l in Lines.Where(l => l.Over).ToList()) { Lines.Remove(l); l.Dispose(); }
            if (_down) foreach (var l in Lines) l.Down(); // (a new line of a program that's down already)
        }

        void Up()
        {
            _down = false;
            foreach (var l in Lines) l.Up();
            Part.Clear();
        }

        public void Dispose()
        {
            Up();
            foreach (var l in Lines) l.Dispose();
            _cap?.Dispose();
            _cap = null;
        }
    }

    // ------------------------------------------------------------ who plays, and where it goes

    void LookOn()
    {
        string said = "";
        int fails = 0;
        while (!_stop.IsCancellationRequested)
        {
            try { Look(); fails = 0; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { if (fails++ == 0) Diag.Log("laptop sound: looking: " + ex); }
            string now = string.Join("|", Apps);
            if (now != said) { said = now; Changed?.Invoke(); }
            WaitHandle.WaitAny([_stop.Token.WaitHandle, _lookNow], 400);
        }
    }

    void Look()
    {
        var programs = new Programs();
        (SoundWay way, Rectangle? screen) = Way();
        // every line in the mixer, on every output
        var lines = new List<(SoundSession Session, int Pid, string App, string Output)>();
        var sounding = new HashSet<int>(); // (Nyx itself, too)
        foreach (var dev in SoundDevice.All())
            using (dev)
                try
                {
                    foreach (var s in dev.Sessions())
                    {
                        int pid = (int)s.Pid;
                        if (pid != 0 && !s.Over) sounding.Add(pid);
                        // (0: Windows' own dings. Nyx and scrcpy: the phone's sound mustn't go back to it)
                        if (pid == 0 || pid == Environment.ProcessId || s.Over || programs.App(pid) is not { Length: > 0 } app || app is "nyx" or "scrcpy" || SoundSplit.CarriesOthers(app)) s.Dispose();
                        else lines.Add((s, pid, app, dev.Id));
                    }
                }
                catch (COMException) { } // unplugged this very moment
        var talking = Talking(programs);
        var windows = way == SoundWay.Window && screen is { } where ? SecondScreen.ListWindows(where) : [];
        var chosen = Chosen();

        bool Phone(string app)
        {
            var own = windows.Where(w => programs.AppOf(w).Equals(app, StringComparison.Ordinal)).Select(w => (w.Title, w.OnPhone)).ToList();
            bool there = own.Any(w => w.OnPhone);
            if (there && own.Any(w => !w.OnPhone)) there = SoundSplit.OnPhone(own, MediaWatcher.Title(app));
            return SoundSplit.ToPhone(way, chosen.TryGetValue(app, out bool set) ? set : null, talking.Contains(app), there);
        }
        var phone = lines.Select(l => l.App).Distinct().ToDictionary(a => a, Phone);

        // a program is picked up with everything it started: one of its own children isn't picked up again
        var pids = lines.Select(l => l.Pid).Distinct().ToList();
        int Root(int pid)
        {
            for (int i = 0; i < pids.Count && pids.FirstOrDefault(p => p != pid && programs.StartedBy(pid, p) && programs.App(p) == programs.App(pid)) is var up and > 0; i++) pid = up;
            return pid;
        }
        // ...but another program it started (a launcher's game) would come along: then the launcher stays here
        bool Launcher(int pid, string app) => sounding.Any(p => p != pid && programs.StartedBy(p, pid) && programs.App(p) != app);
        List<Source> unheard;
        lock (_gate)
        {
            foreach (var group in lines.GroupBy(l => Root(l.Pid)))
            {
                var source = _sources.FirstOrDefault(s => s.Pid == group.Key);
                if (source == null) _sources.Add(source = new Source(group.First().App, group.Key));
                foreach (var l in group)
                {
                    string id = l.Session.Id;
                    if (_sources.FirstOrDefault(s => s.Lines.Any(x => x.Id == id)) is not { } has) { source.Lines.Add(new Line(l.Session, l.Output)); continue; }
                    l.Session.Dispose();
                    if (has == source) continue;
                    var line = has.Lines.First(x => x.Id == id);
                    has.Lines.Remove(line);
                    source.Adopt(line, Environment.TickCount64);
                }
            }
            foreach (var s in _sources.ToList())
            {
                s.Want(phone.GetValueOrDefault(s.App) && !Launcher(s.Pid, s.App));
                s.Check();
                if (s.Lines.Count > 0) continue;
                _sources.Remove(s);
                s.Dispose();
            }
            unheard = _sources.Where(s => s.Unheard).ToList();
        }
        foreach (var s in unheard)
            if (SoundDevice.Only(s.Pid) is { } cap) // (this takes a moment: not under the lock)
                lock (_gate) s.PickUp(cap);
        lock (_gate)
        {
            long now = Environment.TickCount64;
            foreach (var s in _sources) if (now - s.LoudAt < 1000) _loud[s.App] = now;
            _apps = _sources.GroupBy(s => s.App)
                .Where(g => chosen.ContainsKey(g.Key) || _loud.TryGetValue(g.Key, out long at) && now - at < 60_000)
                .Select(g => new SoundApp(g.Key, programs.Name(g.Key), g.Any(s => s.Goes),
                    chosen.TryGetValue(g.Key, out bool set) ? set : null, talking.Contains(g.Key), g.Any(s => s.Kept), g.Any(s => s.Silent)))
                .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Take(12).ToArray();
        }
    }

    readonly Dictionary<string, long> _loud = new(); // who was heard, and when last
    (SoundWay, Rectangle?) Way() { lock (_gate) return (_way, _screen()); }

    /// <summary>Who has the microphone.</summary>
    static HashSet<string> Talking(Programs programs)
    {
        var who = new HashSet<string>();
        foreach (var dev in SoundDevice.All(mics: true))
            using (dev)
                try
                {
                    foreach (var s in dev.Sessions())
                        using (s)
                            if (s.Pid != 0 && s.Playing && programs.App((int)s.Pid) is { Length: > 0 } app) who.Add(app);
                }
                catch (COMException) { }
        return who;
    }

    /// <summary>Everything that runs, at one moment.</summary>
    sealed class Programs
    {
        readonly Dictionary<int, (int Parent, string File)> _all = new();
        readonly Dictionary<string, string> _exes = new();

        public Programs()
        {
            IntPtr snap = CreateToolhelp32Snapshot(2 /* processes */, 0);
            if (snap == -1) return;
            try
            {
                var e = new Entry { Size = Marshal.SizeOf<Entry>() };
                for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e)) _all[e.Pid] = (e.Parent, e.File);
            }
            finally { CloseHandle(snap); }
        }

        static bool Shell(string file) => file.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase); // a web page inside another program

        /// <summary>The program it is, as its file's name in small letters; "" if it's gone.</summary>
        public string App(int pid)
        {
            for (int i = 0; i < 8 && _all.TryGetValue(pid, out var p); i++)
            {
                if (Shell(p.File) && _all.ContainsKey(p.Parent)) { pid = p.Parent; continue; }
                string id = Id(p.File);
                if (!_exes.ContainsKey(id)) _exes[id] = SecondScreen.ExeOf((uint)pid);
                return id;
            }
            return "";
        }

        static string Id(string file) => Path.GetFileNameWithoutExtension(file).ToLowerInvariant();

        public string AppOf(SecondScreen.WindowItem w)
        {
            string exe = w.Exe;
            // apps from the Store sit in a frame of Windows' own
            if (Path.GetFileName(exe).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) exe = Quiet.ProgramOf((IntPtr)w.Id).Path;
            return Id(exe);
        }

        public bool StartedBy(int pid, int by)
        {
            for (int i = 0; i < 16; i++)
            {
                if (pid == by) return true;
                if (!_all.TryGetValue(pid, out var p) || p.Parent == pid) return false;
                pid = p.Parent;
            }
            return false;
        }

        public string Exe(string app) => _exes.GetValueOrDefault(app, "");
        public string Name(string app)
        {
            string exe = Exe(app);
            lock (Names)
            {
                if (Names.TryGetValue(app, out var known)) return known;
                string name = "";
                try { if (exe.Length > 0) name = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim() ?? ""; } catch { }
                if (name.Length is 0 or > 40) name = app.Length > 0 ? char.ToUpperInvariant(app[0]) + app[1..] : app;
                return Names[app] = name;
            }
        }

        static readonly Dictionary<string, string> Names = new();

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Entry
        {
            public int Size, Usage, Pid; public IntPtr Heap; public int Module, Threads, Parent, Priority, Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string File;
        }
        [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint what, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] static extern bool Process32First(IntPtr snap, ref Entry e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] static extern bool Process32Next(IntPtr snap, ref Entry e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    }

    // ------------------------------------------------------------ what you chose for a program

    const string AppsPref = "soundApps";

    /// <summary>Programs with a place of their own: true the phone, false the laptop.</summary>
    internal static Dictionary<string, bool> Chosen()
    {
        try
        {
            return (JsonNode.Parse(AppPrefs.GetText(AppsPref, "{}")) as JsonObject)?.Where(p => p.Value is JsonValue)
                .ToDictionary(p => p.Key, p => p.Value!.ToString() == "true") ?? new();
        }
        catch (System.Text.Json.JsonException) { return new(); }
    }

    /// <summary>One of the programs in <see cref="Apps"/> gets a place of its own, or loses it (null).</summary>
    public void Choose(string app, bool? phone)
    {
        if (Apps.All(a => a.Id != app)) return; // the phone can't name anything else
        lock (_prefLock)
        {
            var all = Chosen();
            if (phone is { } p) all[app] = p; else all.Remove(app);
            AppPrefs.SetText(AppsPref, new JsonObject(all.Select(a => KeyValuePair.Create(a.Key, (JsonNode?)a.Value))).ToJsonString());
        }
        _lookNow.Set();
    }

    // ------------------------------------------------------------ nothing stays turned down

    const string LowPref = "soundTurnedDown", MutedPref = "soundMutedDevice"; // (muted: until 1.14 the whole output was)
    static readonly object _prefLock = new();

    static float[] Lowered(float[] channels) => channels.Select(c => c * Line.Low).ToArray();
    static bool IsLowered(float[] now, float[] was) => now.Length > 0 && now.Zip(was).All(c => Math.Abs(c.First - c.Second * Line.Low) <= c.Second * Line.Low * 0.01f);

    /// <summary>Lines in the mixer that are turned down, and how loud each channel was.</summary>
    static Dictionary<string, float[]> TurnedDown()
    {
        lock (_prefLock)
            try
            {
                return (JsonNode.Parse(AppPrefs.GetText(LowPref, "{}")) as JsonObject)?.Where(p => p.Value is JsonArray)
                    .ToDictionary(p => p.Key, p => p.Value!.AsArray().Select(c => Math.Clamp(c!.GetValue<float>(), 0f, 1f)).ToArray()) ?? new();
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException or NullReferenceException) { return new(); }
    }

    /// <summary>
    /// How many lines the running engine has turned down, by what Windows remembers their volume by: two windows of one
    /// player share that, and the last one's turn is the one that counts.
    /// </summary>
    static readonly Dictionary<string, int> DownNow = new();
    static void Forget(string key) { lock (_prefLock) if (!DownNow.ContainsKey(key)) Remember(key, null); }

    static void Remember(string key, float[]? channels)
    {
        if (key.Length == 0) return;
        lock (_prefLock)
        {
            var all = TurnedDown();
            if (channels != null) all[key] = channels; else if (!all.Remove(key)) return;
            AppPrefs.SetText(LowPref, new JsonObject(all.Select(a => KeyValuePair.Create(a.Key,
                (JsonNode?)new JsonArray(a.Value.Select(c => (JsonNode?)c).ToArray())))).ToJsonString());
        }
    }

    /// <summary>Nyx ended without turning a program up again (killed, or a power cut), or that program was closed meanwhile.</summary>
    public static bool AnyLeftDown => AppPrefs.GetText(LowPref, "").Length > 2 || AppPrefs.GetText(MutedPref, "").Length > 0;

    /// <summary>
    /// Gives everything its volume back that was left turned down and has nobody to turn it up any more. (What the
    /// running engine has turned down on purpose is a live line, and stays: see <paramref name="live"/>.)
    /// </summary>
    static void Restore(bool live)
    {
        foreach (string id in live ? AppPrefs.GetText(MutedPref, "").Split('|', StringSplitOptions.RemoveEmptyEntries) : [])
            try { using var dev = SoundDevice.ById(id); if (dev != null) dev.Muted = false; AppPrefs.SetText(MutedPref, ""); }
            catch { } // unplugged: next time

        var left = TurnedDown();
        if (left.Count == 0) return;
        try
        {
            foreach (var dev in SoundDevice.All())
                using (dev)
                    foreach (var s in dev.Sessions())
                        using (s)
                            if (!s.Over && left.ContainsKey(s.Key))
                            {
                                if (live) GiveBack(s, left);
                                left.Remove(s.Key);
                            }
            foreach (var (key, was) in left) if (Mend(key, was)) Forget(key);
        }
        catch (Exception ex) { Diag.Log("laptop sound: giving volumes back: " + ex.Message); } // still written down
    }

    /// <summary>After the programs that were closed while turned down. The ones that play are left alone.</summary>
    static void RestoreIfLeftDown() => Restore(live: false);
    /// <summary>For when no sound is on its way to the phone: at Nyx's start and end, and now and then.</summary>
    public static void RestoreAll() => Restore(live: true);

    static void GiveBack(SoundSession s, Dictionary<string, float[]> left)
    {
        if (left.Count == 0 || !left.TryGetValue(s.Key, out var was)) return;
        if (IsLowered(s.Channels, was)) { s.Channels = was; Diag.Log("laptop sound: a program was still turned down, it has its volume back"); }
        Forget(s.Key);
    }

    const string Saved = @"Software\Microsoft\Internet Explorer\LowRegistry\Audio\PolicyConfig\PropertyStore", SavedVolume = "{219ED5A0-9CBF-4F3A-B927-37C9E5C5F14F}";

    /// <summary>
    /// Windows remembers a closed program's volume for its next start. If that's the one Nyx turned it down to, it gets
    /// the one it had. Nothing else there is touched. True: it's as it should be (now).
    /// </summary>
    static bool Mend(string key, float[] was)
    {
        string program = key[(key.IndexOf('|') + 1)..]; // (the output's name before it is written another way there)
        bool found = false;
        using var saved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Saved);
        foreach (string name in saved?.GetSubKeyNames() ?? [])
        {
            using var one = saved!.OpenSubKey(name);
            if (one?.GetValue("") is not string whose || !whose.EndsWith("|" + program, StringComparison.OrdinalIgnoreCase)) continue;
            using var values = one.OpenSubKey(SavedVolume, writable: true);
            if (values?.GetValue("4") is not byte[] bytes) continue;
            found = true;
            if (Mended(bytes, was) is not { } good) continue;
            values.SetValue("4", good, Microsoft.Win32.RegistryValueKind.Binary);
            Diag.Log("laptop sound: a program was closed while it played on the phone, it has its volume back");
        }
        return found;
    }

    /// <summary>The channels' volumes as Windows writes them down: 24 bytes of its own, then a fraction for each. Null: not one Nyx turned down.</summary>
    internal static byte[]? Mended(byte[] saved, float[] was)
    {
        const int head = 24;
        if (was.Length == 0 || saved.Length != head + 4 * was.Length) return null;
        var now = MemoryMarshal.Cast<byte, float>(saved.AsSpan(head)).ToArray();
        if (!IsLowered(now, was)) return null;
        var good = (byte[])saved.Clone();
        was.CopyTo(MemoryMarshal.Cast<byte, float>(good.AsSpan(head)));
        return good;
    }

    public const string GuardArg = "--sound-guard";

    /// <summary>A second, hidden Nyx that does just that, at once, if this one is ended halfway.</summary>
    static System.Diagnostics.Process? StartGuard()
    {
        if (!Ours || Environment.ProcessPath is not { } exe) return null;
        try { return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, GuardArg + " " + Environment.ProcessId) { UseShellExecute = false, CreateNoWindow = true }); }
        catch (Exception ex) { Diag.Log("laptop sound: no guard: " + ex.Message); return null; }
    }

    public static async Task GuardAsync(string pid)
    {
        if (!int.TryParse(pid, out int id)) return;
        try
        {
            using var main = System.Diagnostics.Process.GetProcessById(id);
            await main.WaitForExitAsync();
        }
        catch (ArgumentException) { } // gone already
        RestoreAll();
    }

    public void Stop()
    {
        _asked = true;
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        try { _tcp?.Close(); } catch { } // unblocks a write the phone stopped reading
    }

    /// <summary>For when Nyx quits: every program has its volume back when this returns.</summary>
    public void StopAndWait()
    {
        Stop();
        try { _pump.Wait(6000); } catch (AggregateException) { }
    }

    public void Dispose() => Stop();
}
