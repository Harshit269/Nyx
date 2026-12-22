using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PhoneBridge;

/// <summary>A published Nyx release with the laptop download.</summary>
public sealed record NyxRelease(Version Version, string Page, string Url, long Size, string Sha256);

/// <summary>
/// Looks on GitHub, about once a day, for a newer Nyx. The question carries nothing about you or
/// your phone. A download is only used when it's from Nyx's own release page and its size and
/// SHA-256 match what GitHub lists; it then takes the place of the exe you're running, so no old
/// copy is left behind. Nothing is installed until you press Update.
/// </summary>
public static class Updates
{
    const string Repo = "Harshit269/Nyx";
    const string Api = "https://api.github.com/repos/" + Repo + "/releases/latest";
    internal const string Releases = "https://github.com/" + Repo + "/releases/";
    internal const string Asset = "Nyx-windows-x64.exe";
    const long MaxSize = 400_000_000;

    public static Version Current { get; } = Three(typeof(Updates).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>The one-file download (not the installed package or a build folder): it can replace itself.</summary>
    public static bool IsReleaseExe { get; } = !HandsFree.IsInstalledApp && string.IsNullOrEmpty(AssemblyPath());

#pragma warning disable IL3000 // empty inside a single-file exe: that's the point
    static string AssemblyPath() => typeof(Updates).Assembly.Location;
#pragma warning restore IL3000

    internal static Version Three(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>"v1.6.0" or "1.6" as a version; null for anything else.</summary>
    internal static Version? Tag(string? tag)
    {
        var m = Regex.Match(tag ?? "", @"^v?(\d{1,4})\.(\d{1,4})(?:\.(\d{1,4}))?$");
        return !m.Success ? null : new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value),
            m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    /// <summary>GitHub's answer, or null when there's no finished release with a checked download in it.</summary>
    internal static NyxRelease? Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            if (o["draft"]?.GetValue<bool>() == true || o["prerelease"]?.GetValue<bool>() == true) return null;
            var tag = o["tag_name"]?.ToString() ?? "";
            if (Tag(tag) is not { } version) return null;
            foreach (var a in (o["assets"] as JsonArray ?? new()).OfType<JsonObject>())
            {
                if (a["name"]?.ToString() != Asset || a["state"]?.ToString() != "uploaded") continue;
                long size = a["size"]?.GetValue<long>() ?? 0;
                var hash = Regex.Match(a["digest"]?.ToString() ?? "", "^sha256:([0-9a-fA-F]{64})$");
                var url = Releases + "download/" + tag + "/" + Asset;
                if (size is <= 0 or > MaxSize || !hash.Success || a["browser_download_url"]?.ToString() != url) return null;
                return new NyxRelease(version, Releases + "tag/" + tag, url, size, hash.Groups[1].Value.ToLowerInvariant());
            }
        }
        catch { }
        return null; // the release is there but its download isn't (still being built)
    }

    public static bool Newer(NyxRelease r) => r.Version > Current;

    static HttpClient Http(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Nyx"); // GitHub requires a name; nothing else is sent
        return h;
    }

    public static async Task<NyxRelease?> CheckAsync()
    {
        using var http = Http(TimeSpan.FromSeconds(20));
        http.MaxResponseContentBufferSize = 1_000_000;
        return Parse(await http.GetStringAsync(Api));
    }

    public static async Task DownloadAsync(NyxRelease r, string to, IProgress<double>? progress, CancellationToken ct = default)
    {
        using var http = Http(TimeSpan.FromMinutes(20));
        using var res = await http.GetAsync(r.Url, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        await using var body = new IdleTimeoutStream(await res.Content.ReadAsStreamAsync(ct), TimeSpan.FromSeconds(60));
        await SaveAsync(body, r.Size, r.Sha256, to, progress, ct);
    }

    /// <summary>Saves it only if its size and SHA-256 are right; otherwise nothing is left behind.</summary>
    internal static async Task SaveAsync(Stream body, long size, string sha256, string to, IProgress<double>? progress, CancellationToken ct = default)
    {
        bool ok = false;
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var f = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var buf = new byte[128 * 1024];
                long got = 0;
                int n;
                while ((n = await body.ReadAsync(buf, ct)) > 0)
                {
                    got += n;
                    if (got > size) throw new InvalidDataException("The download was bigger than it should be, so Nyx threw it away.");
                    sha.AppendData(buf, 0, n);
                    await f.WriteAsync(buf.AsMemory(0, n), ct);
                    progress?.Report((double)got / size);
                }
                if (got != size) throw new InvalidDataException("The download stopped early. Try again.");
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download doesn't match Nyx's release, so Nyx threw it away.");
            ok = true;
        }
        finally
        {
            if (!ok) try { File.Delete(to); } catch { }
        }
    }

    // ------------------------------------------------------------------ taking the old one's place

    internal static string OldOf(string exe) => exe + ".old";
    const string TempStart = ".nyx-update-";
    public static string TempFor(string exe) =>
        Path.Combine(Path.GetDirectoryName(exe)!, TempStart + Guid.NewGuid().ToString("N")[..8] + ".tmp");

    /// <summary>Puts the new exe where the running one is (Windows lets a running exe be renamed). All or nothing.</summary>
    internal static void Swap(string exe, string fresh)
    {
        var old = OldOf(exe);
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);
        try { File.Move(fresh, exe); }
        catch { File.Move(old, exe); throw; }
    }

    internal static void SwapBack(string exe)
    {
        var old = OldOf(exe);
        if (!File.Exists(old)) return;
        if (File.Exists(exe)) File.Delete(exe);
        File.Move(old, exe);
    }

    /// <summary>Removes what an update left: the old exe, or a download that never finished.</summary>
    internal static void CleanUp(string exe)
    {
        try { File.Delete(OldOf(exe)); } catch { }
        try
        {
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, TempStart + "*.tmp")) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    /// <summary>Started by the version this one replaced: let it finish closing, then clear it away.</summary>
    public static async Task AfterUpdateAsync(string[] args)
    {
        int i = Array.IndexOf(args, "--after-update");
        if (i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out int pid))
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await p.WaitForExitAsync(cts.Token);
            }
            catch { } // already gone
        }
    }

    /// <summary>
    /// A newer download opened while an older Nyx sits in the tray: the older one is closed, so the
    /// newer one really opens. True when an older one was closed.
    /// </summary>
    public static async Task<bool> CloseOlderAsync(Action askToQuit)
    {
        if (!IsReleaseExe) return false;
        bool any = false;
        using var me = Process.GetCurrentProcess();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == me.Id || p.SessionId != me.SessionId || !p.ProcessName.StartsWith("Nyx", StringComparison.OrdinalIgnoreCase)) continue;
                    var info = p.MainModule?.FileVersionInfo;
                    if (info?.ProductName != "Nyx" || !Version.TryParse(info.FileVersion, out var v) || Three(v) >= Current) continue;
                    askToQuit();
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    try { await p.WaitForExitAsync(cts.Token); }
                    catch (OperationCanceledException) { p.Kill(); await p.WaitForExitAsync(); } // 1.4.1 and before can't be asked
                    any = true;
                }
                catch { }
            }
        }
        return any;
    }
}
