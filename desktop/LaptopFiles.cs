using System.IO;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// The folders you let your phone look in (none until you add one). Read-only: the phone sees
/// names and asks for files; it can't change, add or delete anything. It names a folder by its
/// number here and the way down from it, and nothing outside that folder can be reached: no "..",
/// no links leading out, no hidden or system things.
/// </summary>
public static class LaptopFiles
{
    public const int MaxFolders = 12, MaxItems = 800;
    const FileAttributes CloudOnly = (FileAttributes)0x400000 | FileAttributes.Offline; // opening it would download it

    public static bool On => AppPrefs.Get("laptopFiles", false);

    public static List<string> Folders() =>
        AppPrefs.GetText("laptopFolders", "").Split('|', StringSplitOptions.RemoveEmptyEntries).Where(p => Refuse(p) == null).Take(MaxFolders).ToList();

    public static void Save(IEnumerable<string> folders) => AppPrefs.SetText("laptopFolders", string.Join("|", folders));

    /// <summary>Why a folder can't be shared, or null when it can.</summary>
    public static string? Refuse(string path)
    {
        string full;
        if (!Path.IsPathFullyQualified(path)) return "That isn't a folder.";
        try { full = Path.GetFullPath(path).TrimEnd('\\'); } catch { return "That isn't a folder."; }
        if (full.StartsWith(@"\\")) return "Only folders on this laptop.";
        if (full.Length <= 3) return "A whole drive is too much. Pick a folder in it.";
        string Of(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\');
        var home = Of(Environment.SpecialFolder.UserProfile);
        if (Same(full, home) || Inside(home, full)) return "That would show everything in your user folder. Pick a folder in it.";
        foreach (var no in new[] { Of(Environment.SpecialFolder.Windows), Of(Environment.SpecialFolder.ProgramFiles), Of(Environment.SpecialFolder.ProgramFilesX86),
                     Of(Environment.SpecialFolder.CommonApplicationData), Path.Combine(home, "AppData") })
            if (no.Length > 0 && (Same(full, no) || Inside(full, no) || Inside(no, full))) return "Windows and apps keep their own files there.";
        if (full.Split('\\').Any(s => s.StartsWith('.'))) return "Folders starting with a dot hold keys and settings.";
        return null;
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static bool Inside(string path, string folder) => path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>The real path of something under a shared folder, or null when it's not there or not allowed.</summary>
    public static string? Resolve(string root, string way)
    {
        if (way.Length > 1000) return null;
        string at = root;
        try
        {
            if (new DirectoryInfo(root).LinkTarget != null) return null;
            foreach (var part in way.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "." or ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.TrimEnd('.', ' ') != part) return null;
                at = Path.Combine(at, part);
                FileSystemInfo i = Directory.Exists(at) ? new DirectoryInfo(at) : new FileInfo(at);
                if (!i.Exists || !Shown(i)) return null;
                // by its own name only: Windows' short ones (SSH~1) would get around the dot
                if (i is DirectoryInfo { Parent: { } up } && !up.EnumerateFileSystemInfos(part).Any(x => Same(x.Name, part))) return null;
                if (i is FileInfo { Directory: { } dir } && !dir.EnumerateFileSystemInfos(part).Any(x => Same(x.Name, part))) return null;
            }
            var full = Path.GetFullPath(at);
            return Same(full.TrimEnd('\\'), root.TrimEnd('\\')) || Inside(full, root) ? full : null;
        }
        catch { return null; }
    }

    static bool Shown(FileSystemInfo i) =>
        (i.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Device)) == 0 && !i.Name.StartsWith('.') && i.LinkTarget == null;

    /// <summary>The shared folders (folder -1), or what's in one.</summary>
    public static JsonObject List(IReadOnlyList<string> folders, int folder, string way)
    {
        var items = new JsonArray();
        var o = new JsonObject { ["t"] = "pc_files", ["on"] = true, ["folder"] = folder, ["way"] = way, ["items"] = items };
        if (folder < 0)
        {
            for (int n = 0; n < folders.Count; n++)
                if (Directory.Exists(folders[n])) items.Add(new JsonObject { ["dir"] = true, ["folder"] = n, ["name"] = Path.GetFileName(folders[n].TrimEnd('\\')) });
            return o;
        }
        string? at = folder < folders.Count ? Resolve(folders[folder], way) : null;
        if (at == null || !Directory.Exists(at)) { o["msg"] = "That folder isn't there any more."; return o; }
        try
        {
            var all = new DirectoryInfo(at).EnumerateFileSystemInfos().Where(i => { try { return Shown(i); } catch { return false; } })
                .OrderByDescending(i => i is DirectoryInfo).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).Take(MaxItems + 1).ToList();
            if (all.Count > MaxItems) o["more"] = true;
            foreach (var i in all.Take(MaxItems))
                try
                {
                    var e = new JsonObject { ["name"] = i.Name, ["time"] = new DateTimeOffset(i.LastWriteTimeUtc).ToUnixTimeMilliseconds() };
                    if (i is FileInfo f) { e["size"] = f.Length; if ((f.Attributes & CloudOnly) != 0) e["cloud"] = true; }
                    else e["dir"] = true;
                    items.Add(e);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) { } // gone, or not ours to see: the rest still show
        }
        catch (UnauthorizedAccessException) { o["msg"] = "Windows doesn't let Nyx open that folder."; }
        catch (IOException) { o["msg"] = "That folder couldn't be opened."; }
        return o;
    }

    /// <summary>One file the phone asked for, or null with why not.</summary>
    public static string? Get(IReadOnlyList<string> folders, int folder, string way, out string why)
    {
        why = "That file isn't there any more.";
        string? at = folder >= 0 && folder < folders.Count ? Resolve(folders[folder], way) : null;
        if (at == null || !File.Exists(at)) return null;
        var f = new FileInfo(at);
        if ((f.Attributes & CloudOnly) != 0) { why = "It's only in the cloud. Open it on the laptop once first."; return null; }
        if (f.Length > FileTransfer.MaxSize) { why = "It's bigger than 4 GB."; return null; }
        return at;
    }
}
