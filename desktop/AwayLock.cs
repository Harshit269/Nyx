using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PhoneBridge;

/// <summary>
/// Locks the laptop when you walk off with your phone: the link has been gone for a while
/// and nobody is using it: no keyboard or mouse, nothing playing, nothing full screen. A notice
/// comes first, and touching anything keeps it unlocked. It only ever locks; unlocking stays
/// with Windows. Off unless switched on in Settings.
/// </summary>
public sealed class AwayLock
{
    public static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan IdleFor = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan WarnFor = TimeSpan.FromSeconds(15);

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    DateTime? _lostAt;
    DateTime _busyAt;       // something was last playing or full screen
    DateTime? _warnedAt;
    string? _why;

    public bool Enabled { get; set; }
    public event Action? Locked;
    /// <summary>About to lock: say so, so anyone still there can stop it.</summary>
    public event Action? Warning;

    public AwayLock()
    {
        _timer.Tick += (_, _) => Check();
        // a sleeping laptop drops the link too; waking it must not lock it straight away
        SystemEvents.PowerModeChanged += (_, e) =>
        {
            if (e.Mode == PowerModes.Suspend) Cancel();
        };
    }

    /// <summary>The phone dropped off without you pressing Disconnect.</summary>
    public void PhoneLost()
    {
        if (!Enabled || _lostAt != null) return;
        _lostAt = DateTime.UtcNow;
        _busyAt = default;
        _warnedAt = null;
        _why = null;
        MediaWatcher.Prepare();
        _timer.Start();
    }

    /// <summary>Linked again, or you disconnected on purpose: nothing to do.</summary>
    public void Cancel()
    {
        _lostAt = null;
        _warnedAt = null;
        _timer.Stop();
    }

    /// <summary>Whether to lock now: phone gone long enough and the laptop left alone.</summary>
    public static bool ShouldLock(TimeSpan gone, TimeSpan idle) => gone >= GoneFor && idle >= IdleFor;

    void Check()
    {
        if (!Enabled || _lostAt == null) { Cancel(); return; }
        var now = DateTime.UtcNow;
        var why = MediaWatcher.InUse();
        if (why != null)
        {
            _busyAt = now;
            if (why != _why) Diag.Log("awaylock: waiting, " + why);
        }
        _why = why;

        var idle = Idle();
        if (_warnedAt is { } warned)
        {
            if (StillThere(now - warned, idle, why != null))
            {
                Diag.Log("awaylock: someone's here, not locking");
                if (why == null) _timer.Stop(); // you touched it: no more notices for this departure
                _warnedAt = null;
                return;
            }
            if (now - warned < WarnFor) return;
            _timer.Stop(); // once per departure: no locking again the moment you sign back in
            Lock();
            return;
        }
        if (!ShouldLock(now - _lostAt.Value, Quietest(idle, now - _busyAt))) return;
        _warnedAt = now;
        Warning?.Invoke();
    }

    /// <summary>Left alone since the last touch or the last thing that was playing, whichever is later.</summary>
    public static TimeSpan Quietest(TimeSpan idle, TimeSpan sincePlaying) => idle < sincePlaying ? idle : sincePlaying;

    /// <summary>Touched since the notice, or something started playing.</summary>
    public static bool StillThere(TimeSpan sinceWarning, TimeSpan idle, bool playing) => playing || idle < sinceWarning;

    void Lock()
    {
        if (LockWorkStation()) Locked?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }

    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);
    [DllImport("user32.dll")] static extern bool LockWorkStation();

    static TimeSpan Idle()
    {
        var i = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref i)) return TimeSpan.Zero; // unsure: assume someone's there
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - i.dwTime));
    }
}
