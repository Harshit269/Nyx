using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// Files between laptop and phone over the encrypted link:
///   file_start {id, name, size} -> file_part {id, seq, data} ... -> file_end {id, size, sha256}
/// answered by file_done {id, ok, msg}. A received file is kept only when its size and SHA-256
/// match; it goes to Downloads\Nyx and is never opened by itself.
/// </summary>
public static class FileTransfer
{
    public const int Chunk = 96 * 1024;
    public const long MaxSize = 4L * 1024 * 1024 * 1024; // 4 GB

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>A name that's safe to create on Windows: no folders, no reserved names or characters.</summary>
    public static string SafeName(string raw)
    {
        string n = raw ?? "";
        int cut = Math.Max(n.LastIndexOf('/'), n.LastIndexOf('\\'));
        if (cut >= 0) n = n[(cut + 1)..];
        var bad = Path.GetInvalidFileNameChars();
        // (hidden marks go too: one can turn "gpj.exe" round to read "exe.jpg")
        n = new string(n.Where(c => c >= ' ' && !bad.Contains(c) && char.GetUnicodeCategory(c) is not (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.Control)).ToArray()).Trim().TrimEnd('.', ' ');
        if (n.Length == 0 || n == "." || n == "..") n = "file";
        string stem = n.Split('.')[0].TrimEnd(); // Windows reserves "con.tar.gz" as much as "con"
        if (Reserved.Contains(stem)) n = "_" + n;
        if (n.Length > 120)
        {
            string ext = Path.GetExtension(n);
            if (ext.Length > 12) ext = "";
            n = n[..(120 - ext.Length)] + ext;
        }
        return n;
    }

    public const string LinkDropped = "The link dropped while sending.";

    /// <summary>Tests point this at a temporary folder.</summary>
    internal static string? FolderForTests;

