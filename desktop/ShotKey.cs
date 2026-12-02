using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace PhoneBridge;

/// <summary>Keys that take a screenshot from anywhere in Windows.</summary>
public sealed class ShotKey : IDisposable
{
    public const string Standard = "Ctrl+Alt+S";
    const int Id = 0x4E59, WM_HOTKEY = 0x312;
    readonly IntPtr _hwnd;
    readonly HwndSource? _source;
    readonly Action _pressed;
    bool _on;

    public ShotKey(System.Windows.Window w, Action pressed)
    {
        _pressed = pressed;
        _hwnd = new WindowInteropHelper(w).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(Hook);
    }

    /// <summary>False when another app has these keys. "" is none.</summary>
    public bool Use(string keys)
    {
        Stop();
        if (Parse(keys) is not { } k) return keys.Length == 0;
        return _on = RegisterHotKey(_hwnd, Id, (uint)k.Mods | 0x4000, (uint)KeyInterop.VirtualKeyFromKey(k.Key)); // once per press
    }

    /// <summary>While new keys are being picked.</summary>
    public void Stop() { if (_on) UnregisterHotKey(_hwnd, Id); _on = false; }

    IntPtr Hook(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_HOTKEY && w == (IntPtr)Id) { handled = true; _pressed(); }
        return IntPtr.Zero;
    }

    public void Dispose() { Stop(); _source?.RemoveHook(Hook); }

    // ------------------------------------------------------------------ keys as text

    /// <summary>"Ctrl+Alt+S", or null when they would get in the way of typing.</summary>
    public static string? Text(Key key, ModifierKeys mods)
    {
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.System or Key.DeadCharProcessed or Key.ImeProcessed) return null;
        // a letter needs two of Ctrl, Alt and Shift (Ctrl+C and the like stay what they are); F-keys one
        int n = System.Numerics.BitOperations.PopCount((uint)(mods & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift)));
        bool win = mods.HasFlag(ModifierKeys.Windows), f = key is >= Key.F1 and <= Key.F24 or Key.Snapshot or Key.Pause or Key.Scroll;
        bool plain = n < 2 || (n == 2 && !mods.HasFlag(ModifierKeys.Control) && !win);
        if (win || (f ? n < 1 || (key == Key.F4 && mods.HasFlag(ModifierKeys.Alt)) : plain) || key == Key.Delete) return null;
        string s = "";
        if (mods.HasFlag(ModifierKeys.Control)) s += "Ctrl+";
        if (mods.HasFlag(ModifierKeys.Alt)) s += "Alt+";
        if (mods.HasFlag(ModifierKeys.Shift)) s += "Shift+";
        return s + (key == Key.Snapshot ? "PrintScreen" : key.ToString());
    }

    public static (Key Key, ModifierKeys Mods)? Parse(string text)
    {
        var parts = text.Split('+');
        var mods = ModifierKeys.None;
        foreach (var p in parts[..^1])
            mods |= p switch { "Ctrl" => ModifierKeys.Control, "Alt" => ModifierKeys.Alt, "Shift" => ModifierKeys.Shift, _ => ModifierKeys.None };
        Key key = Key.None;
        if (parts[^1] == "PrintScreen") key = Key.Snapshot;
        else if (parts[^1].Length == 0 || !Enum.TryParse(parts[^1], out key)) return null;
        return Text(key, mods) == text ? (key, mods) : null; // only what could have been picked
    }

    public static string Show(string text) =>
        text.Length == 0 ? "None" : System.Text.RegularExpressions.Regex.Replace(text.Replace("PrintScreen", "Print Screen"), @"\bD(\d)$", "$1").Replace("+", " + ");

    // ------------------------------------------------------------------ the picture

    /// <summary>The screen the pointer is on, as it is now, and which screen. Null when it couldn't.</summary>
    public static (Bitmap Picture, IntPtr Screen)? Grab()
    {
        using var dpi = SecondScreen.PerMonitorDpi();
        Bitmap? shot = null;
        try
        {
            GetCursorPos(out var at);
            var screen = MonitorFromPoint(at, 2);
            if (Place(screen) is not { } r) return null;
            shot = new Bitmap(r.Width, r.Height, PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(r.X, r.Y, 0, 0, shot.Size, CopyPixelOperation.SourceCopy);
            return (shot, screen);
        }
        catch (Exception ex) { shot?.Dispose(); Diag.Log("screenshot: " + ex.Message); return null; }
    }

    /// <summary>Where a screen is, as the calling thread sees it.</summary>
    public static System.Windows.Int32Rect? Place(IntPtr screen)
    {
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(screen, ref info)) return null;
        var r = info.rcMonitor;
        return new System.Windows.Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>For showing it.</summary>
    public static System.Windows.Media.Imaging.BitmapSource View(Bitmap b)
    {
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            var v = System.Windows.Media.Imaging.BitmapSource.Create(b.Width, b.Height, 96, 96, System.Windows.Media.PixelFormats.Bgr24, null,
                d.Scan0, d.Stride * d.Height, d.Stride);
            v.Freeze();
            return v;
        }
        finally { b.UnlockBits(d); }
    }

    /// <summary>That part of it, into the Screenshots folder. Null when it couldn't.</summary>
    public static string? Save(Bitmap whole, System.Windows.Int32Rect part)
    {
        try
        {
            using var shot = whole.Clone(new Rectangle(part.X, part.Y, part.Width, part.Height), PixelFormat.Format24bppRgb);
            Directory.CreateDirectory(LaptopShots.Folder);
            string name = "Screenshot " + DateTime.Now.ToString("yyyy-MM-dd HHmmss", System.Globalization.CultureInfo.InvariantCulture);
            string path = Path.Combine(LaptopShots.Folder, name + ".png");
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(LaptopShots.Folder, $"{name} ({i}).png");
            shot.Save(path, ImageFormat.Png);
            return path;
        }
        catch (Exception ex) { Diag.Log("screenshot: " + ex.Message); return null; }
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(POINT p, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr m, ref MONITORINFO i);
}
