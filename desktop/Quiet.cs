using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// When to hold back pop-ups: a game or another full-screen app is in front (or Windows is
/// in presentation mode). Notifications still land in Nyx's list; only the pop-up is skipped.
/// </summary>
public static class Quiet
{
    /// <summary>True while a game or full-screen app is in front.</summary>
    /// <param name="mainOnly">Only on the main screen (where the island is).</param>
    public static bool FullScreenAppInFront(bool mainOnly = false)
    {
        try
        {
            // The desktop, Start, search and Alt+Tab fill the screen too, and Windows calls that "busy"
            // (and goes on saying so for a while after): none of them is a full-screen app.
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero || h == GetShellWindow() || h == GetDesktopWindow()) return false;
            var cls = new System.Text.StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            if (PartOfWindows(cls.ToString())) return false;

            // a game that has the screen to itself, or presentation mode: Windows knows. Its plain "busy"
            // (2) isn't trusted, for the reason above; the window in front is measured instead
            var mon = MonitorFromWindow(h, 2 /* MONITOR_DEFAULTTONEAREST */);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref mi)) return false;
            if (mainOnly && (mi.dwFlags & 1) == 0) return false;
            if (SHQueryUserNotificationState(out int state) == 0 && state is 3 or 4) return true;
            // a maximised window covers the whole screen when the taskbar hides itself: it still has its title bar
            if (IsZoomed(h) && (GetWindowLong(h, -16 /* style */) & 0x00C00000 /* caption */) == 0x00C00000) return false;
            if (!GetWindowRect(h, out var r)) return false;
            return Covers(r, mi.rcMonitor);
        }
        catch { return false; }
    }

    /// <summary>Windows' own screens, by window class: the desktop, the taskbar, Start and search, Alt+Tab.</summary>
    public static bool PartOfWindows(string windowClass) => windowClass is
        "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" or
        "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "ForegroundStaging";

    /// <summary>A window rectangle that covers the whole monitor (or more).</summary>
    public static bool Covers(RECT window, RECT monitor) =>
        window.Left <= monitor.Left && window.Top <= monitor.Top &&
        window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

    /// <summary>
    /// True when the app a notification came from is the window in front (the WhatsApp app,
    /// or WhatsApp Web in a browser): its pop-up would only repeat what's on screen.
    /// </summary>
    public static bool AppInFront(string app)
    {
        try
        {
            string want = Squash(app);
            if (want.Length < 3) return false;
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            var title = new System.Text.StringBuilder(256);
            GetWindowText(h, title, title.Capacity);
            GetWindowThreadProcessId(h, out uint pid);
            string proc = "";
            try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); proc = p.ProcessName; } catch { }
            return Matches(want, title.ToString(), proc);
        }
        catch { return false; }
    }

    /// <summary>The app's name in the window title or the program's name ("WhatsApp" in "WhatsApp.Root").</summary>
    public static bool Matches(string app, string windowTitle, string process)
    {
        string want = Squash(app);
        if (want.Length < 3) return false;
        return Squash(process).Contains(want) || Squash(windowTitle).Contains(want);
    }

    static string Squash(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>Whether a pop-up may show now (Settings can allow them during games too).</summary>
    public static bool PopUpsAllowed() =>
        AppPrefs.Get("popupsInGames", false) || !FullScreenAppInFront();

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
}
