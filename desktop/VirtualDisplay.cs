using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PhoneBridge;

/// <summary>
/// Sets up the extra display the second screen needs, in one press: gets the free, open-source
/// Virtual Display Driver straight from its official GitHub release (one fixed version, checked
/// against the size and SHA-256 written here), then installs it with one Windows prompt.
/// Installing a driver needs admin rights, so that part runs in a second copy of Nyx that
/// Windows starts elevated; it checks the download again itself before using it.
/// </summary>
public static class VirtualDisplay
{
    // to move to a newer driver: change these together (GitHub lists each file's sha256)
    public const string Version = "26.12.3";
    record Pack(string Url, long Size, string Sha256);
    static readonly Pack X64 = new(
        "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-x64.Driver.Only.zip",
        189_381, "9238068c6288e05445381e7bfb111d71e1a554d44f5f9293d5156d181c83c066");
    static readonly Pack Arm64 = new(
        "https://github.com/VirtualDrivers/Virtual-Display-Driver/releases/download/26.12.3/VirtualDisplayDriver-ARM64.Driver.Only.zip",
        186_428, "7cab01391c58219fd37d04d01114a1f9b55241c321b3b0b074ffbaa3868c2274");
    static Pack ForThisPc => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? Arm64 : X64;

    public const string Arg = "--install-display";
    const string FallbackHwid = @"Root\MttVDD";
    static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

    static string ZipPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Nyx", "vdd", "vdd-" + Version + ".zip");

    /// <summary>Downloads (if needed), then asks Windows to install. Null = installed; otherwise what went wrong, in plain words.</summary>
    public static async Task<string?> SetUpAsync(IProgress<string>? say, CancellationToken ct = default)
    {
        var pack = ForThisPc;
        try
        {
            if (!Matches(ZipPath, pack))
            {
                say?.Report("Downloading the virtual display from its official GitHub page…");
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Nyx");
                using var dl = CancellationTokenSource.CreateLinkedTokenSource(ct);
                dl.CancelAfter(TimeSpan.FromMinutes(3)); // the whole download, body included
                using var res = await http.GetAsync(pack.Url, HttpCompletionOption.ResponseHeadersRead, dl.Token);
                res.EnsureSuccessStatusCode();
                await using var body = await res.Content.ReadAsStreamAsync(dl.Token);
                await SaveCheckedAsync(body, pack.Size, pack.Sha256, ZipPath, dl.Token);
            }
        }
        catch (HttpRequestException) { return "Couldn't reach GitHub. Check the internet connection, then press Get the virtual display again."; }
        catch (OperationCanceledException) { return "The download took too long. Press Get the virtual display to try again."; }
        catch (InvalidDataException ex) { return ex.Message; }
        catch (Exception ex) { return "Couldn't download the virtual display: " + ex.Message; }

        say?.Report("Installing… Windows asks first: tap Yes (and Install, if it asks about the driver).");
        var (code, problem) = await AdminSetup.RunAsync(TimeSpan.FromMinutes(10), Arg, ZipPath);
        if (problem != null) return problem;
        Diag.Log("vdd: installer finished with " + code);
        return code switch
        {
            0 or 3 => null,
            1 => "The download isn't the official driver, so Nyx didn't install it. Press the button to try again.",
            6 => "Windows refused the driver (" + AdminSetup.LastReason() + "). If it asked about the driver, press Install; otherwise restart the laptop and try again.",
            _ => "Windows couldn't install the driver (" + AdminSetup.LastReason() + "). Restart the laptop and try again."
        };
    }

