namespace PhoneBridge;

/// <summary>
/// How loud each part of the sound is right now (low notes to high), for the lyrics' visualizer.
/// It listens to what this laptop's speakers or headphones play: the phone's sound when Nyx plays
/// it here, or the laptop's own. Only levels are kept, a moment at a time; nothing is recorded,
/// saved or sent. It runs only while someone is watching (see <see cref="Watch"/>).
/// </summary>
public static class SoundBands
{
    public const int Count = 48;
    const int N = 2048, Rate = 48000;

    static readonly object Gate = new();
    static readonly float[] Shared = new float[Count];
    static readonly float[] SharedDb = Enumerable.Repeat(Silent, Count).ToArray();

    /// <summary>What <see cref="ReadDb"/> gives while nothing plays.</summary>
    public const float Silent = -120f;
    static int _watchers;
    static CancellationTokenSource? _stop;
    static long _heardAt = long.MinValue / 2;

    /// <summary>True while there has been real sound in the last moment; false while it's quiet
    /// here (the music plays on the phone's own speaker) or Windows won't share it.</summary>
    public static bool Live => Environment.TickCount64 - Interlocked.Read(ref _heardAt) < 700;

    /// <summary>Starts listening; dispose the result to stop. Several can watch at once.</summary>
    public static IDisposable Watch()
    {
        lock (Gate)
        {
            if (_watchers++ == 0)
            {
                var stop = _stop = new CancellationTokenSource();
                var t = new Thread(() => Run(stop.Token)) { IsBackground = true, Name = "Nyx sound levels", Priority = ThreadPriority.BelowNormal };
                t.Start();
            }
        }
        return new Watcher();
    }

