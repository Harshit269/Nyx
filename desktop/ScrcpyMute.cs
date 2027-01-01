using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// The speaker button with the volume bar (<see cref="SoundPill"/>), pinned to the top-right corner
/// of the scrcpy mirror window, which has none of its own. It sets only scrcpy's sound on this
/// laptop, through Windows' per-app volume (the same switch as the volume mixer), follows the
/// window and goes with it.
/// </summary>
public sealed class ScrcpyMute : Window
{
    static ScrcpyMute? _current;

    readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly SoundPill _pill = new("Click to mute the phone's sound on the laptop", "Muted on the laptop. Click to hear the phone here") { VerticalAlignment = VerticalAlignment.Center };
    readonly IntPtr _target;

    /// <summary>Waits (up to 15 s) for the mirror window to appear, then pins the controls to it.</summary>
    public static async void Attach()
    {
        for (int i = 0; i < 30; i++)
        {
            var hwnd = MirrorWindow();
            if (hwnd != IntPtr.Zero)
            {
                if (_current?._target == hwnd) return;
                _current?.Close();
                _current = new ScrcpyMute(hwnd);
                _current.Show();
                return;
            }
            await Task.Delay(500);
        }
    }

    static IntPtr MirrorWindow()
    {
        foreach (var p in Process.GetProcessesByName("scrcpy"))
            using (p)
            {
                p.Refresh();
                if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
            }
        return IntPtr.Zero;
    }

    ScrcpyMute(IntPtr target)
    {
        _target = target;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // see-through pixels let clicks reach the mirror underneath
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = SoundPill.Open + 4;
        Height = SoundPill.Round + 4;
        UseLayoutRounding = true;
        Content = new Grid { Children = { _pill }, Margin = new Thickness(2) };
        _pill.Changed += () => { if (!Apply()) _pill.Say("No mirror sound yet. Play something on the phone, then try again."); };

        // the mirror's sound session only exists once sound flows: keep trying to apply the saved level
        _retry.Tick += (_, _) => { if (Apply()) _retry.Stop(); };
        _retry.Start();

        SourceInitialized += (_, _) =>
        {
            var me = new WindowInteropHelper(this).Handle;
            // owned by the mirror window: always just above it, hidden with it when minimised
            SetWindowLongPtr(me, GWLP_HWNDPARENT, _target);
            long ex = GetWindowLongPtr(me, GWL_EXSTYLE).ToInt64() | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            SetWindowLongPtr(me, GWL_EXSTYLE, new IntPtr(ex));
        };
        _follow.Tick += (_, _) => Follow();
        Loaded += (_, _) => { Follow(); _follow.Start(); };
        Closed += (_, _) => { _follow.Stop(); _retry.Stop(); if (_current == this) _current = null; };
    }

    void Follow()
    {
        if (!IsWindow(_target)) { Close(); return; }
        if (IsIconic(_target)) { if (IsVisible) Hide(); return; }
        if (!GetWindowRect(_target, out var r)) return;
        var me = new WindowInteropHelper(this).Handle;
        if (me == IntPtr.Zero || !GetWindowRect(me, out var mine)) return;
        // in screen pixels on both sides, so display scaling can't put it in the wrong place:
        // inside the top-right corner, below the window's own title bar buttons
        int w = mine.Right - mine.Left, h = mine.Bottom - mine.Top;
        int x = r.Right - w - h / 3, y = r.Top + (int)(h * 1.25);
        if (x != mine.Left || y != mine.Top)
            SetWindowPos(me, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        if (!IsVisible) Show();

        // is the pointer on the pill (its current width, from the right edge)? Looked up here, because
        // this little window never becomes active, so its own mouse-enter events aren't dependable
        if (GetCursorPos(out var c) && ActualWidth > 0)
        {
            double px = w / ActualWidth; // screen pixels per WPF unit
            int pillLeft = x + w - (int)((_pill.ActualWidth + 2) * px) - 4;
            _pill.Over(c.X >= pillLeft && c.X <= x + w && c.Y >= y && c.Y <= y + h);
        }
    }

    /// <summary>Puts the level and mute on scrcpy's sound. False while it has no sound session yet.</summary>
    bool Apply() => ForEachScrcpySession(s =>
    {
        s.Volume = (float)_pill.Level;
        s.Muted = _pill.Silent;
    });

    // ------------------------------------------------------------------ Windows' per-app volume

    /// <summary>Runs <paramref name="act"/> on each of scrcpy's sound sessions. False if it has none yet.</summary>
    static bool ForEachScrcpySession(Action<SoundSession> act)
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("scrcpy")) using (p) pids.Add((uint)p.Id);
        if (pids.Count == 0) return false;
        bool any = false;
        try
        {
            foreach (var device in SoundDevice.All())
                using (device)
                    foreach (var session in device.Sessions())
                        using (session)
                            if (pids.Contains(session.Pid)) { act(session); any = true; }
        }
        catch (Exception ex) { Diag.Log("mirror sound: " + ex.Message); }
        return any;
    }

    // ------------------------------------------------------------------ window following

    const int GWLP_HWNDPARENT = -8, GWL_EXSTYLE = -20;
    const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
}
