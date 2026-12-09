using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using System.Windows.Interop;

namespace PhoneBridge;

/// <summary>
/// Nyx's icon by the clock. Unlike the plain Windows Forms one it has a fixed identity (a GUID
/// made from where Nyx.exe lives), so when an earlier Nyx ended without removing its icon
/// (a crash, Task Manager, an update that had to close the old one), the new Nyx takes that
/// icon over instead of adding a second one next to it.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    const int WM_APP_TRAY = 0x8000 + 0x4E;
    const int WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205;
    const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_GUID = 0x20;

    readonly HwndSource _window;
    readonly System.Drawing.Icon? _icon;
    string _tip;
    readonly int _taskbarCreated;
    bool _byGuid, _shown, _afterDouble;

    public Guid Id { get; }
    /// <summary>Shown with its fixed id (false: Windows refused it and a plain icon is up).</summary>
    public bool ByGuid => _byGuid;
    public bool Shown => _shown;
    public event Action<MouseButtons>? MouseClick;
    public event Action<MouseButtons>? MouseDoubleClick;

    public TrayIcon(string tip, System.Drawing.Icon? icon, string? exePath = null)
    {
        _tip = tip;
        _icon = icon;
        Id = IdFor(exePath ?? Environment.ProcessPath ?? "Nyx");
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // a hidden top-level window (not message-only): only those hear "the taskbar came back"
        _window = new HwndSource(new HwndSourceParameters("Nyx tray") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(Hook);
        Show();
        Current = this;
    }

    static TrayIcon? Current;

    /// <summary>Nyx is about to crash: take the icon away now, from whatever thread this is.</summary>
    public static void RemoveBeforeCrash()
    {
        var t = Current;
        if (t == null || !t._shown) return;
        try { var d = t.Data(t._byGuid); Shell_NotifyIcon(NIM_DELETE, ref d); t._shown = false; } catch { }
    }

    /// <summary>The same Nyx.exe always gets the same id; a copy somewhere else gets its own.</summary>
    public static Guid IdFor(string exePath) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes("Nyx tray|" + exePath.ToLowerInvariant())));

    void Show()
    {
        var d = Data();
        // an icon left by a Nyx that ended without tidying up: take it away first
        Shell_NotifyIcon(NIM_DELETE, ref d);
        _byGuid = Shell_NotifyIcon(NIM_ADD, ref d);
        if (!_byGuid)
        {
            // Windows refused the id (it happens when the same id was used from another place):
            // fall back to an ordinary icon rather than none
            d = Data(false);
            _shown = Shell_NotifyIcon(NIM_ADD, ref d);
            Diag.Log("tray: id refused, plain icon " + (_shown ? "added" : "failed"));
        }
        else _shown = true;
    }

    NOTIFYICONDATA Data(bool withGuid = true)
    {
        var d = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _window.Handle,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_TIP | (_icon != null ? NIF_ICON : 0) | (withGuid ? NIF_GUID : 0),
            uCallbackMessage = WM_APP_TRAY,
            hIcon = _icon?.Handle ?? IntPtr.Zero,
            szTip = _tip.Length > 127 ? _tip[..127] : _tip,
        };
        if (withGuid) d.guidItem = Id;
        return d;
    }

    IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_APP_TRAY)
        {
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case WM_LBUTTONUP:
                    // the button coming up after a double-click is not a new click
                    if (_afterDouble) _afterDouble = false;
                    else MouseClick?.Invoke(MouseButtons.Left);
                    break;
                case WM_LBUTTONDBLCLK:
                    _afterDouble = true;
                    MouseDoubleClick?.Invoke(MouseButtons.Left);
                    break;
                case WM_RBUTTONUP:
                    MouseClick?.Invoke(MouseButtons.Right);
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated && _taskbarCreated != 0)
        {
            // Explorer restarted: its icons are gone, so put ours back
            Show();
        }
        return IntPtr.Zero;
    }

    /// <summary>The words shown when you point at the icon.</summary>
    public void SetTip(string tip)
    {
        if (tip == _tip) return;
        _tip = tip;
        if (!_shown) return;
        var d = Data(_byGuid);
        Shell_NotifyIcon(NIM_MODIFY, ref d);
    }

    public void Dispose()
    {
        if (Current == this) Current = null;
        if (_shown)
        {
            var d = Data(_byGuid);
            Shell_NotifyIcon(NIM_DELETE, ref d);
            _shown = false;
        }
        _window.RemoveHook(Hook);
        _window.Dispose();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID, uFlags, uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern bool Shell_NotifyIcon(uint msg, ref NOTIFYICONDATA d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
}
