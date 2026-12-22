using System.Diagnostics;
using System.IO;

namespace PhoneBridge;

/// <summary>
/// Finds scrcpy (and the adb that ships with it) and runs them, reporting what really
/// happened instead of assuming a started process means success.
/// </summary>
public static class Mirror
{
    /// <summary>The scrcpy.exe to use: the typed path if it exists, else PATH, else where winget puts it.</summary>
    public static string? FindScrcpy(string typed)
    {
        typed = typed.Trim().Trim('"');
        if (typed.Length > 0 && Path.IsPathFullyQualified(typed) && File.Exists(typed)) return typed;

        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
        {
            try
            {
                if (!Path.IsPathFullyQualified(dir.Trim('"'))) continue; // never a folder relative to where Nyx was started
                var p = Path.Combine(dir.Trim('"'), "scrcpy.exe");
                if (File.Exists(p)) return p;
            }
            catch { }
        }

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var link = Path.Combine(local, "Microsoft", "WinGet", "Links", "scrcpy.exe");
        if (File.Exists(link)) return link;
        try
        {
            var pkgs = Path.Combine(local, "Microsoft", "WinGet", "Packages");
            if (Directory.Exists(pkgs))
                foreach (var d in Directory.EnumerateDirectories(pkgs, "Genymobile.scrcpy*"))
                {
                    var hit = Directory.EnumerateFiles(d, "scrcpy.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (hit != null) return hit;
                }
        }
        catch { }
        if (ScrcpyDownload.Installed is { } own) return own; // the copy the Mirror page's Download button got
        // not C:\scrcpy: any account on this PC can make that folder and put its own adb there
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) })
        {
            var p = Path.Combine(root, "scrcpy", "scrcpy.exe");
            if (File.Exists(p)) return p;
            p = Path.Combine(root, "scrcpy.exe");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>
    /// A scrcpy someone unzipped by hand into Downloads or onto the Desktop. Never run on its own:
    /// anything could be in Downloads, so it's only offered, and used once they pick it (Browse).
    /// </summary>
    public static string? LooseScrcpy()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var root in new[] { KnownFolders.Downloads, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) })
            try
            {
                if (!Directory.Exists(root)) continue;
                var hit = Directory.EnumerateDirectories(root, "scrcpy*")
                    .SelectMany(d => new[] { d }.Concat(Directory.EnumerateDirectories(d, "scrcpy*")))
                    .Select(d => Path.Combine(d, "scrcpy.exe"))
                    .Where(p => File.Exists(p) && File.Exists(Path.Combine(Path.GetDirectoryName(p)!, "adb.exe")))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                if (hit != null) return hit;
            }
            catch { }
        return null;
    }

    /// <summary>adb.exe next to scrcpy (the scrcpy download includes it), else the real one behind a winget link.</summary>
    public static string? FindAdb(string scrcpy)
    {
        var dir = Path.GetDirectoryName(scrcpy);
        if (!string.IsNullOrEmpty(dir))
        {
            var p = Path.Combine(dir, "adb.exe");
            if (File.Exists(p)) return p;
        }
        try
        {
            // a winget link is a symlink: look next to the file it points at
            var target = new FileInfo(scrcpy).ResolveLinkTarget(true)?.FullName;
            var tdir = target == null ? null : Path.GetDirectoryName(target);
            if (tdir != null && File.Exists(Path.Combine(tdir, "adb.exe"))) return Path.Combine(tdir, "adb.exe");
        }
        catch { }
        return null;
    }

    public record Result(bool Started, bool Exited, int Code, string Output);

    /// <summary>The first phone attached by USB in `adb devices` output (Wi-Fi ones have ip:port), or null.</summary>
    public static string? UsbSerial(string devicesOutput)
    {
        foreach (var raw in devicesOutput.Split('\n'))
        {
            var parts = raw.Trim().Split('\t', ' ');
            if (parts.Length >= 2 && parts[^1] == "device" && !parts[0].Contains(':') && parts[0].Length > 0
                && parts[0].All(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.'))
                return parts[0];
        }
        return null;
    }

    /// <summary>Whether `adb connect` reached the phone.</summary>
    public static bool Connected(string connectOutput) =>
        connectOutput.Contains("connected to", StringComparison.OrdinalIgnoreCase)
        && !connectOutput.Contains("cannot", StringComparison.OrdinalIgnoreCase)
        && !connectOutput.Contains("failed", StringComparison.OrdinalIgnoreCase);

    /// <summary>From "volume is 0 in range [0..16]" (adb shell cmd media_session volume --get).</summary>
    public static bool MediaVolumeIsZero(string output) =>
        System.Text.RegularExpressions.Regex.IsMatch(output, @"volume is 0 in range");

    /// <summary>
    /// Whether a mirror window is open. A scrcpy left running with no window (its phone went
    /// away mid-start) would otherwise block every new mirror with "already open": it's ended.
    /// </summary>
    static readonly HashSet<int> Started = new();

    public static bool AnyOpen()
    {
        bool open = false;
        foreach (var p in Process.GetProcessesByName("scrcpy"))
        {
            try
            {
                p.Refresh();
                if (p.MainWindowHandle != IntPtr.Zero) open = true;
                else if (DateTime.Now - p.StartTime > TimeSpan.FromSeconds(20))
                {
                    // only one Nyx started: yours may be recording with no window on purpose
                    lock (Started) if (!Started.Contains(p.Id)) continue;
                    p.Kill();
                    Diag.Log("mirror: ended a scrcpy with no window");
                }
                else open = true; // still starting up
            }
            catch { }
            finally { p.Dispose(); }
        }
        return open;
    }

    /// <summary>
    /// Starts a tool with each argument passed separately (never one command string) and waits
    /// up to <paramref name="wait"/>. A mirror window that is still open after the wait is a success.
    /// </summary>
    public static async Task<Result> RunAsync(string file, TimeSpan wait, params string[] args)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (Exception ex) { return new Result(false, true, -1, ex.Message); }
        bool mirror = Path.GetFileNameWithoutExtension(file).Equals("scrcpy", StringComparison.OrdinalIgnoreCase);
        if (mirror) lock (Started) Started.Add(p.Id);

        var output = new System.Text.StringBuilder();
        // adb's own "* daemon not running; starting now" lines on a first run aren't the command's answer
        void Add(string? line) { if (line != null && !line.StartsWith("* daemon")) lock (output) { if (output.Length < 8000) output.AppendLine(line); } }
        p.OutputDataReceived += (_, e) => Add(e.Data);
        p.ErrorDataReceived += (_, e) => Add(e.Data);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using var cts = new CancellationTokenSource(wait);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { }
        bool exited = p.HasExited;
        if (exited) p.WaitForExit(); // flush the output readers
        string text;
        lock (output) text = output.ToString();
        int code = exited ? p.ExitCode : 0;
        if (!exited && !mirror) try { p.Kill(); } catch { } // an adb that never answered isn't left behind
        if (exited || !mirror) p.Dispose();
        return new Result(true, exited, code, text);
    }

    /// <summary>
    /// The "ip:port" Wireless debugging is listening on, from "adb mdns services" output.
    /// Android picks a new port every time Wireless debugging is switched on, so it is looked
    /// up each time instead of remembered. Only an entry for <paramref name="ip"/> counts.
    /// </summary>
    public static string? FindWirelessPort(string mdnsOutput, string ip)
    {
        foreach (var raw in mdnsOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.Contains("_adb-tls-connect._tcp")) continue;
            var m = System.Text.RegularExpressions.Regex.Match(line, @"(\d{1,3}(?:\.\d{1,3}){3}):(\d{1,5})\s*$");
            if (!m.Success || m.Groups[1].Value != ip) continue;
            if (int.TryParse(m.Groups[2].Value, out int port) && port is > 0 and < 65536) return ip + ":" + port;
        }
        return null;
    }

    /// <summary>A pairing port and code as shown on the phone: digits only, so nothing extra can reach adb.</summary>
    public static bool ValidPairing(string port, string code) =>
        int.TryParse(port, out int p) && p is > 0 and < 65536 && port.All(char.IsAsciiDigit) &&
        code.Length == 6 && code.All(char.IsAsciiDigit);

    /// <summary>
    /// Lets Nyx on the phone switch its own laptop-control service on while mirroring (and off
    /// after), so nobody has to find the accessibility switch, which Android 13+ also locks for
    /// apps installed from a file. Needs adb to reach the phone once (USB or Wi-Fi debugging).
    /// Null = done (or Nyx isn't on that phone); otherwise what's in the way, in plain words.
    /// </summary>
    public static async Task<string?> UnlockControlAsync(string adb, string serial)
    {
        const string pkg = "com.amak.phonebridge";
        var has = await RunAsync(adb, TimeSpan.FromSeconds(8), "-s", serial, "shell", "pm", "path", pkg);
        if (!has.Started || !has.Exited) return "The phone didn't answer over adb. Unlock it and check USB debugging is allowed for this laptop.";
        if (!has.Output.Contains("package:"))
        {
            // "pm path" for a missing app just exits 1 with no output; anything printed is adb's own problem
            if (has.Output.Trim().Length > 0 && (has.Code != 0 || has.Output.Contains("error", StringComparison.OrdinalIgnoreCase))) return Explain(has.Output);
            // Nyx isn't on this phone: only scrcpy's own clicks matter, which Xiaomi phones block until one switch is on
            var m = await RunAsync(adb, TimeSpan.FromSeconds(6), "-s", serial, "shell", "getprop", "ro.product.manufacturer");
            return IsXiaomi(m.Output) ? "If clicks don't reach the phone: " + XiaomiSwitch : null;
        }
        var r = await RunAsync(adb, TimeSpan.FromSeconds(10), "-s", serial, "shell", "pm", "grant", pkg, "android.permission.WRITE_SECURE_SETTINGS");
        if (r.Started && r.Exited && r.Code == 0 && r.Output.Trim().Length == 0) return null;
        var maker = await RunAsync(adb, TimeSpan.FromSeconds(6), "-s", serial, "shell", "getprop", "ro.product.manufacturer");
        return GrantProblem(r.Output, maker.Output);
    }

    const string XiaomiSwitch = "One more switch on Xiaomi, Redmi and POCO phones: Developer options > USB debugging (Security settings), on. Then plug the phone in again. Without it Android blocks clicks from the laptop.";

    static bool IsXiaomi(string manufacturer) => manufacturer.Trim().ToLowerInvariant() is "xiaomi" or "redmi" or "poco";

    /// <summary>Why the grant failed, in plain words (Xiaomi phones need one more switch).</summary>
    public static string GrantProblem(string output, string manufacturer)
    {
        if (output.Contains("Unknown permission", StringComparison.OrdinalIgnoreCase) || output.Contains("not a changeable", StringComparison.OrdinalIgnoreCase))
            return "Update Nyx on the phone, then plug it in again.";
        if (KnownProblem(output) is { } known) return known; // unauthorized, no device…: not the phone's switches
        if (IsXiaomi(manufacturer)) return XiaomiSwitch;
        if (output.Contains("SecurityException", StringComparison.Ordinal))
            return "The phone blocked it. In Developer options, turn on any switch named like USB debugging (Security settings) or Disable permission monitoring, then plug the phone in again.";
        return "The phone didn't allow laptop control: " + LastLine(output);
    }

    /// <summary>The line of scrcpy/adb output that best explains a failure, in plain words where we know it.</summary>
    public static string Explain(string output) => KnownProblem(output) ?? LastLine(output);

    /// <summary>A plain-words explanation when the output shows a problem we recognise; null otherwise.</summary>
    public static string? KnownProblem(string output)
    {
        string o = output.ToLowerInvariant();
        if (o.Contains("unauthorized") && o.Contains("connected to"))
            return "Connected over Wi-Fi, but the phone hasn't allowed this laptop yet. Unlock the phone, tap Allow on the debugging question, then press Mirror over Wi-Fi again.";
        if (o.Contains("unauthorized")) return "The phone hasn't allowed this laptop yet. Unlock the phone and tap Allow on the USB debugging question.";
        if (o.Contains("no devices") || o.Contains("could not find any adb device") || o.Contains("device not found"))
            return "No phone found over USB. Plug it in, turn on USB debugging in Developer options, and allow this laptop on the phone.";
        if (o.Contains("more than one")) return "More than one Android device is connected. Unplug the others and try again.";
        if (o.Contains("failed: unable to start pairing") || o.Contains("wrong password") || o.Contains("protocol fault"))
            return "Pairing failed. The code and port change each time: on the phone, tap Pair device with pairing code again and type the new ones.";
        if (o.Contains("connection refused") || o.Contains("failed to connect") || o.Contains("cannot connect"))
            return "The phone refused the Wi-Fi connection. Check Wireless debugging is still on (it switches off when the phone changes Wi-Fi network).";
        if (o.Contains("timed out") || o.Contains("timeout")) return "The phone didn't answer. Check that both are on the same Wi-Fi.";
        return null;
    }

    static string LastLine(string output)
    {
        var last = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0 && (l.StartsWith("ERROR") || l.Contains("error", StringComparison.OrdinalIgnoreCase)))
                   ?? output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
        return last.Length > 220 ? last[..220] + "…" : last;
    }
}
