using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// The laptop's apps as the Start menu lists them (desktop programs and Store apps alike),
/// with their icons, so the phone's second screen can open one straight onto itself. The phone
/// only ever names an app by its number in the list Nyx made; it can't run anything else.
/// </summary>
public static class LaptopApps
{
    public sealed record App(int Id, string Name, string Parsing, string Icon);

    static List<App>? _cache;
    static DateTime _cachedAt;
    static readonly object Gate = new();

    /// <summary>The apps, A to Z (read again after ten minutes, so new installs show up).</summary>
    public static List<App> List()
    {
        Task reading;
        lock (Gate)
        {
            if (_cache != null && DateTime.UtcNow - _cachedAt < TimeSpan.FromMinutes(10)) return _cache;
            reading = _reading is { IsCompleted: false } still ? still : _reading = StartReading();
        }
        reading.Wait(TimeSpan.FromSeconds(20)); // slower than that, it goes on by itself: asked again, it's there
        lock (Gate) return _cache ?? new();
    }

    static Task? _reading;

    static Task StartReading()
    {
        var done = new TaskCompletionSource();
        var t = new Thread(() =>
        {
            try
            {
                var found = Read();
                if (found.Count > 0) lock (Gate) { _cache = Numbered(found); _cachedAt = DateTime.UtcNow; } // none: don't believe it
            }
            catch (Exception ex) { Diag.Log("apps: " + ex.Message); }
            finally { done.SetResult(); }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA); // the Shell wants it
        t.Start();
        return done.Task;
    }

    static readonly Dictionary<string, int> Numbers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Gives each app a number that stays its own as long as Nyx runs: the phone may tap one in a
    /// list from before the last reading, and must not get another app for it.
    /// </summary>
    internal static List<App> Numbered(List<App> apps)
    {
        lock (Gate)
        {
            foreach (var a in apps) Numbers.TryAdd(a.Parsing, Numbers.Count);
            return apps.Select(a => a with { Id = Numbers[a.Parsing] }).ToList();
        }
    }

    public static App? Find(int id)
    {
        lock (Gate) return _cache?.FirstOrDefault(a => a.Id == id);
    }

    /// <summary>Not an app you'd open: uninstallers, help files, web links, readmes.</summary>
    public static bool Skip(string name, string parsing)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 80) return true;
        string n = name.ToLowerInvariant();
        if (n.Contains("uninstall") || n.StartsWith("remove ") || n.Contains("readme") || n.Contains("release notes")) return true;
        string p = parsing.ToLowerInvariant();
        return p.StartsWith("http://") || p.StartsWith("https://") ||
               p.EndsWith(".url") || p.EndsWith(".txt") || p.EndsWith(".pdf") || p.EndsWith(".chm") || p.EndsWith(".htm") || p.EndsWith(".html");
    }

    static List<App> Read()
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("no Shell");
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic? folder = shell.NameSpace("shell:::{4234d49b-0245-4df3-b780-3893943456e1}"); // Applications
        if (folder == null) return new();
        var raw = new List<(string Name, string Parsing)>();
        foreach (dynamic item in folder.Items())
        {
            string name = "", path = "";
            try { name = (string)item.Name; path = (string)item.Path; } catch { continue; }
            if (!Skip(name, path)) raw.Add((name, path));
        }
        Marshal.FinalReleaseComObject(folder);
        Marshal.FinalReleaseComObject(shell);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<App>();
        foreach (var (name, parsing) in raw.OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!seen.Add(name)) continue;
            list.Add(new App(0, name, parsing, IconFor("shell:AppsFolder\\" + parsing, 48)));
            if (list.Count >= 400) break;
        }
        return list;
    }

    /// <summary>Opens the app (on the main screen; the second screen moves its new window over).</summary>
    public static bool Launch(App app)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Sys.Explorer, "\"shell:AppsFolder\\" + app.Parsing + "\"") { UseShellExecute = false });
            Diag.Log("apps: opened an app");
            return true;
        }
        catch (Exception ex) { Diag.Log("apps: couldn't open: " + ex.Message); return false; }
    }

    // ------------------------------------------------------------ icons

    static readonly Dictionary<string, string> ExeIcons = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A program's icon as a small PNG (base64), for the windows list; "" when it has none.</summary>
    public static string IconForExe(string exe)
    {
        lock (ExeIcons)
        {
            if (ExeIcons.TryGetValue(exe, out var known)) return known;
            string png = File.Exists(exe) ? IconFor(exe, 32) : "";
            ExeIcons[exe] = png;
            return png;
        }
    }

    /// <summary>The Shell's own picture for something (an app, a file), as a PNG in base64; "" if it has none.</summary>
    static string IconFor(string parsing, int size)
    {
        IntPtr hbmp = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            if (SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out var factory) < 0 || factory == null) return "";
            try
            {
                if (factory.GetImage(new SIZE { cx = size, cy = size }, 0x4 /* icon only */, out hbmp) < 0 || hbmp == IntPtr.Zero) return "";
            }
            finally { Marshal.ReleaseComObject(factory); }
            using var bmp = WithAlpha(hbmp);
            if (bmp == null) return "";
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return Convert.ToBase64String(ms.ToArray());
        }
        catch { return ""; }
        finally { if (hbmp != IntPtr.Zero) DeleteObject(hbmp); }
    }

    /// <summary>The Shell's bitmap keeps its see-through edges (Image.FromHbitmap would turn them black).</summary>
    static Bitmap? WithAlpha(IntPtr hbmp)
    {
        var ds = new DIBSECTION();
        if (GetObject(hbmp, Marshal.SizeOf<DIBSECTION>(), ref ds) == 0 || ds.dsBm.bmBitsPixel != 32 || ds.dsBm.bmBits == IntPtr.Zero)
            return Image.FromHbitmap(hbmp);
        int w = ds.dsBm.bmWidth, h = ds.dsBm.bmHeight, stride = ds.dsBm.bmWidthBytes;
        bool bottomUp = ds.dsBmih.biHeight > 0;
        var outBmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var lockd = outBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
        try
        {
            var row = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                int srcRow = bottomUp ? h - 1 - y : y;
                Marshal.Copy(ds.dsBm.bmBits + srcRow * stride, row, 0, row.Length);
                Marshal.Copy(row, 0, lockd.Scan0 + y * lockd.Stride, row.Length);
            }
        }
        finally { outBmp.UnlockBits(lockd); }
        return outBmp;
    }

    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public IntPtr bmBits; }
    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct DIBSECTION { public BITMAP dsBm; public BITMAPINFOHEADER dsBmih; public uint f0, f1, f2; public IntPtr dshSection; public uint dsOffset; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbmp);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bc, ref Guid riid, out IShellItemImageFactory factory);
    [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref DIBSECTION ds);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
}
