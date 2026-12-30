using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PhoneBridge;

/// <summary>
/// While you stream or share your screen, what notifications say stays off it: pop-ups show only
/// the app, with a Show button, and Windows leaves them out of screen captures altogether.
/// On by itself while a streaming app runs (or Zoom shares the screen), or all the time if you
/// choose (Discord and browser calls can't be noticed from outside).
/// </summary>
public static class Streaming
{
    /// <summary>Process names of apps that put the screen on a stream (or share it).</summary>
    static readonly HashSet<string> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        "obs64", "obs32", "obs", "Streamlabs OBS", "Streamlabs Desktop", "XSplit.Core", "TwitchStudio", "Twitch Studio",
        "PRISMLiveStudio", "vMix64", "vMix", "Wirecast", "Lightstream",
        "CptHost", // Zoom, only while it shares your screen
    };

    public static bool Always => AppPrefs.Get("streamHideAlways", false);
    public static bool WhenStreaming => AppPrefs.Get("streamHide", true);

    static DateTime _lookedAt = DateTime.MinValue;
    static string? _app;

    /// <summary>A streaming app that's running now, if any (looked up at most every few seconds).</summary>
    public static string? AppRunning()
    {
        if (DateTime.UtcNow - _lookedAt < TimeSpan.FromSeconds(3)) return _app;
        _lookedAt = DateTime.UtcNow;
        _app = null;
        foreach (var p in Process.GetProcesses())
        {
            using (p) if (_app == null && IsStreamingApp(p.ProcessName)) _app = p.ProcessName;
        }
        return _app;
    }

    internal static bool IsStreamingApp(string processName) => Apps.Contains(processName);

    /// <summary>Hide what notifications say right now.</summary>
    public static bool Active => Always || (WhenStreaming && AppRunning() != null);

    /// <summary>Leaves a window out of screenshots, recordings and streams (Windows 10 2004 and later); it stays on your screen.</summary>
    public static void KeepOffCaptures(Window w)
    {
        try
        {
            var h = new WindowInteropHelper(w).EnsureHandle();
            if (!SetWindowDisplayAffinity(h, 0x11 /* WDA_EXCLUDEFROMCAPTURE */))
                SetWindowDisplayAffinity(h, 0x01 /* WDA_MONITOR: shows black instead, on older Windows */);
        }
        catch { }
    }

    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
}
