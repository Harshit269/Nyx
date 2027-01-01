using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace PhoneBridge;

/// <summary>
/// The bridge between the "Nyx: open on phone" browser extension (Chrome, Vivaldi, Edge, Brave)
/// and Nyx. The browser starts Nyx.exe with the extension's address and passes one message on
/// standard input; only the extension with Nyx's own ID is allowed (browsers enforce it via
/// allowed_origins, and Nyx checks again). There's no network port, so web pages can't reach it.
/// </summary>
public static class NativeHost
{
    public const string Name = "com.amak.nyx";
    public const string ExtensionId = "jjhfmkojcgaplemkfilpifoflajiilfj";
    const string Origin = "chrome-extension://" + ExtensionId + "/";
    const int MaxMessage = 64 * 1024;

    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx");

    /// <summary>The unpacked extension, for the browser's Load unpacked.</summary>
    public static string ExtensionDir => Path.Combine(Dir, "browser-extension");

    static readonly string[] BrowserKeys =
    {
        @"Software\Google\Chrome\NativeMessagingHosts",
        @"Software\Vivaldi\NativeMessagingHosts",
        @"Software\Microsoft\Edge\NativeMessagingHosts",
        @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts",
        @"Software\Chromium\NativeMessagingHosts",
    };

    /// <summary>Started by the browser for our extension (and only ours).</summary>
    public static bool IsHostLaunch(string[] args) =>
        args.Any(a => a.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase));

    static bool FromOurExtension(string[] args) =>
        args.Any(a => string.Equals(a.TrimEnd('/') + "/", Origin, StringComparison.OrdinalIgnoreCase));

    /// <summary>One message in, one reply out, then this short-lived Nyx exits.</summary>
    public static void Run(string[] args)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var reply = FromOurExtension(args)
                ? Handle(Read(input), HandToNyx)
                : Reply(false, "Only Nyx's own extension can use this.");
            Write(output, reply);
        }
        catch (Exception ex) { Diag.Log("native host: " + ex.Message); }
    }

    /// <summary>The message rules, kept apart from the pipes so they can be tested.</summary>
    internal static JsonObject Handle(JsonObject? msg, Func<string, string?> send)
    {
        if (msg?["t"]?.ToString() != "open_url") return Reply(false, "Nyx didn't understand that.");
        var u = LinkOpen.Safe(msg["url"]?.ToString());
        if (u == null) return Reply(false, "Only web pages (http or https) can be opened on the phone.");
        var problem = send(u.AbsoluteUri);
        return problem == null ? Reply(true, "Sent to your phone") : Reply(false, problem);
    }

    static JsonObject Reply(bool ok, string msg) => new() { ["ok"] = ok, ["msg"] = msg };

    /// <summary>Gives the link to the running Nyx, or starts Nyx with it. Null when it worked.</summary>
    static string? HandToNyx(string url)
    {
        if (SendQueue.HandOver(Array.Empty<string>(), url)) return null;
        try
        {
            Process.Start(new ProcessStartInfo(LaunchPath()) { UseShellExecute = false, ArgumentList = { "--send-link", url } });
            return null;
        }
        catch { return "Nyx isn't running. Open Nyx, then try again."; }
    }

    internal static JsonObject? Read(Stream s)
    {
        var len = new byte[4];
        if (s.ReadAtLeast(len, 4, throwOnEndOfStream: false) < 4) return null;
        int n = BitConverter.ToInt32(len, 0);
        if (n <= 0 || n > MaxMessage) return null;
        var body = new byte[n];
        if (s.ReadAtLeast(body, n, throwOnEndOfStream: false) < n) return null;
        try { return JsonNode.Parse(body) as JsonObject; } catch { return null; }
    }

    internal static void Write(Stream s, JsonObject reply)
    {
        var body = Encoding.UTF8.GetBytes(reply.ToJsonString());
        s.Write(BitConverter.GetBytes(body.Length));
        s.Write(body);
        s.Flush();
    }

    /// <summary>
    /// The exe browsers should start. The installed app's own folder can't be run directly
    /// by other programs, so it's reached through its "Nyx.exe" alias.
    /// </summary>
    static string LaunchPath()
    {
        var exe = Environment.ProcessPath ?? "Nyx.exe";
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "WindowsApps", "Nyx.exe");
        return exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) && File.Exists(alias) ? alias : exe;
    }

    /// <summary>
    /// Unpacks the extension and tells the browsers where Nyx is (per-user registry, no admin).
    /// Done at every start, so the paths stay right after an update.
    /// </summary>
    public static bool Register()
    {
        try
        {
            Directory.CreateDirectory(ExtensionDir);
            var asm = typeof(NativeHost).Assembly;
            foreach (var res in asm.GetManifestResourceNames().Where(r => r.StartsWith("browser/", StringComparison.Ordinal)))
            {
                var rel = res["browser/".Length..].Replace('\\', '/');
                if (rel.Contains("..")) continue;
                var path = Path.Combine(ExtensionDir, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var from = asm.GetManifestResourceStream(res)!;
                using var to = File.Create(path);
                from.CopyTo(to);
            }

            var manifest = Path.Combine(Dir, "nyx-browser-host.json");
            File.WriteAllText(manifest, new JsonObject
            {
                ["name"] = Name,
                ["description"] = "Nyx: open on phone",
                ["path"] = LaunchPath(),
                ["type"] = "stdio",
                ["allowed_origins"] = new JsonArray(Origin),
            }.ToJsonString());

            foreach (var key in BrowserKeys)
            {
                using var k = Registry.CurrentUser.CreateSubKey(key + @"\" + Name);
                k?.SetValue("", manifest);
            }
            return true;
        }
        catch (Exception ex) { Diag.Log("browser setup: " + ex.Message); return false; }
    }

    /// <summary>Takes Nyx out of the browsers again.</summary>
    public static void Unregister()
    {
        foreach (var key in BrowserKeys)
            try { Registry.CurrentUser.DeleteSubKeyTree(key + @"\" + Name, throwOnMissingSubKey: false); } catch { }
    }
}
