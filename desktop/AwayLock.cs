using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32;

namespace PhoneBridge;

/// <summary>
/// Locks the laptop when you walk off with your phone: the link has been gone for a while
/// and nobody has touched the keyboard or mouse. It only ever locks; unlocking stays with
/// Windows. Off unless switched on in Settings.
/// </summary>
public sealed class AwayLock
{
    public static readonly TimeSpan GoneFor = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan IdleFor = TimeSpan.FromSeconds(30);

    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    DateTime? _lostAt;
    bool _lockedThisTime;

    public bool Enabled { get; set; }
    public event Action? Locked;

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
        _lockedThisTime = false;
        _timer.Start();
    }

    /// <summary>Linked again, or you disconnected on purpose: nothing to do.</summary>
    public void Cancel()
    {
        _lostAt = null;
        _timer.Stop();
    }

    /// <summary>Whether to lock now: phone gone long enough and the laptop left alone.</summary>
    public static bool ShouldLock(TimeSpan gone, TimeSpan idle) => gone >= GoneFor && idle >= IdleFor;

    void Check()
    {
        if (!Enabled || _lostAt == null) { Cancel(); return; }
        if (_lockedThisTime) return;
        if (!ShouldLock(DateTime.UtcNow - _lostAt.Value, Idle())) return;
        _lockedThisTime = true; // once per departure: no locking again the moment you sign back in
        _timer.Stop();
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
