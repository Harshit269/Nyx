using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// When to hold back pop-ups: a game (in a window too) or a full-screen app is in front (or Windows
/// is in presentation mode). Notifications still land in Nyx's list; only the pop-up is skipped.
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
            if (!GetWindowRect(h, out var r)) return false;
            bool titled = IsZoomed(h) && (GetWindowLong(h, -16 /* style */) & 0x00C00000 /* caption */) == 0x00C00000;
            return FillsScreen(r, mi.rcMonitor, mi.rcWork, titled);
        }
        catch { return false; }
    }

    /// <summary>Windows' own screens, by window class: the desktop, the taskbar, Start and search, Alt+Tab.</summary>
    public static bool PartOfWindows(string windowClass) => windowClass is
        "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" or
        "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame" or "ForegroundStaging";

    /// <summary>
    /// Full screen, or just maximised? Where a taskbar shows, only a full-screen window covers it. Where none does
    /// (it hides itself, or this monitor has none), a maximised window covers everything too: it still has its title bar.
    /// </summary>
    public static bool FillsScreen(RECT window, RECT monitor, RECT work, bool maximisedWithTitleBar) =>
        Covers(window, monitor) && !(maximisedWithTitleBar && Covers(work, monitor));

    /// <summary>A window rectangle that covers the whole monitor (or more).</summary>
    public static bool Covers(RECT window, RECT monitor) =>
        window.Left <= monitor.Left && window.Top <= monitor.Top &&
        window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

    // ------------------------------------------------------------------ games

    /// <summary>
    /// The game being played, full screen or in a window ("" when there's none): it's in front, or it fills
    /// the main screen (where pop-ups show) while you use another one.
    /// </summary>
    static string GameOn()
    {
        try
        {
            var front = GetForegroundWindow();
            // (a small one, or a tool window, is a toy on the desktop, not something you play)
            if (GetWindowRect(front, out var f) && BigEnough(f, ScreenOf(front).rcWork) && (GetWindowLong(front, -20 /* extended style */) & 0x80 /* tool window */) == 0
                && GameIn(front) is { Length: > 0 } game) return game;

            var main = MonitorFromWindow(IntPtr.Zero, 1 /* MONITOR_DEFAULTTOPRIMARY */);
            if (front == IntPtr.Zero || MonitorFromWindow(front, 2) == main) return ""; // what you use covers the game, or stands before it
            var m = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(main, ref m)) return "";
            var h = GetAncestor(WindowFromPoint(new POINT { X = (m.rcMonitor.Left + m.rcMonitor.Right) / 2, Y = (m.rcMonitor.Top + m.rcMonitor.Bottom) / 2 }), 2 /* GA_ROOT */);
            return GetWindowRect(h, out var r) && Covers(r, m.rcWork) ? GameIn(h) : "";
        }
        catch { return ""; }
    }

    static MONITORINFO ScreenOf(IntPtr window)
    {
        var m = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(MonitorFromWindow(window, 2), ref m);
        return m;
    }

    /// <summary>At least an eighth of the screen.</summary>
    public static bool BigEnough(RECT window, RECT work) => 8 * Area(window) >= Area(work);
    static long Area(RECT r) => (long)Math.Max(0, r.Right - r.Left) * Math.Max(0, r.Bottom - r.Top);

    /// <summary>The program of the game this window belongs to, or "".</summary>
    static string GameIn(IntPtr window)
    {
        var (path, package) = ProgramOf(window);
        if (path.Length == 0) return "";
        if (_games == null || DateTime.UtcNow - _gamesAt > TimeSpan.FromMinutes(1)) { _games = KnownGames(); _gamesAt = DateTime.UtcNow; }
        return OnList(path, package, _games) ? System.IO.Path.GetFileName(path) : "";
    }

    static IReadOnlyCollection<string>? _games;
    static DateTime _gamesAt;

    /// <summary>
    /// Is this program one of these games? By its whole path, or by its name alone (an update can move a game to
    /// another folder, as Roblox's do). Not Java's name: that runs any program, so only a game's own Java counts.
    /// A game from the Microsoft Store goes by its package.
    /// </summary>
    public static bool OnList(string program, string package, IReadOnlyCollection<string> games)
    {
        if (package.Length > 0 && games.Contains(package, StringComparer.OrdinalIgnoreCase)) return true;
        string name = System.IO.Path.GetFileName(program);
        bool anyones = name.Equals("java.exe", StringComparison.OrdinalIgnoreCase) || name.Equals("javaw.exe", StringComparison.OrdinalIgnoreCase);
        return games.Any(g => g.Equals(program, StringComparison.OrdinalIgnoreCase)
            || !anyones && System.IO.Path.GetFileName(g).Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"P~Maker.Game_8wekyb3d8bbwe!App", as Windows lists a game from the Store, is the package "Maker.Game_8wekyb3d8bbwe".</summary>
    public static string PackageIn(string listed)
    {
        int end = listed.IndexOf('!');
        return listed.StartsWith("P~", StringComparison.Ordinal) && end > 2 ? listed[2..end] : "";
    }

    /// <summary>The games Windows has seen on this laptop (paths, and packages from the Store): its own list, the one its Game Mode goes by.</summary>
    internal static List<string> KnownGames()
    {
        var found = new List<string>();
        try
        {
            using var list = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            foreach (string id in list?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var game = list!.OpenSubKey(id);
                if (game?.GetValue("MatchedExeFullPath") is string path && path.Length > 0) found.Add(path);
                else if (game?.GetValue("UtmItemId") is string item && PackageIn(item) is { Length: > 0 } package) found.Add(package);
            }
        }
        catch { } // no list: full-screen games are still seen by their size
        return found;
    }

    /// <summary>The program a window belongs to: its whole path, and its package if it came from the Store.</summary>
    internal static (string Path, string Package) ProgramOf(IntPtr window)
    {
        // Store apps sit in a frame that belongs to Windows: the window inside is theirs
        var inside = FindWindowEx(window, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
        GetWindowThreadProcessId(inside != IntPtr.Zero ? inside : window, out uint pid);
        var p = pid == 0 ? IntPtr.Zero : OpenProcess(0x1000 /* only its name and the like: works for guarded and admin programs too */, false, pid);
        if (p == IntPtr.Zero) return ("", "");
        try
        {
            var path = new System.Text.StringBuilder(1024);
            int size = path.Capacity;
            if (!QueryFullProcessImageName(p, 0, path, ref size)) path.Clear();
            var package = new System.Text.StringBuilder(256);
            int length = package.Capacity;
            return (path.ToString(), GetPackageFamilyName(p, ref length, package) == 0 ? package.ToString() : "");
        }
        finally { CloseHandle(p); }
    }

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

    /// <summary>
    /// The app's name is a part of the window title ("(3) WhatsApp - Google Chrome") or of the program's name
    /// ("WhatsApp.Root", "TelegramDesktop"). Only a whole part: "My new phone - YouTube" isn't the Phone app.
    /// </summary>
    public static bool Matches(string app, string windowTitle, string process)
    {
        string want = Squash(app);
        if (want.Length < 3) return false;
        if (Squash(process) == want || process.Split('.', '-', '_', ' ').Any(p => Squash(p) == want)) return true;
        if (want.Length > 5 && process.Length > want.Length && process.StartsWith(want, StringComparison.OrdinalIgnoreCase) && char.IsUpper(process[want.Length])) return true;
        // without how many are unread, and how many tabs Edge has open
        var parts = System.Text.RegularExpressions.Regex.Replace(windowTitle, @"\(\d+\+?\)| and \d+ more pages?(?= - |$)", "")
            .Split(new[] { " - ", " – ", " — ", " | ", " • ", " · ", " / " }, StringSplitOptions.None).Select(Squash).ToArray();
        return parts.Any(p => p == want || p == want + "web")
            || parts.SkipLast(1).Any(p => p == "microsoft" + want || p == "google" + want); // (the last one is the browser's own name)
    }

    static string Squash(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>Whether a pop-up may show now (Settings can allow them during games too).</summary>
    public static bool PopUpsAllowed() => HeldFor().Length == 0;

    /// <summary>What holds pop-ups back now (a game's program, "full screen"), or "".</summary>
    public static string HeldFor()
    {
        if (AppPrefs.Get("popupsInGames", false)) return "";
        if (FullScreenAppInFront()) return "full screen";
        return NyxInFront() ? "" : GameOn(); // what Nyx says to your own click isn't held back for a game beside it
    }

    /// <summary>One of Nyx's own windows (or its tray menu) is in front, or was a moment ago.</summary>
    static bool NyxInFront()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
        return pid == Environment.ProcessId || DateTime.UtcNow - LeftNyx < TimeSpan.FromSeconds(3);
    }

    /// <summary>When you last went from Nyx to another program.</summary>
    internal static DateTime LeftNyx { get; set; }

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string windowClass, string? title);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackageFamilyName(IntPtr process, ref int length, System.Text.StringBuilder name);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint which);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW")]
    static extern bool QueryFullProcessImageName(IntPtr process, uint flags, System.Text.StringBuilder path, ref int size);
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
