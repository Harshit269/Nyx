using System.Text.Json.Nodes;

namespace PhoneBridge;

public enum PadKind { Xbox, Ps4 }

/// <summary>Everything held on the controller at one moment, in Xbox terms. Sticks: up and right are positive.</summary>
public readonly record struct PadState(int Buttons, byte Lt, byte Rt, short Lx, short Ly, short Rx, short Ry)
{
    public const int Up = 1, Down = 2, Left = 4, Right = 8, Start = 0x10, Back = 0x20, L3 = 0x40, R3 = 0x80,
        Lb = 0x100, Rb = 0x200, Guide = 0x400, Touch = 0x800, A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

    public static PadState From(JsonObject m) => new(
        RemoteInput.Int(m, "b") & 0xFFFF, (byte)Math.Clamp(RemoteInput.Int(m, "lt"), 0, 255), (byte)Math.Clamp(RemoteInput.Int(m, "rt"), 0, 255),
        Axis(m, "lx"), Axis(m, "ly"), Axis(m, "rx"), Axis(m, "ry"));

    static short Axis(JsonObject m, string k) => (short)RemoteInput.Amount(m, k, 32767);

    /// <summary>XUSB_REPORT.</summary>
    public byte[] Xbox()
    {
        var b = new byte[12];
        BitConverter.TryWriteBytes(b.AsSpan(0), (ushort)(Buttons & ~Touch));
        b[2] = Lt; b[3] = Rt;
        BitConverter.TryWriteBytes(b.AsSpan(4), Lx); BitConverter.TryWriteBytes(b.AsSpan(6), Ly);
        BitConverter.TryWriteBytes(b.AsSpan(8), Rx); BitConverter.TryWriteBytes(b.AsSpan(10), Ry);
        return b;
    }

    /// <summary>DS4_REPORT (9 bytes and one of padding).</summary>
    public byte[] Ps4()
    {
        int s = Buttons;
        bool On(int bit) => (s & bit) != 0;
        int x = (On(Right) ? 1 : 0) - (On(Left) ? 1 : 0), y = (On(Down) ? 1 : 0) - (On(Up) ? 1 : 0);
        int v = (x, y) switch { (0, -1) => 0, (1, -1) => 1, (1, 0) => 2, (1, 1) => 3, (0, 1) => 4, (-1, 1) => 5, (-1, 0) => 6, (-1, -1) => 7, _ => 8 };
        void Put(int bit, int to) { if (On(bit)) v |= to; }
        Put(X, 0x10); Put(A, 0x20); Put(B, 0x40); Put(Y, 0x80);
        Put(Lb, 0x100); Put(Rb, 0x200); Put(Back, 0x1000); Put(Start, 0x2000); Put(L3, 0x4000); Put(R3, 0x8000);
        if (Lt > 30) v |= 0x400;
        if (Rt > 30) v |= 0x800;
        var r = new byte[10];
        r[0] = Byte(Lx); r[1] = Byte(-Ly); r[2] = Byte(Rx); r[3] = Byte(-Ry); // a PS4 pad's up is 0
        BitConverter.TryWriteBytes(r.AsSpan(4), (ushort)v);
        r[6] = (byte)((On(Guide) ? 1 : 0) | (On(Touch) ? 2 : 0));
        r[7] = Lt; r[8] = Rt;
        return r;
    }

    static byte Byte(int v) => (byte)Math.Clamp((int)Math.Round(128 + v / 32767.0 * 127.5), 0, 255);
}

/// <summary>Where the pad is plugged in; tests use a made-up one.</summary>
public interface IPadPort : IDisposable
{
    /// <summary>Null when plugged in, else why not: "driver" (not installed) or "failed".</summary>
    string? Plug(PadKind kind, Action<byte, byte> rumble);
    bool Submit(PadState s);
    void Unplug();
}

/// <summary>
/// The phone as a game controller: a virtual pad is plugged in while the phone's Controller screen
/// is open and out again when it closes or the link goes. On a thread of its own. If the phone goes
/// quiet with a stick held, the stick is let go.
/// </summary>
public sealed class PhonePad : IDisposable
{
    readonly Func<IPadPort> _make;
    readonly Action<JsonObject> _tell;
    readonly object _gate = new();
    readonly Queue<JsonObject> _queue = new();
    readonly AutoResetEvent _wake = new(false);
    readonly int _quietMs;
    Thread? _thread;
    bool _out, _stop;

