using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// Plays what the phone's Mousepad sends on a thread of its own, so a busy window never holds the
/// pointer up. Moves are spread over the few milliseconds until the next is due: packets that
/// arrive late or together don't make the pointer jump. It never guesses ahead, loses nothing,
/// and a click or key waits until the pointer has arrived.
/// </summary>
public sealed class PointerPump : IDisposable
{
    const int TickMs = 4;
    /// <summary>The most pointer travel ever waiting; anything past it is not a finger.</summary>
    public const int MaxBehind = 6000;

    readonly Action<int, int> _move;
    readonly Action<JsonObject> _other;
    readonly Action _release;
    readonly object _gate = new();
    readonly Queue<JsonObject> _queue = new();
    readonly Thread _thread;
    readonly AutoResetEvent _wake = new(false);
    bool _letGo, _stop;

    public PointerPump(Action<int, int> move, Action<JsonObject> other, Action release)
    {
        (_move, _other, _release) = (move, other, release);
        _thread = new Thread(Run) { IsBackground = true, Name = "nyx-pointer", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Add(JsonObject m)
    {
        lock (_gate)
        {
            if (_stop || _queue.Count > 5000) return;
            _queue.Enqueue(m);
            if (m["t"]?.ToString() == "mouse") Arrived();
        }
        _wake.Set();
    }

    /// <summary>The phone is gone, or not allowed any more: forget what's waiting and let go of every button.</summary>
    public void Release()
    {
        lock (_gate) { _queue.Clear(); _letGo = true; }
        _wake.Set();
    }

    public void Dispose()
    {
        lock (_gate) { _queue.Clear(); _letGo = true; _stop = true; }
        _wake.Set();
        if (Thread.CurrentThread != _thread) _thread.Join(500); // a button held is let go of before Nyx ends
    }

    // ------------------------------------------------------------------ how it's arriving

    long _last;
    /// <summary>The usual time between moves, in ms.</summary>
    double _usual = 9;
    readonly List<double> _gaps = new();

    void Arrived()
    {
        long now = Stopwatch.GetTimestamp();
        double gap = _last == 0 ? 1000 : (now - _last) * 1000.0 / Stopwatch.Frequency;
        _last = now;
        if (gap > 120) return; // the finger rested
        if (gap > 2) _usual += (Math.Min(gap, 40) - _usual) * 0.1;
        if (_gaps.Count < 20_000) _gaps.Add(gap);
    }

    /// <summary>A line for the log about the last while of moving; null when there's too little to say.</summary>
    string? Report()
    {
        lock (_gate)
        {
            if (_gaps.Count < 200) { if (_gaps.Count > 0 && _last != 0) _gaps.Clear(); return null; }
            _gaps.Sort();
            double avg = _gaps.Average();
            string s = $"mousepad: {_gaps.Count} moves, {1000 / avg:0} a second, gap 95% under {_gaps[(int)(_gaps.Count * 0.95)]:0} ms, longest {_gaps[^1]:0} ms";
            _gaps.Clear();
            return s;
        }
    }

    // ------------------------------------------------------------------ the thread

    /// <summary>
    /// How much of what's left to go in one tick: all but a little of it by the time the next
    /// move is due, so the pointer keeps moving between them. The rest always follows.
    /// </summary>
    public static double Share(double usualMs) => 1 - Math.Exp(-TickMs / Math.Clamp(usualMs * 0.6, 2, 10));

    public static int Step(int left, double share)
    {
        if (Math.Abs(left) <= 1) return left;
        int s = (int)Math.Round(left * share, MidpointRounding.AwayFromZero);
        return s == 0 ? Math.Sign(left) : s;
    }

    void Run()
    {
        using var clock = new Ticker();
        int x = 0, y = 0;
        bool quiet = true;
        while (true)
        {
            if (x == 0 && y == 0)
            {
                // nothing to do: sleep, and once after a while of quiet, say how it went
                if (!_wake.WaitOne(quiet ? Timeout.Infinite : 5000))
                {
                    quiet = true;
                    if (Report() is { } s) Diag.Log(s);
                    continue;
                }
                quiet = false;
            }
            while (true)
            {
                JsonObject? m = null;
                bool letGo, stop;
                lock (_gate)
                {
                    (letGo, stop) = (_letGo, _stop);
                    _letGo = false;
                    if (!letGo) _queue.TryDequeue(out m);
                }
                if (letGo)
                {
                    x = y = 0;
                    try { _release(); } catch (Exception ex) { Diag.Log("mousepad release: " + ex.Message); }
                    if (stop) return;
                    continue;
                }
                if (stop) return;
                if (m == null) break;
                try
                {
                    if (m["t"]?.ToString() == "mouse")
                    {
                        x = Math.Clamp(x + RemoteInput.Amount(m, "dx", RemoteInput.MaxMove), -MaxBehind, MaxBehind);
                        y = Math.Clamp(y + RemoteInput.Amount(m, "dy", RemoteInput.MaxMove), -MaxBehind, MaxBehind);
                    }
                    else
                    {
                        // a click lands where the finger had put the pointer
                        if (x != 0 || y != 0) { _move(x, y); x = y = 0; }
                        _other(m);
                    }
                }
                catch (Exception ex) { Diag.Log("mousepad: " + ex.Message); }
            }
            if (x == 0 && y == 0) continue;
            double share;
            lock (_gate) share = Share(_usual);
            int sx = Step(x, share), sy = Step(y, share);
            x -= sx; y -= sy;
            try { _move(sx, sy); } catch (Exception ex) { Diag.Log("mousepad: " + ex.Message); }
            if (x != 0 || y != 0) clock.Wait(TickMs, _wake);
        }
    }

    /// <summary>Waits a few ms exactly; Windows' ordinary sleep is 15 ms at its finest.</summary>
    sealed class Ticker : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWaitableTimerExW(IntPtr sec, string? name, uint flags, uint access);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetWaitableTimer(IntPtr h, in long due, int period, IntPtr fn, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        // high resolution (Windows 10 1803 on); older: an ordinary timer, coarser
        IntPtr _h = CreateWaitableTimerExW(IntPtr.Zero, null, 2, 0x1F0003);

        public Ticker() { if (_h == IntPtr.Zero) _h = CreateWaitableTimerExW(IntPtr.Zero, null, 0, 0x1F0003); }

        public void Wait(int ms, AutoResetEvent wake)
        {
            if (_h != IntPtr.Zero && SetWaitableTimer(_h, -ms * 10_000L, 0, IntPtr.Zero, IntPtr.Zero, false)) WaitForSingleObject(_h, 50);
            else wake.WaitOne(ms);
        }

        public void Dispose() { if (_h != IntPtr.Zero) CloseHandle(_h); _h = IntPtr.Zero; }
    }
}
