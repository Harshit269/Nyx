using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>This laptop's volume, brightness, battery, processor and memory, for the phone's Home. Any thread but the window's.</summary>
public sealed class LaptopState
{
    // ------------------------------------------------------------------ sound and screen

    public static (int Volume, bool Muted)? Volume()
    {
        try { using var d = LaptopSound.Device.Default(); return d == null ? null : ((int)Math.Round(d.Volume * 100), d.Muted); }
        catch { return null; }
    }

    public static void SetVolume(int percent)
    {
        try
        {
            using var d = LaptopSound.Device.Default();
            if (d == null) return;
            d.Volume = Math.Clamp(percent, 0, 100) / 100f;
            if (percent > 0 && d.Muted) d.Muted = false;
        }
        catch (Exception ex) { Diag.Log("volume: " + ex.GetType().Name); }
    }

    public static void SetMuted(bool on)
    {
        try { using var d = LaptopSound.Device.Default(); if (d != null) d.Muted = on; }
        catch (Exception ex) { Diag.Log("volume: " + ex.GetType().Name); }
    }

    static object? Com(object on, string what, System.Reflection.BindingFlags how, params object[] args) =>
        on.GetType().InvokeMember(what, how, null, on, args);

    /// <summary>Windows' settings for the panel. Everything is handed back, or the next look fails.</summary>
    static void Panel(string what, Action<object> use)
    {
        const System.Reflection.BindingFlags call = System.Reflection.BindingFlags.InvokeMethod, get = System.Reflection.BindingFlags.GetProperty;
        object? loc = null, svc = null, set = null;
        try
        {
            loc = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator")!)!;
            svc = Com(loc, "ConnectServer", call, ".", @"root\wmi");
            set = Com(svc!, "InstancesOf", call, what);
            foreach (object o in (System.Collections.IEnumerable)set!)
                try { if (Com(o, "Active", get) is true) use(o); }
                finally { Marshal.FinalReleaseComObject(o); }
        }
        finally { foreach (var x in new[] { set, svc, loc }) if (x != null) Marshal.FinalReleaseComObject(x); }
    }

    /// <summary>The laptop's own panel, or null (an external monitor sets its own).</summary>
    public static int? Brightness()
    {
        int? now = null;
        try { Panel("WmiMonitorBrightness", o => now ??= Convert.ToInt32(Com(o, "CurrentBrightness", System.Reflection.BindingFlags.GetProperty))); }
        catch { }
        return now;
    }

    public static void SetBrightness(int percent)
    {
        try { Panel("WmiMonitorBrightnessMethods", o => Com(o, "WmiSetBrightness", System.Reflection.BindingFlags.InvokeMethod, 0, Math.Clamp(percent, 0, 100))); }
        catch (Exception ex) { Diag.Log("brightness: " + (ex.InnerException ?? ex).GetType().Name); }
    }

    // ------------------------------------------------------------------ what it's doing

    ulong _idle, _total;
    Dictionary<int, TimeSpan> _used = new();
    DateTime _usedAt;

    /// <param name="stats">Processor, memory and the busiest apps too (they cost a little to find).</param>
    /// <param name="levels">The volume and brightness too (brightness asks WMI, which is slow).</param>
    public JsonObject Read(bool stats, bool control, bool levels = true)
    {
        var o = new JsonObject { ["t"] = "pc_state", ["control"] = control };
        if (levels && Volume() is { } v) { o["vol"] = v.Volume; o["muted"] = v.Muted; }
        if (levels && Brightness() is { } b) o["bright"] = b;
        var p = System.Windows.Forms.SystemInformation.PowerStatus;
        if ((p.BatteryChargeStatus & System.Windows.Forms.BatteryChargeStatus.NoSystemBattery) == 0 && p.BatteryLifePercent is >= 0 and <= 1)
        {
            o["battery"] = (int)Math.Round(p.BatteryLifePercent * 100);
            o["charging"] = p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
        }
        o["files"] = LaptopFiles.On;
        if (!stats) return o;

        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            ulong total = kernel + user; // kernel time includes idle time
            if (_total > 0 && total > _total && idle >= _idle) o["cpu"] = Busy(idle - _idle, total - _total);
            (_idle, _total) = (idle, total);
        }
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (GlobalMemoryStatusEx(ref m))
        {
            o["mem"] = (int)m.dwMemoryLoad;
            o["memUsed"] = Math.Round((m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0, 1);
            o["memTotal"] = Math.Round(m.ullTotalPhys / 1073741824.0, 1);
        }
        o["top"] = Top();
        return o;
    }