    /// <param name="tell">Sends a message to the phone.</param>
    public PhonePad(Func<IPadPort> make, Action<JsonObject> tell, int quietMs = 1000)
    {
        (_make, _tell, _quietMs) = (make, tell, quietMs);
    }

    public static bool Is(string? t) => t is "pad" or "pad_on" or "pad_off";

    public void Add(JsonObject m)
    {
        lock (_gate)
        {
            if (_stop) return;
            if (_thread == null)
            {
                if (m["t"]?.ToString() != "pad_on") return; // nobody plays: no thread
                _thread = new Thread(Run) { IsBackground = true, Name = "nyx-pad", Priority = ThreadPriority.AboveNormal };
                _thread.Start();
            }
            if (_queue.Count > 100)
            {
                // each one says everything that's held, so older ones can go; plugging in and out can't
                var keep = _queue.Where(q => q["t"]?.ToString() != "pad").TakeLast(20).ToList();
                _queue.Clear();
                foreach (var q in keep) _queue.Enqueue(q);
            }
            _queue.Enqueue(m);
        }
        _wake.Set();
    }

    /// <summary>The phone is gone, or not allowed any more: the pad comes out, with everything on it.</summary>
    public void Release()
    {
        lock (_gate) { _queue.Clear(); _out = true; }
        _wake.Set();
    }

    public void Dispose()
    {
        Thread? t;
        lock (_gate) { _queue.Clear(); _out = _stop = true; t = _thread; }
        _wake.Set();
        if (t != null && t != Thread.CurrentThread) t.Join(1500);
    }

    void Run()
    {
        IPadPort? port = null;
        PadKind kind = PadKind.Xbox;
        PadState held = default;
        bool told = false; // that nothing is plugged in
        void Away() { try { port?.Unplug(); port?.Dispose(); } catch (Exception ex) { Diag.Log("pad: " + ex.Message); } port = null; held = default; }
        while (true)
        {
            bool woke = _wake.WaitOne(port != null && held != default ? _quietMs : Timeout.Infinite);
            if (!woke) { held = default; try { port?.Submit(held); } catch { } continue; }
            while (true)
            {
                JsonObject? m = null;
                bool away, stop;
                lock (_gate) { (away, stop) = (_out, _stop); _out = false; if (!away) _queue.TryDequeue(out m); }
                if (away || stop) { Away(); if (stop) return; continue; }
                if (m == null) break;
                try
                {
                    switch (m["t"]?.ToString())
                    {
                        case "pad_on":
                            told = false;
                            var want = m["kind"]?.ToString() == "ps4" ? PadKind.Ps4 : PadKind.Xbox;
                            string? why = null;
                            if (port == null || want != kind)
                            {
                                Away();
                                kind = want;
                                port = _make();
                                why = port.Plug(kind, (l, s) => _tell(new JsonObject { ["t"] = "pad_rumble", ["l"] = (int)l, ["s"] = (int)s }));
                                if (why != null) Away();
                                Diag.Log("pad: " + (why == null ? $"plugged in ({kind})" : "not plugged in, " + why));
                            }
                            var say = new JsonObject { ["t"] = "pad_state", ["on"] = why == null, ["kind"] = kind == PadKind.Ps4 ? "ps4" : "xbox" };
                            if (why != null) say["why"] = why;
                            _tell(say);
                            break;
                        case "pad_off": Away(); break;
                        case "pad":
                            if (port == null)
                            {
                                // it came out here (a new link, control off and on) and the phone doesn't know
                                if (!told) _tell(new JsonObject { ["t"] = "pad_state", ["on"] = false, ["why"] = "gone" });
                                told = true;
                                break;
                            }
                            held = PadState.From(m);
                            if (port.Submit(held)) break;
                            Away();
                            _tell(new JsonObject { ["t"] = "pad_state", ["on"] = false, ["why"] = "failed" });
                            break;
                    }
                }
                catch (Exception ex) { Diag.Log("pad: " + ex.Message); }
            }
        }
    }
}