    static bool Matches(string file, Pack pack)
    {
        try
        {
            var f = new FileInfo(file);
            if (!f.Exists || f.Length != pack.Size) return false;
            using var s = f.OpenRead();
            return Convert.ToHexString(SHA256.HashData(s)).Equals(pack.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Saves the download only if its size and SHA-256 are exactly the expected ones.</summary>
    internal static async Task SaveCheckedAsync(Stream source, long size, string sha256, string file, CancellationToken ct = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var part = file + ".part";
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var to = File.Create(part))
            {
                var buf = new byte[64 * 1024];
                long got = 0;
                int n;
                while ((n = await source.ReadAsync(buf, ct)) > 0)
                {
                    got += n;
                    if (got > size) throw new InvalidDataException("The download was bigger than it should be, so Nyx threw it away.");
                    sha.AppendData(buf, 0, n);
                    await to.WriteAsync(buf.AsMemory(0, n), ct);
                }
                if (got != size) throw new InvalidDataException("The download stopped early. Try again.");
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The download isn't the official driver, so Nyx threw it away.");
            File.Move(part, file, true);
        }
        finally { try { File.Delete(part); } catch { } }
    }

    // ------------------------------------------------------------ the elevated part

    /// <summary>
    /// Runs in the copy of Nyx that Windows started as admin. 0 = installed, 3 = installed but
    /// Windows wants a restart, 1 = the file isn't the official one, 2 = Windows refused.
    /// </summary>
    public static int RunElevated(string zip)
    {
        string step = "check";
        try
        {
            var pack = ForThisPc;
            var bytes = AdminSetup.ReadIfMatches(zip, pack.Size, pack.Sha256);
            if (bytes == null) return AdminSetup.Log(1, "display: the file isn't the official one");
            step = "unpack";
            var dir = AdminSetup.UnpackLocked(bytes, "vdd");
            var inf = Directory.EnumerateFiles(dir, "*.inf", SearchOption.AllDirectories)
                .OrderByDescending(f => Path.GetFileName(f).Contains("vdd", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (inf == null) return AdminSetup.Log(4, "display: no .inf in the download");
            step = "settings";
            WriteSettings(Directory.EnumerateFiles(dir, "vdd_settings.xml", SearchOption.AllDirectories).FirstOrDefault());
            string hwid = HardwareId(File.ReadAllText(inf)) ?? FallbackHwid;
            step = "device";
            if (!DeviceExists(hwid) && !CreateRootDevice(hwid, out int err)) return AdminSetup.Log(5, "display: couldn't add the device, error " + err);
            step = "driver";
            if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hwid, inf, 1 /* INSTALLFLAG_FORCE */, out bool reboot))
                return AdminSetup.Log(6, "Windows refused the driver, error " + Marshal.GetLastWin32Error());
            AdminSetup.Log(reboot ? 3 : 0, reboot ? "display: installed, restart wanted" : "display: installed");
            return reboot ? 3 : 0;
        }
        catch (Exception ex) { return AdminSetup.Log(2, "display, " + step + ": " + ex.GetType().Name + ": " + ex.Message); }
    }

    /// <summary>The root-enumerated hardware id an INF installs on ("Root\MttVDD"), or null.</summary>
    internal static string? HardwareId(string inf)
    {
        var m = Regex.Match(inf, @"=\s*[^,\r\n]+,\s*(Root\\[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The driver reads C:\VirtualDisplayDriver\vdd_settings.xml: one display, with phone-shaped sizes added.</summary>
    static void WriteSettings(string? shipped)
    {
        const string dir = @"C:\VirtualDisplayDriver";
        var file = Path.Combine(dir, "vdd_settings.xml");
        if (File.Exists(file)) return; // set up before: theirs stays as it is
        Directory.CreateDirectory(dir);
        string xml = shipped != null && File.Exists(shipped) ? File.ReadAllText(shipped) : DefaultSettings;
        File.WriteAllText(file, WithPhoneSizes(xml), new UTF8Encoding(false));
    }

    /// <summary>Adds the phone shapes (20:9) to a settings file's sizes, once.</summary>
    internal static string WithPhoneSizes(string xml)
    {
        int end = xml.IndexOf("</resolutions>", StringComparison.OrdinalIgnoreCase);
        if (end < 0) return xml;
        var add = new StringBuilder();
        foreach (var (w, h) in new[] { (2400, 1080), (1600, 720) })
            if (!Regex.IsMatch(xml, $@"<width>\s*{w}\s*</width>\s*<height>\s*{h}\s*</height>"))
                add.Append($"        <resolution>\n            <width>{w}</width>\n            <height>{h}</height>\n            <refresh_rate>60</refresh_rate>\n        </resolution>\n");
        return xml.Insert(end, add.ToString());
    }

    const string DefaultSettings = """
        <?xml version='1.0' encoding='utf-8'?>
        <vdd_settings>
            <monitors>
                <count>1</count>
            </monitors>
            <gpu>
                <friendlyname>default</friendlyname>
            </gpu>
            <resolutions>
                <resolution>
                    <width>1920</width>
                    <height>1080</height>
                    <refresh_rate>60</refresh_rate>
                </resolution>
            </resolutions>
        </vdd_settings>
        """;

    // SetupAPI: what "devcon install" does, so no extra tool is needed

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwnd);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiGetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int prop, out int type, byte[]? buf, int size, out int needed);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool SetupDiCreateDeviceInfoW(IntPtr set, string name, ref Guid classGuid, string? desc, IntPtr hwnd, int flags, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr set, ref SP_DEVINFO_DATA data, int prop, byte[] buf, int size);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiCallClassInstaller(int fn, IntPtr set, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("newdev.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwnd, string hwid, string inf, int flags, out bool reboot);

    const int SPDRP_HARDWAREID = 1, DICD_GENERATE_ID = 1, DIF_REGISTERDEVICE = 0x19;

    /// <summary>
    /// Whether a display device with this id is present, so a second isn't added. Only present
    /// ones count: one removed earlier leaves an entry behind that drivers can't be installed on.
    /// </summary>
    static bool DeviceExists(string hwid)
    {
        var cls = DisplayClass;
        var set = SetupDiGetClassDevsW(ref cls, IntPtr.Zero, IntPtr.Zero, 0x2 /* DIGCF_PRESENT */);
        if (set == new IntPtr(-1)) return false;
        try
        {
            var d = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref d); i++)
            {
                var buf = new byte[2048];
                if (!SetupDiGetDeviceRegistryPropertyW(set, ref d, SPDRP_HARDWAREID, out _, buf, buf.Length, out _)) continue;
                var ids = Encoding.Unicode.GetString(buf).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                if (ids.Any(x => x.Equals(hwid, StringComparison.OrdinalIgnoreCase))) return true;
            }
            return false;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>Adds the device ("devcon install"). <paramref name="err"/> is Windows' error, taken before clean-up can reset it.</summary>
    static bool CreateRootDevice(string hwid, out int err)
    {
        err = 0;
        var cls = DisplayClass;
        var set = SetupDiCreateDeviceInfoList(ref cls, IntPtr.Zero);
        if (set == new IntPtr(-1)) { err = Marshal.GetLastWin32Error(); return false; }
        try
        {
            var d = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
            var ids = Encoding.Unicode.GetBytes(hwid + "\0\0");
            bool ok = SetupDiCreateDeviceInfoW(set, "Display", ref cls, null, IntPtr.Zero, DICD_GENERATE_ID, ref d)
                      && SetupDiSetDeviceRegistryPropertyW(set, ref d, SPDRP_HARDWAREID, ids, ids.Length)
                      && SetupDiCallClassInstaller(DIF_REGISTERDEVICE, set, ref d);
            if (!ok) err = Marshal.GetLastWin32Error();
            return ok;
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }
}