    internal static int Busy(ulong idle, ulong total) =>
        total == 0 ? 0 : (int)Math.Clamp(Math.Round(100.0 * (total - Math.Min(idle, total)) / total), 0, 100);

    /// <summary>The three apps using the processor most since the last look: [{n, cpu}].</summary>
    JsonArray Top()
    {
        var now = DateTime.UtcNow;
        double wall = (now - _usedAt).TotalMilliseconds * Environment.ProcessorCount;
        bool first = _usedAt == default || now - _usedAt > TimeSpan.FromMinutes(1);
        var used = new Dictionary<int, TimeSpan>();
        var by = new Dictionary<string, double>();
        foreach (var p in Process.GetProcesses())
            using (p)
                try
                {
                    if (p.Id == 0) continue;
                    var t = p.TotalProcessorTime;
                    used[p.Id] = t;
                    if (_used.TryGetValue(p.Id, out var was) && t > was) by[p.ProcessName] = by.GetValueOrDefault(p.ProcessName) + (t - was).TotalMilliseconds;
                }
                catch { } // a process Windows keeps to itself
        _used = used;
        _usedAt = now;
        var list = new JsonArray();
        if (!first && wall > 0)
            foreach (var (name, ms) in by.OrderByDescending(x => x.Value).Take(3))
                if (ms / wall >= 0.005) list.Add(new JsonObject { ["n"] = name.Length > 40 ? name[..40] : name, ["cpu"] = (int)Math.Round(100 * ms / wall) });
        return list;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
}

/// <summary>"Find laptop" from the phone: rings out loud, also when muted, and puts the sound back after.</summary>
public sealed class LaptopRing
{
    public const int Seconds = 30;
    System.Media.SoundPlayer? _player;
    (int Volume, bool Muted)? _before;
    CancellationTokenSource? _stop;
    readonly object _gate = new();

    public event Action? Ended;

    public void Start()
    {
        lock (_gate)
        {
            if (_player != null) return;
            _before = LaptopState.Volume();
            LaptopState.SetVolume(90);
            var player = new System.Media.SoundPlayer(new MemoryStream(Wav()));
            try { player.PlayLooping(); }
            catch { player.Dispose(); if (_before is { } b) { LaptopState.SetVolume(b.Volume); LaptopState.SetMuted(b.Muted); } throw; }
            _player = player;
            var stop = _stop = new CancellationTokenSource();
            _ = Task.Delay(Seconds * 1000, stop.Token).ContinueWith(t => { if (!t.IsCanceled) Stop(); }, TaskScheduler.Default);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (_player == null) return;
            _stop?.Cancel();
            _player.Stop();
            _player.Dispose();
            _player = null;
            if (_before is { } b) { LaptopState.SetVolume(b.Volume); LaptopState.SetMuted(b.Muted); }
        }
        Ended?.Invoke();
    }

    /// <summary>Three rising notes and a rest, as a small sound file.</summary>
    internal static byte[] Wav()
    {
        const int rate = 22050;
        var notes = new (double Hz, double S)[] { (880, .16), (1175, .16), (1568, .22), (0, .36) };
        var pcm = new MemoryStream();
        foreach (var (hz, s) in notes)
        {
            int n = (int)(rate * s);
            for (int i = 0; i < n; i++)
            {
                double edge = Math.Min(1, Math.Min(i, n - i) / (rate * .01)); // no clicks
                short v = hz == 0 ? (short)0 : (short)(Math.Sin(2 * Math.PI * hz * i / rate) * 26000 * edge);
                pcm.WriteByte((byte)v);
                pcm.WriteByte((byte)(v >> 8));
            }
        }
        var data = pcm.ToArray();
        var o = new MemoryStream();
        var w = new BinaryWriter(o);
        w.Write("RIFF"u8); w.Write(36 + data.Length); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(data.Length); w.Write(data);
        return o.ToArray();
    }
}
