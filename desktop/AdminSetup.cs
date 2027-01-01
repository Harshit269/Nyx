using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace PhoneBridge;

/// <summary>
/// The parts of a setup that need admin rights run in a second copy of Nyx that Windows starts
/// elevated (Windows asks first). That copy never trusts the user's folders: it reads the
/// download into memory, checks those exact bytes, unpacks them into a folder only admins can
/// change, and writes what happened to a log the normal Nyx reads back to explain a failure.
/// </summary>
public static class AdminSetup
{
    /// <summary>
    /// What the admin copy keeps, for every user of this laptop. In Program Files, because there only admins and Windows
    /// can add or change anything. In ProgramData anybody may: a folder or a link left there first under this name would
    /// decide where the admin copy writes and what it runs.
    /// </summary>
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Nyx");

    public static string LogPath => Path.Combine(Root, "setup.log");

    /// <summary>Starts this Nyx as admin with the arguments and waits. The exit code, or null with why not.</summary>
    public static async Task<(int? Code, string? Problem)> RunAsync(TimeSpan limit, params string[] args)
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return (null, "Couldn't find Nyx itself to run the installer.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return (null, "Windows didn't start the installer.");
            using var cts = new CancellationTokenSource(limit);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { return (null, "The installer is taking very long. If Windows is asking something, answer it; otherwise restart the laptop and try again."); }
            return (p.ExitCode, null);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        { return (null, "Windows' question was answered No, so nothing was installed. Press the button again and click Yes."); }
        catch (Exception ex) { Diag.Log("installer: " + ex); return (null, "Couldn't start the installer: " + ErrorText.Plain(ex)); }
    }

    /// <summary>
    /// In the admin copy: the download's bytes, read once, if their size and SHA-256 match (null
    /// otherwise). Everything after works on these bytes, never the file again.
    /// </summary>
    public static byte[]? ReadIfMatches(string file, long size, string? sha256, long max = 64 * 1024 * 1024)
    {
        var f = new FileInfo(file);
        if (!f.Exists || f.Length > max || (size > 0 && f.Length != size)) return null;
        var bytes = File.ReadAllBytes(file);
        if (sha256 != null && !Convert.ToHexString(SHA256.HashData(bytes)).Equals(sha256, StringComparison.OrdinalIgnoreCase)) return null;
        return bytes;
    }

    /// <summary>In the admin copy: unpacks the bytes into a fresh folder only admins and Windows can change.</summary>
    public static string UnpackLocked(byte[] zip, string area)
    {
        var dir = NewLocked(area, DateTime.UtcNow.Ticks.ToString());
        using (var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
            archive.ExtractToDirectory(dir); // refuses entries that point outside
        return dir;
    }

    /// <summary>In the admin copy: a new folder under its own one, that everyone may read and only admins and Windows can change.</summary>
    public static string NewLocked(string area, string name)
    {
        var dir = Path.Combine(Root, area, name);
        if (Directory.Exists(dir)) throw new IOException("the new folder already existed");
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>In the admin copy: notes what happened and returns the code, so the normal Nyx can say why.</summary>
    public static int Log(int code, string what)
    {
        try
        {
            Directory.CreateDirectory(Root);
            File.AppendAllText(LogPath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + code + "  " + what + Environment.NewLine);
        }
        catch { }
        return code;
    }

    /// <summary>The reason in the last line the admin copy wrote.</summary>
    public static string LastReason()
    {
        try
        {
            var l = File.ReadLines(LogPath).LastOrDefault() ?? "";
            var parts = l.Split("  ", 3); // time, code, reason
            return parts.Length == 3 ? parts[2].Trim() : l.Trim();
        }
        catch { return ""; }
    }
}
