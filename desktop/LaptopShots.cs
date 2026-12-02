using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>
/// This laptop's screenshots, for the phone's Laptop screenshots screen. Only pictures right
/// in the Screenshots folder, and only while that screen is open on the phone. The phone names
/// a picture by an id made here, never by a path, so it can't reach any other file.
/// </summary>
public static class LaptopShots
{
    public const int Limit = 30;
    const FileAttributes CloudOnly = (FileAttributes)0x400000 | FileAttributes.Offline; // opening it would download it
    static readonly Dictionary<string, string?> Thumbs = new();
    internal static string? FolderForTests;

    public static string Folder
    {
        get
        {
            if (FolderForTests != null) return FolderForTests;
            // Windows' own Screenshots folder, wherever it is (often inside OneDrive)
            if (SHGetKnownFolderPath(new Guid("b7bede81-df94-4682-a7d8-57a52620b86f"), 0x4000, IntPtr.Zero, out var p) == 0 && !string.IsNullOrEmpty(p)) return p;
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
        }
    }

    public static string Id(FileInfo f) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(f.Name + "|" + f.LastWriteTimeUtc.Ticks)))[..16].ToLowerInvariant();

    public static List<FileInfo> Newest()
    {
        try
        {
            var dir = new DirectoryInfo(Folder);
            if (!dir.Exists) return new();
            return dir.EnumerateFiles()
                .Where(f => f.Extension.ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp")
                .Where(f => (f.Attributes & (CloudOnly | FileAttributes.Hidden)) == 0 && f.LinkTarget == null)
                .Where(f => f.Length is > 0 and < 60_000_000)
                .Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromSeconds(1.5)) // may still be being written
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(Limit).ToList();
        }
        catch { return new(); }
    }

    public static FileInfo? Find(string id) => id.Length == 16 ? Newest().FirstOrDefault(f => Id(f) == id) : null;

    /// <summary>The list for the phone, or null when it already has this one.</summary>
    public static JsonObject? List(string have)
    {
        var files = Newest();
        var ids = files.Select(Id).ToList();
        string stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", ids))))[..16];
        if (stamp == have) return null;
        var items = new JsonArray();
        for (int i = 0; i < files.Count; i++)
        {
            string? thumb;
            lock (Thumbs)
                if (!Thumbs.TryGetValue(ids[i], out thumb)) Thumbs[ids[i]] = thumb = Jpeg(files[i].FullName, 360, 75);
            if (thumb == null) continue; // not a readable picture
            items.Add(new JsonObject
            {
                ["id"] = ids[i], ["name"] = files[i].Name,
                ["time"] = new DateTimeOffset(files[i].LastWriteTimeUtc).ToUnixTimeMilliseconds(), ["thumb"] = thumb
            });
        }
        lock (Thumbs)
            foreach (var gone in Thumbs.Keys.Except(ids).ToList()) Thumbs.Remove(gone);
        return new JsonObject { ["t"] = "shots", ["on"] = true, ["stamp"] = stamp, ["items"] = items };
    }

    /// <summary>A big preview: the longest side up to 2400, sharp enough to read text zoomed in.</summary>
    public static JsonObject View(string id)
    {
        var o = new JsonObject { ["t"] = "shot", ["id"] = id };
        if (Find(id) is { } f && Jpeg(f.FullName, 2400, 86) is { } data) o["data"] = data;
        return o;
    }

    /// <summary>Moves these to the Recycle Bin. Only listed ones can be named; returns the ids that went.</summary>
    public static List<string> Trash(IEnumerable<string> ids, Func<string, bool>? recycle = null)
    {
        recycle ??= Recycle;
        var listed = Newest().ToDictionary(Id, f => f.FullName);
        return ids.Distinct().Take(Limit).Where(id => listed.TryGetValue(id, out var path) && recycle(path)).ToList();
    }

    /// <summary>Into the Recycle Bin; where there is none Windows asks on the laptop rather than deleting for good.</summary>
    static bool Recycle(string path)
    {
        var op = new SHFILEOPSTRUCT { wFunc = 3, pFrom = path + "\0\0", fFlags = 0x40 | 0x10 | 0x4 | 0x400 | 0x4000 };
        return SHFileOperationW(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);

    public static string? Jpeg(string path, int longest, int quality)
    {
        try
        {
            using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var size = BitmapFrame.Create(s, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            int w = size.PixelWidth, h = size.PixelHeight;
            s.Position = 0;
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (Math.Max(w, h) > longest) { if (w >= h) img.DecodePixelWidth = longest; else img.DecodePixelHeight = longest; }
            img.StreamSource = s;
            img.EndInit();
            img.Freeze();
            for (int q = quality; ; q -= 20) // the link takes 4 MB at a time
            {
                var enc = new JpegBitmapEncoder { QualityLevel = q };
                enc.Frames.Add(BitmapFrame.Create(img));
                using var m = new MemoryStream();
                enc.Save(m);
                if (m.Length < 2_000_000) return Convert.ToBase64String(m.ToArray());
                if (q <= 30) return null;
            }
        }
        catch { return null; }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
}