    sealed class Watcher : IDisposable
    {
        int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (Gate)
                if (--_watchers == 0) { _stop?.Cancel(); _stop = null; Array.Clear(Shared); Array.Fill(SharedDb, Silent); }
        }
    }

    /// <summary>The latest levels, 0 to 1, into <paramref name="into"/> (at least <see cref="Count"/> long).</summary>
    public static void Read(float[] into)
    {
        lock (Gate) Array.Copy(Shared, into, Count);
    }

    /// <summary>
    /// The same bands as plain loudness in dB, not smoothed or capped (the 0-to-1 levels fill up on
    /// loud music): for the island, which measures them against how loud the song has been lately.
    /// </summary>
    public static void ReadDb(float[] into)
    {
        lock (Gate) Array.Copy(SharedDb, into, Count);
    }

    /// <summary>One way of listening: the last moment of sound it heard.</summary>
    sealed class Ear(LaptopSound.Capture cap) : IDisposable
    {
        public readonly float[] Ring = new float[N];
        public int At;
        public bool Fresh;
        public long LoudAt = long.MinValue / 2;

        public void Listen()
        {
            Fresh = false;
            foreach (var part in cap.Read())
                for (int i = 0; i + 3 < part.Length; i += 4)
                {
                    float s = (short)(part[i] | part[i + 1] << 8) + (short)(part[i + 2] | part[i + 3] << 8);
                    s /= 65536f;
                    Ring[At] = s;
                    At = (At + 1) % N;
                    Fresh = true;
                    if (s > 0.0006f || s < -0.0006f) LoudAt = Environment.TickCount64;
                }
        }

        public void Dispose() => cap.Dispose();
    }

    static void Run(CancellationToken stop)
    {
        int fails = 0;
        var re = new float[N];
        var im = new float[N];
        var window = new float[N];
        for (int i = 0; i < N; i++) window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * i / (N - 1));
        var edges = Edges();
        var level = new float[Count];
        var dbs = new float[Count];
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var dev = LaptopSound.Device.Default();
                if (dev == null) { stop.WaitHandle.WaitOne(1500); continue; }
                using var speakers = new Ear(dev.Loopback());
                // Some headset drivers hide their sound from the speakers' capture, and music can be sent to
                // another output: so also everything the other apps play, before it reaches any speaker.
                // (That one leaves Nyx's own sound out, the phone's music played here: hence both.)
                using var apps = LaptopSound.AllBut(Environment.ProcessId) is { } c ? new Ear(c) : null;
                fails = 0;
                long checkedAt = Environment.TickCount64;
                while (!stop.IsCancellationRequested)
                {
                    speakers.Listen();
                    apps?.Listen();
                    // the speakers while they're heard, else the apps
                    var ear = apps != null && Environment.TickCount64 - speakers.LoudAt > 400 && apps.LoudAt > speakers.LoudAt ? apps : speakers;
                    if (Environment.TickCount64 - ear.LoudAt < 60) Interlocked.Exchange(ref _heardAt, Environment.TickCount64);
                    var ring = ear.Ring;
                    int at = ear.At;
                    if (!ear.Fresh)
                    {
                        // Windows sends nothing while all is quiet: let the levels fall, and skip the sums once they have
                        float most = 0;
                        for (int b = 0; b < Count; b++) { level[b] *= 0.84f; most = Math.Max(most, level[b]); }
                        if (most > 0.001f) lock (Gate) if (!stop.IsCancellationRequested) { Array.Copy(level, Shared, Count); if (!Live) Array.Fill(SharedDb, Silent); }
                        stop.WaitHandle.WaitOne(most > 0.001f ? 16 : 45);
                        if (Environment.TickCount64 - checkedAt > 1500)
                        {
                            checkedAt = Environment.TickCount64;
                            using var now = LaptopSound.Device.Default();
                            if (now?.Id != dev.Id) break; // headphones plugged in while it was quiet
                        }
                        continue;
                    }
                    for (int i = 0; i < N; i++) { re[i] = ring[(at + i) % N] * window[i]; im[i] = 0; }
                    Fft(re, im);
                    for (int b = 0; b < Count; b++)
                    {
                        float sum = 0;
                        int lo = edges[b], hi = Math.Max(edges[b] + 1, edges[b + 1]);
                        for (int k = lo; k < hi; k++) sum += re[k] * re[k] + im[k] * im[k];
                        float db = 10 * MathF.Log10(sum / (hi - lo) + 1e-12f);
                        dbs[b] = db + b * 0.32f; // with the same tilt
                        // a gentle tilt: high notes carry less energy but matter as much to the eye
                        // (a full-scale tone measures +54 dB here: this runs from 80 dB under that to 25 under it)
                        float v = Math.Clamp((db + 26 + b * 0.32f) / 55f, 0, 1);
                        level[b] = v > level[b] ? level[b] + (v - level[b]) * 0.65f : level[b] + (v - level[b]) * 0.16f;
                    }
                    lock (Gate) if (!stop.IsCancellationRequested) { Array.Copy(level, Shared, Count); Array.Copy(dbs, SharedDb, Count); }
                    stop.WaitHandle.WaitOne(16);
                    if (Environment.TickCount64 - checkedAt > 1500)
                    {
                        checkedAt = Environment.TickCount64;
                        using var cur = LaptopSound.Device.Default();
                        if (cur?.Id != dev.Id) break; // headphones plugged in: listen there
                    }
                }
            }
            catch (Exception ex)
            {
                // the output went away, or Windows won't share it: try again calmly, then give up for this session
                if (++fails == 1) Diag.Log("sound levels: " + ex.GetType().Name);
                if (fails > 8) return;
                stop.WaitHandle.WaitOne(1000 * fails);
            }
        }
    }

    /// <summary>Where each band starts, in FFT bins, spaced like the ear hears (about 40 Hz to 14 kHz).</summary>
    internal static int[] Edges()
    {
        var e = new int[Count + 1];
        double lo = Math.Log(40), hi = Math.Log(14000);
        for (int b = 0; b <= Count; b++)
        {
            double hz = Math.Exp(lo + (hi - lo) * b / Count);
            e[b] = Math.Clamp((int)Math.Round(hz * N / Rate), 1, N / 2 - 1);
            if (b > 0 && e[b] <= e[b - 1]) e[b] = Math.Min(N / 2 - 1, e[b - 1] + 1);
        }
        return e;
    }

    /// <summary>In-place radix-2 FFT.</summary>
    internal static void Fft(float[] re, float[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            float wr = (float)Math.Cos(ang), wi = (float)Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                float cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    int a = i + k, b = a + len / 2;
                    float tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr; im[b] = im[a] - ti;
                    re[a] += tr; im[a] += ti;
                    float ncr = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr; cr = ncr;
                }
            }
        }
    }
}
