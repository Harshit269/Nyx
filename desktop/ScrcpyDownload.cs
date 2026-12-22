using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;

namespace PhoneBridge;

/// <summary>
/// Gets scrcpy (and the adb that comes with it) straight from its official GitHub release when
/// you press Download on the Mirror page. One fixed version, whose size and SHA-256 are written
/// here: anything else is thrown away unopened, so a tampered download never runs. No admin
/// rights, and nothing is downloaded unless you press the button.
/// </summary>
public static class ScrcpyDownload
{
    // to move to a newer scrcpy: change these four together (GitHub lists each file's sha256)
    public const string Version = "5.0.1";
    public const string Url = "https://github.com/Genymobile/scrcpy/releases/download/v5.0.1/scrcpy-win64-v5.0.1.zip";
    public const long Size = 11_264_634;
    public const string Sha256 = "b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5";

    static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx", "scrcpy");

    static string Folder => Path.Combine(Root, "v" + Version);

    /// <summary>Nyx's own copy, or null when it hasn't been downloaded.</summary>
    public static string? Installed => ExeIn(Folder);

    static string? ExeIn(string folder)
    {
        var exe = Path.Combine(folder, "scrcpy.exe");
        return File.Exists(exe) && File.Exists(Path.Combine(folder, "adb.exe")) ? exe : null;
    }

    /// <summary>Downloads, checks and unpacks it. Progress runs 0..1. Throws with a readable message.</summary>
    public static async Task InstallAsync(IProgress<double>? progress, CancellationToken ct = default)
    {
        if (Installed != null) return;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Nyx");
        using var res = await http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, ct);
        res.EnsureSuccessStatusCode();
        await using var body = new IdleTimeoutStream(await res.Content.ReadAsStreamAsync(ct), TimeSpan.FromSeconds(60));
        await InstallFromAsync(body, Size, Sha256, Folder, progress, ct);
    }

    /// <summary>The download rules, apart from the network so they can be tested.</summary>
    internal static async Task InstallFromAsync(Stream source, long size, string sha256, string folder,
        IProgress<double>? progress, CancellationToken ct = default)
    {
        var parent = Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(parent);
        var work = Path.Combine(parent, ".new-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var zip = Path.Combine(work, "scrcpy.zip");
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var to = File.Create(zip))
            {
                var buf = new byte[128 * 1024];
                long got = 0;
                int n;
                while ((n = await source.ReadAsync(buf, ct)) > 0)
                {
                    got += n;
                    if (got > size) throw new InvalidDataException("The download was bigger than it should be, so Nyx threw it away.");
                    sha.AppendData(buf, 0, n);
                    await to.WriteAsync(buf.AsMemory(0, n), ct);
                    progress?.Report((double)got / size);
                }
                if (got != size) throw new InvalidDataException("The download stopped early. Try again.");
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download isn't the official scrcpy file, so Nyx threw it away.");

            var open = Path.Combine(work, "open");
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, open), ct); // refuses entries that point outside
            // the zip holds one folder, scrcpy-win64-v5.0.1
            var inner = ExeIn(open) != null ? open : Directory.EnumerateDirectories(open).FirstOrDefault(d => ExeIn(d) != null);
            if (inner == null) throw new InvalidDataException("scrcpy wasn't inside the download.");
            if (Directory.Exists(folder)) Directory.Delete(folder, true); // left half-done: it has no scrcpy.exe or adb.exe
            Directory.Move(inner, folder);
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