    /// <summary>Downloads\Nyx, created when needed.</summary>
    public static string Folder
    {
        get
        {
            string dir = FolderForTests ?? Path.Combine(KnownFolders.Downloads, "Nyx");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>"photo.jpg", or "photo (2).jpg" if that's taken.</summary>
    public static string UniquePath(string dir, string name)
    {
        string path = Path.Combine(dir, name);
        string stem = Path.GetFileNameWithoutExtension(name), ext = Path.GetExtension(name);
        for (int i = 2; File.Exists(path) || File.Exists(path + ".part"); i++) path = Path.Combine(dir, $"{stem} ({i}){ext}");
        return path;
    }

    // ------------------------------------------------------------------ receiving

    sealed class Incoming
    {
        public string Name = "", Final = "", Temp = "";
        public string? Req; // a photo the laptop asked for (Photos page)
        public long Size, Got, Looked;
        public int Next;
        public FileStream? Out;
        public IncrementalHash Sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }

    static readonly Dictionary<string, Incoming> _incoming = new();

    /// <summary>True while a file is arriving.</summary>
    public static bool Receiving => _incoming.Count > 0;

    /// <summary>How far one incoming file has got, for the "Receiving…" line. Null once it's done.</summary>
    /// <summary>The file that answers this request is on its way.</summary>
    public static bool Coming(string req) => _incoming.Values.Any(i => i.Req == req);

    public static (string Name, long Got, long Size)? Progress(string id) =>
        _incoming.TryGetValue(id, out var f) ? (f.Name, f.Got, f.Size) : null;

    /// <summary>"Receiving x from your phone… 70% (105.9 of 150.0 MB)", or without numbers when the size isn't known.</summary>
    public static string ReceivingLine(string name, long got, long size)
    {
        string line = "Receiving " + name + " from your phone…";
        if (size <= 0 || got <= 0) return line;
        double mb = 1024.0 * 1024;
        int pct = (int)Math.Clamp(got * 100 / size, 0, 100);
        return line + " " + pct + "% (" + (got / mb).ToString("0.0") + " of " + (size / mb).ToString("0.0") + " MB)";
    }

    /// <summary>Half-received files left by a crash or a power cut: gone after a day.</summary>
    public static void CleanLeftovers(string? folder = null)
    {
        try
        {
            string dir = folder ?? FolderForTests ?? Path.Combine(KnownFolders.Downloads, "Nyx");
            if (!Directory.Exists(dir)) return;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.part"))
                if (DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(1) && _incoming.Values.All(i => i.Temp != f.FullName)) TryDelete(f.FullName);
        }
        catch { }
    }

    /// <summary>Kept free on the laptop's disk, whatever the phone sends.</summary>
    const long Spare = 200_000_000;

    static long Free(string dir) => new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace;

    /// <summary>A file the phone has finished sending (or failed to).</summary>
    public record Received(string Name, string? Path, bool Ok, string Message, string? Req = null);

    /// <summary>Handles file_start/part/end/cancel. Returns the reply to send (if any) and a finished file (if any).</summary>
    public static (JsonObject? Reply, Received? Done) OnMessage(JsonObject m)
    {
        string id = (m["id"]?.ToString() ?? "");
        if (id.Length == 0 || id.Length > 40) return (null, null);
        string t = m["t"]?.ToString() ?? "";
        switch (t)
        {
            case "file_start":
            {
                Abort(id);
                long size = Num(m, "size");
                string name = SafeName(m["name"]?.ToString() ?? "");
                var req = m["req"]?.ToString();
                if (string.IsNullOrEmpty(req) || req.Length > 40) req = null;
                (JsonObject?, Received?) No(string toPhone, string here) => (Done(id, false, toPhone), new Received(name, null, false, here, req));
                if (size > MaxSize) return No("The laptop takes files up to 4 GB.", "It's bigger than 4 GB.");
                if (_incoming.Count >= 4) return No("Too many files at once.", "Too many files came at once.");
                try
                {
                    var dir = Folder;
                    // what the other files on their way still need counts too
                    if (Free(dir) < Math.Max(0, size) + _incoming.Values.Sum(i => Math.Max(0, i.Size - i.Got)) + Spare)
                        return No("The laptop is out of disk space.", "This laptop is out of disk space.");
                    var f = new Incoming { Name = name, Size = size, Final = UniquePath(dir, name), Req = req };
                    f.Temp = f.Final + ".part";
                    f.Out = new FileStream(f.Temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 256 * 1024);
                    _incoming[id] = f;
                    return (null, null);
                }
                catch (Exception ex) { string why = Why(ex); return No("The laptop couldn't save it: " + why, "It couldn't be saved: " + why); }
            }
            case "file_part":
            {
                if (!_incoming.TryGetValue(id, out var f)) return (null, null);
                if ((int)Num(m, "seq") != f.Next) return Fail(id, f, "Parts arrived out of order.", "It didn't arrive in one piece.");
                byte[] data;
                try { data = Convert.FromBase64String(m["data"]?.ToString() ?? ""); }
                catch { return Fail(id, f, "A part was damaged.", "A part was damaged."); }
                f.Got += data.Length;
                if (f.Got > MaxSize || (f.Size >= 0 && f.Got > f.Size))
                    return Fail(id, f, "The file was bigger than announced.", "It was bigger than announced.");
                f.Sha.AppendData(data);
                // the phone needn't say how big a file is: look again now and then
                if (f.Got - f.Looked > 64_000_000)
                {
                    f.Looked = f.Got;
                    try { if (Free(f.Final) < Spare) return Fail(id, f, "The laptop is out of disk space.", "This laptop is out of disk space."); } catch { }
                }
                try { f.Out!.Write(data); }
                catch (Exception ex) { return Fail(id, f, "The laptop couldn't save it. Is its disk full?", "It couldn't be saved: " + Why(ex)); }
                f.Next++;
                return (null, null);
            }
            case "file_end":
            {
                if (!_incoming.Remove(id, out var f)) return (null, null);
                bool written = true;
                try { f.Out?.Dispose(); } catch { written = false; } // the last bytes go to disk here
                bool sizeOk = f.Got == Num(m, "size") && (f.Size < 0 || f.Got == f.Size);
                bool shaOk = Convert.ToHexString(f.Sha.GetHashAndReset()).Equals(m["sha256"]?.ToString() ?? "", StringComparison.OrdinalIgnoreCase);
                if (!written || !sizeOk || !shaOk)
                {
                    TryDelete(f.Temp);
                    return (Done(id, false, "The file didn't arrive intact, so the laptop threw it away. Try again."),
                            new Received(f.Name, null, false, "It didn't arrive intact, so it was thrown away.", f.Req));
                }
                try
                {
                    string final = File.Exists(f.Final) ? UniquePath(Path.GetDirectoryName(f.Final)!, f.Name) : f.Final;
                    File.Move(f.Temp, final);
                    MarkFromElsewhere(final);
                    return (Done(id, true, "Saved on the laptop in Downloads\\Nyx."), new Received(Path.GetFileName(final), final, true, "Saved in Downloads\\Nyx.", f.Req));
                }
                catch (Exception ex)
                {
                    TryDelete(f.Temp);
                    return (Done(id, false, "The laptop couldn't save it."), new Received(f.Name, null, false, "It couldn't be saved: " + Why(ex), f.Req));
                }
            }
            case "file_cancel":
                _incoming.TryGetValue(id, out var gone);
                Abort(id);
                return (null, gone != null ? new Received(gone.Name, null, false, "The phone stopped sending it.", gone.Req) : null);
        }
        return (null, null);
    }

    static readonly HashSet<string> Runs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msix", ".appx", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".hta",
        ".py", ".pyw", ".psm1", ".psd1", ".ps1xml", ".wsh", ".wsc", ".sct", ".application", ".appref-ms", ".settingcontent-ms", ".library-ms", ".search-ms", ".inf", ".theme", ".msp", ".msu", ".msixbundle", ".appxbundle", ".appinstaller", ".gadget", ".xll", ".xlam", ".dotm", ".xltm", ".ppam", ".potm", ".ppsm", ".one", ".html", ".htm", ".mht", ".svg", ".rdp",
        ".lnk", ".url", ".reg", ".jar", ".cpl", ".dll", ".iso", ".img", ".vhd", ".vhdx", ".docm", ".xlsm", ".pptm", ".chm", ".msc",
        // archives pass the mark on to what's inside them; old Office files can carry macros
        ".zip", ".7z", ".rar", ".cab", ".tar", ".gz", ".doc", ".xls", ".ppt", ".pps", ".dot", ".xlt", ".pot", ".xla", ".rtf"
    };

    /// <summary>Things that can run get Windows' "from the internet" mark, so it asks before running them.</summary>
    internal static void MarkFromElsewhere(string path)
    {
        if (!Runs.Contains(Path.GetExtension(path))) return;
        try { File.WriteAllText(path + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n"); } catch { } // not on a drive that keeps marks
    }

    /// <summary>Throws away every half-received file (the link ended).</summary>
    public static void AbortAll() { foreach (var id in _incoming.Keys.ToList()) Abort(id); }

    static (JsonObject?, Received?) Fail(string id, Incoming f, string toPhone, string here)
    {
        Abort(id);
        return (Done(id, false, toPhone), new Received(f.Name, null, false, here, f.Req));
    }

    static void Abort(string id)
    {
        if (!_incoming.Remove(id, out var f)) return;
        try { f.Out?.Dispose(); } catch { }
        f.Sha.Dispose();
        TryDelete(f.Temp);
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

    static long Num(JsonObject m, string key)
    {
        try { return m[key]?.GetValue<long>() ?? -1; } catch { return long.TryParse(m[key]?.ToString(), out var v) ? v : -1; }
    }

    static JsonObject Done(string id, bool ok, string msg) => new() { ["t"] = "file_done", ["id"] = id, ["ok"] = ok, ["msg"] = msg };

    // ------------------------------------------------------------------ sending

    /// <summary>Streams one file to the phone. <paramref name="progress"/> gets 0..1.</summary>
    public static async Task<string?> SendAsync(string path, Func<JsonObject, Task<bool>> send, Action<double>? progress = null, CancellationToken ct = default)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return "That file doesn't exist any more.";
        if ((info.Attributes & FileAttributes.Directory) != 0) return "Folders can't be sent, only files.";
        if (info.Length > MaxSize) return "That file is bigger than 4 GB.";
        string id = Guid.NewGuid().ToString("N")[..12];
        try
        {
            if (!await send(new JsonObject { ["t"] = "file_start", ["id"] = id, ["name"] = SafeName(info.Name), ["size"] = info.Length }))
                return LinkDropped;
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            // (Word and Excel keep an open document to themselves, unless a reader puts up with their writing)
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Chunk, useAsync: true);
            var buf = new byte[Chunk];
            long sent = 0; int seq = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int n = await ReadFullyAsync(input, buf, ct);
                if (n <= 0) break;
                sha.AppendData(buf, 0, n);
                if (!await send(new JsonObject { ["t"] = "file_part", ["id"] = id, ["seq"] = seq++, ["data"] = Convert.ToBase64String(buf, 0, n) }))
                    return LinkDropped;
                sent += n;
                progress?.Invoke(info.Length > 0 ? (double)sent / info.Length : 1);
            }
            if (!await send(new JsonObject { ["t"] = "file_end", ["id"] = id, ["size"] = sent, ["sha256"] = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant() }))
                return LinkDropped;
            return null;
        }
        catch (OperationCanceledException)
        {
            await send(new JsonObject { ["t"] = "file_cancel", ["id"] = id });
            return "Cancelled.";
        }
        catch (Exception ex)
        {
            await send(new JsonObject { ["t"] = "file_cancel", ["id"] = id });
            return "Couldn't read that file: " + Why(ex);
        }
    }

    /// <summary>What went wrong with a file, in plain words. The log hears the kind of error, not the file's name.</summary>
    static string Why(Exception ex)
    {
        Diag.Log("file: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8"));
        return ErrorText.Plain(ex) + ".";
    }

    static async Task<int> ReadFullyAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int r = await s.ReadAsync(buf.AsMemory(total), ct);
            if (r == 0) break;
            total += r;
        }
        return total;
    }
}
