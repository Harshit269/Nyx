using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// Shared clipboard: text copied on this laptop goes to the phone's clipboard, and text the
/// phone sends lands on this one. Plain text only, over the encrypted link.
/// What password managers mark as private (Windows' "don't put this in clipboard history"
/// flags) never leaves the laptop.
/// </summary>
public sealed class ClipSync : IDisposable
{
    public const int MaxChars = 100_000;
    const int WM_CLIPBOARDUPDATE = 0x031D;

    /// <summary>The laptop copied text worth sending (raised on the UI thread).</summary>
    public event Action<string>? Copied;

    HwndSource? _source;
    readonly DispatcherTimer _settle;
    string _last = ""; // the last text that crossed the link either way, so a copy never bounces back
    DateTime _lastAt;  // when it did, or was last seen here
    bool _owned;       // it was copied here, and the app it came from was still open

    public ClipSync()
    {
        // apps often write the clipboard several times in a row: read it once things settle
        _settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _settle.Tick += (_, _) => { _settle.Stop(); OnChanged(); };
    }

    public void Attach(Window w)
    {
        var hwnd = new WindowInteropHelper(w).EnsureHandle();
        _source = HwndSource.FromHwnd(hwnd);
        _source?.AddHook(Hook);
        AddClipboardFormatListener(hwnd);
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE) { _settle.Stop(); _settle.Start(); }
        return IntPtr.Zero;
    }

    void OnChanged()
    {
        var text = Retry(() => Private() ? null : Clipboard.ContainsText() ? Clipboard.GetText() : null);
        var s = Clean(text);
        if (s == null) return;
        // the app you copied from was closed, and left its text there once more: now nobody owns it
        bool free = GetClipboardOwner() == IntPtr.Zero;
        bool echo = IsEcho(s, _last, DateTime.UtcNow - _lastAt) || Same(s, _last) && free && _owned;
        _owned = !free;
        (_last, _lastAt) = (s, DateTime.UtcNow);
        if (!echo) Copied?.Invoke(s);
    }

    /// <summary>The phone copied text: put it on this laptop's clipboard.</summary>
    public void FromPhone(string? text)
    {
        var s = Clean(text);
        if (s == null) return;
        _last = s;
        _owned = false;
        // Windows wants \r\n line ends; Android sends \n
        var win = s.Replace("\r\n", "\n").Replace("\n", "\r\n");
        Retry(() => { Clipboard.SetDataObject(win, true); return ""; });
        _lastAt = DateTime.UtcNow;
    }

    /// <summary>Text worth sharing, or null: empty, or too big for a clipboard hop.</summary>
    public static string? Clean(string? text) =>
        string.IsNullOrWhiteSpace(text) || text.Length > MaxChars ? null : text;

    /// <summary>Same text, ignoring Windows-vs-Android line ends.</summary>
    public static bool Same(string a, string b) => a.Replace("\r\n", "\n") == b.Replace("\r\n", "\n");

    /// <summary>
    /// Not a new copy: the phone's text just put here, or an app writing the same thing twice. The same
    /// text copied again later is one: the phone may hold something else by then.
    /// </summary>
    internal static bool IsEcho(string text, string last, TimeSpan since) => since < TimeSpan.FromSeconds(2) && Same(text, last);

    /// <summary>
    /// Password managers mark what they copy so Windows keeps it out of clipboard history
    /// and cloud sync; Nyx honours the same marks.
    /// </summary>
    static bool Private()
    {
        if (Clipboard.ContainsData("ExcludeClipboardContentFromMonitorProcessing") ||
            Clipboard.ContainsData("Clipboard Viewer Ignore")) return true;
        foreach (var f in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            if (!Clipboard.ContainsData(f)) continue;
            if (Clipboard.GetData(f) is MemoryStream ms && ms.Length >= 4)
            {
                var b = ms.ToArray();
                if (BitConverter.ToInt32(b, 0) == 0) return true;
            }
        }
        return false;
    }

    /// <summary>Another app may be holding the clipboard open for a moment: try a few times.</summary>
    static string? Retry(Func<string?> f)
    {
        for (int i = 0; i < 5; i++)
        {
            try { return f(); }
            catch (COMException) { Thread.Sleep(30); }
            catch (ExternalException) { Thread.Sleep(30); }
            catch { return null; }
        }
        return null;
    }

    public void Dispose()
    {
        _settle.Stop();
        if (_source != null)
        {
            // the window may be gone already (an island closing)
            try { if (!_source.IsDisposed) { RemoveClipboardFormatListener(_source.Handle); _source.RemoveHook(Hook); } }
            catch (InvalidOperationException) { } // (ObjectDisposedException is one too)
            _source = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
