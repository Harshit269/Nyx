using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace PhoneBridge;

/// <summary>
/// The two free extras calls need, set up in one press each, only when you press the button:
/// VB-Audio Virtual Cable (the microphone the call picks) and OBS Studio's virtual camera (the
/// camera the call picks). Each comes from its maker: VB-Cable from vb-audio.com, run only when
/// Windows confirms the installer is validly signed by VB-Audio; OBS through winget, Windows'
/// own installer, which checks the download itself. Windows asks before either installs.
/// </summary>
public static class CallDrivers
{
    // ------------------------------------------------------------ VB-Cable

    // to move to a newer pack: change these three together (and check its installer is still VB-Audio's)
    public const string CableUrl = "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip";
    const long CableSize = 1_324_680;
    const string CableSha256 = "BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90";
    const long CableMax = 20 * 1024 * 1024;

    static string CableDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx", "vbcable");

    /// <summary>Downloads, checks and runs VB-Cable's installer. Null = it ran; otherwise what went wrong.</summary>
    public static async Task<string?> SetUpCableAsync(IProgress<string>? say, bool quiet = true, CancellationToken ct = default)
    {
        var zip = Path.Combine(CableDir, "pack.zip");
        try
        {
            say?.Report("Downloading VB-Cable from vb-audio.com…");
            Directory.CreateDirectory(CableDir);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Nyx");
            using var dl = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dl.CancelAfter(TimeSpan.FromMinutes(3)); // the whole download, body included
            using var res = await http.GetAsync(CableUrl, HttpCompletionOption.ResponseHeadersRead, dl.Token);
            res.EnsureSuccessStatusCode();
            if (res.Content.Headers.ContentLength > CableMax) return "The download was bigger than VB-Cable should be, so Nyx stopped.";
            await using var body = await res.Content.ReadAsStreamAsync(dl.Token);
            await using (var to = File.Create(zip))
            {
                var buf = new byte[64 * 1024];
                long got = 0;
                int n;
                while ((n = await body.ReadAsync(buf, dl.Token)) > 0)
                {
                    if ((got += n) > CableMax) return "The download was bigger than VB-Cable should be, so Nyx stopped.";
                    await to.WriteAsync(buf.AsMemory(0, n), dl.Token);
                }
            }
        }
        catch (HttpRequestException) { return "Couldn't reach vb-audio.com. Check the internet connection, then press Get VB-Cable again."; }
        catch (OperationCanceledException) { return "The download took too long. Press Get VB-Cable to try again."; }
        catch (Exception ex) { Diag.Log("vbcable: " + ex); return "Couldn't download VB-Cable: " + ErrorText.Plain(ex); }

        if (AdminSetup.ReadIfMatches(zip, CableSize, CableSha256) == null)
            return "The download isn't the VB-Cable pack Nyx knows (VB-Audio may have updated it), so Nyx didn't install it. Get it from vb-audio.com/Cable instead.";
        say?.Report(quiet ? "Installing… Windows asks first: click Yes."
                          : "Windows asks first: click Yes. Then press Install Driver in VB-Cable's window.");
        // the admin copy of Nyx checks the installer's signature and runs it from a locked folder
        var (code, problem) = await AdminSetup.RunAsync(TimeSpan.FromMinutes(10), CableArg, zip, quiet ? "quiet" : "window");
        try { File.Delete(zip); } catch { }
        if (problem != null) return problem;
        Diag.Log("vbcable: installer finished with " + code);
        return code switch
        {
            0 => null,
            1 => "The VB-Cable download didn't pass Nyx's checks, so Nyx didn't run it. Press Get VB-Cable to try again.",
            4 => "VB-Cable's installer wasn't in the download.",
            _ => "VB-Cable's installer didn't finish (" + AdminSetup.LastReason() + "). Restart the laptop and try again."
        };
    }

    public const string CableArg = "--install-cable";

    /// <summary>In the admin copy: 0 = installed, 1 = not signed by VB-Audio, 4 = no installer, 7 = it failed, 2 = Nyx failed.</summary>
    public static int RunCableElevated(string zip, bool quiet)
    {
        try
        {
            var bytes = AdminSetup.ReadIfMatches(zip, CableSize, CableSha256);
            if (bytes == null) return AdminSetup.Log(1, "vb-cable: the download isn't the expected VB-Cable pack");
            var dir = AdminSetup.UnpackLocked(bytes, "vbcable");
            string exe = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "VBCABLE_Setup_ARM64.exe" : "VBCABLE_Setup_x64.exe";
            var setup = Directory.EnumerateFiles(dir, exe, SearchOption.AllDirectories).FirstOrDefault()
                        ?? Directory.EnumerateFiles(dir, "VBCABLE_Setup_x64.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (setup == null) return AdminSetup.Log(4, "vb-cable: no installer in the download");
            if (!IsVbAudio(setup)) return AdminSetup.Log(1, "vb-cable: installer not signed by VB-Audio");
            var psi = new ProcessStartInfo(setup) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(setup)! };
            if (quiet) { psi.ArgumentList.Add("-i"); psi.ArgumentList.Add("-h"); } // install without its own window
            using var p = Process.Start(psi);
            if (p == null) return AdminSetup.Log(7, "vb-cable: installer didn't start");
            if (!p.WaitForExit(TimeSpan.FromMinutes(9))) return AdminSetup.Log(7, "vb-cable: installer still running after 9 minutes");
            return p.ExitCode == 0 ? AdminSetup.Log(0, "vb-cable: installed") : AdminSetup.Log(7, "vb-cable: installer exit code " + p.ExitCode);
        }
        catch (Exception ex) { return AdminSetup.Log(2, "vb-cable: " + ex.GetType().Name + ": " + ex.Message); }
    }

    // ------------------------------------------------------------ OBS virtual camera

    const string ObsId = "OBSProject.OBSStudio";

    /// <summary>Installs OBS Studio with winget (it adds the virtual camera). Null = done.</summary>
    public static async Task<string?> SetUpObsAsync(IProgress<string>? say, CancellationToken ct = default)
    {
        if (!VirtualCam.Installed && FindObsCamera() is null)
        {
            say?.Report("Downloading and installing OBS Studio (about 150 MB). Windows asks first: click Yes.");
            var problem = await WingetAsync(ObsId, "OBS", "Get OBS", ct);
            if (problem != null && FindObsCamera() is null && !VirtualCam.Installed) return problem; // already there counts as done
        }
        if (VirtualCam.Installed) return null;

        // OBS is there but its camera isn't registered with Windows yet: do what OBS's own Start Virtual Camera does once
        var dll = FindObsCamera();
        if (dll == null) return "OBS is installed, but its virtual camera wasn't found. Open OBS once, press Start Virtual Camera, then come back.";
        say?.Report("Switching on OBS's virtual camera… Windows asks first: click Yes.");
        var regsvr = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "regsvr32.exe");
        var r = await RunAsAdminAsync(regsvr, ct, "/s", dll);
        Diag.Log("obs: camera registered: " + (r ?? "ok"));
        return r ?? (VirtualCam.Installed ? null : "OBS is installed, but Windows didn't add its camera. Restart the laptop and try again.");
    }

    // ------------------------------------------------------------ controller driver

    /// <summary>Installs ViGEmBus (games see the phone as an Xbox or PS4 controller) with winget. Null = done.</summary>
    public static async Task<string?> SetUpPadDriverAsync(IProgress<string>? say, CancellationToken ct = default)
    {
        if (ViGEmPort.Installed()) return null;
        say?.Report("Downloading and installing the ViGEmBus driver. Windows asks first: click Yes.");
        var problem = await WingetAsync("ViGEm.ViGEmBus", "the controller driver", "Get the controller driver", ct);
        if (ViGEmPort.Installed()) return null;
        return problem ?? "The driver is installed. Restart the laptop so Windows starts it, then come back.";
    }

    /// <summary>
    /// Installs a package with winget, Windows' own installer (it checks each download against
    /// the hash its catalogue lists). Null = installed (or already there); otherwise why not.
    /// </summary>
    static async Task<string?> WingetAsync(string id, string what, string button, CancellationToken ct)
    {
        var winget = FindWinget();
        if (winget == null) return "This Windows has no winget (App Installer) to install " + what + " with. Install App Installer from the Microsoft Store, then press " + button + " again.";
        var psi = new ProcessStartInfo(winget) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "install", "--id", id, "--exact", "--source", "winget", "--silent",
                                  "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity" })
            psi.ArgumentList.Add(a);
        Process? p = null;
        try
        {
            p = Process.Start(psi);
            if (p == null) return "Windows didn't start winget.";
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(20)); // covers the output too: an installer can keep winget's pipes open
            var outTask = p.StandardOutput.ReadToEndAsync(limit.Token);
            var errTask = p.StandardError.ReadToEndAsync(limit.Token);
            await p.WaitForExitAsync(limit.Token);
            string text = await outTask + await errTask;
            int code = p.ExitCode;
            Diag.Log("winget " + id + ": exit 0x" + code.ToString("X8") + ": " + Last(text));
            // winget's own codes (the words it prints change with Windows' language)
            if (code == 0 || code == unchecked((int)0x8A150061) /* already installed */ || code == unchecked((int)0x8A15002B) /* nothing newer */
                || code == unchecked((int)0x8A150109) || code == unchecked((int)0x8A15010A) /* installed, restart wanted */
                || text.Contains("already installed", StringComparison.OrdinalIgnoreCase)) return null;
            if (code == unchecked((int)0x8A150014) || code == unchecked((int)0x8A15000F) || code == unchecked((int)0x8A150044)
                || ((uint)code & 0xFFFF0000u) == 0x80070000u && ((uint)code & 0xFFFFu) is 0x2EE7u or 0x2EFDu or 0x2EE2u)
                return "winget couldn't reach its catalogue. Check the internet connection, then press " + button + " again.";
            if (text.Contains("1223") || text.Contains("cancel", StringComparison.OrdinalIgnoreCase))
                return "Windows' question was answered No, so " + what + " wasn't installed. Press " + button + " again and click Yes.";
            return "winget couldn't install " + what + " (0x" + code.ToString("X8") + "): " + Last(text);
        }
        catch (OperationCanceledException)
        {
            try { p?.Kill(true); } catch { } // not left installing in the background
            return "Installing " + what + " took too long. Press " + button + " to try again.";
        }
        catch (Exception ex) { Diag.Log("winget: " + ex); return "Couldn't start winget: " + ErrorText.Plain(ex); }
        finally { p?.Dispose(); }
    }

    /// <summary>OBS's camera module, where OBS installs it.</summary>
    static string? FindObsCamera()
    {
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var p = Path.Combine(root, "obs-studio", "data", "obs-plugins", "win-dshow", "obs-virtualcam-module64.dll");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    static string? FindWinget()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        return File.Exists(p) ? p : null;
    }

    static string Last(string text)
    {
        var line = text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 2) ?? "";
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    // ------------------------------------------------------------ shared

    /// <summary>Runs a program as admin (Windows asks). Null = finished with 0; otherwise why not.</summary>
    static async Task<string?> RunAsAdminAsync(string exe, CancellationToken ct, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas", WorkingDirectory = Path.GetDirectoryName(exe)! };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi);
            if (p == null) return "Windows didn't start the installer.";
            await p.WaitForExitAsync(ct);
            return p.ExitCode == 0 ? null : "The installer stopped with code " + p.ExitCode + ". Restart the laptop and try again.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return "Windows' question was answered No, so nothing was installed. Press the button again and click Yes."; }
        catch (Exception ex) { Diag.Log("installer: " + ex); return "Couldn't start the installer: " + ErrorText.Plain(ex); }
    }

    /// <summary>
    /// VB-Audio's own signature: Windows trusts it, and the certificate is the one VB-Audio signs
    /// with (its owner's registered business, by name and French company number), not merely
    /// any certificate with a similar name.
    /// </summary>
    public static bool IsVbAudio(string file) => SignedWhere(file, subject =>
        subject.Contains("CN=BUREL VINCENT", StringComparison.Ordinal) && subject.Contains("SERIALNUMBER=423 734 177", StringComparison.Ordinal) &&
        subject.Contains("C=FR", StringComparison.Ordinal));

    static bool SignedWhere(string file, Func<string, bool> subjectOk)
    {
        if (!Trusted(file)) return false;
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return subjectOk(cert.Subject);
        }
        catch { return false; }
    }

    /// <summary>Whether Windows trusts the file's signature and its signer's name contains one of <paramref name="names"/>.</summary>
    public static bool SignedBy(string file, params string[] names)
    {
        if (!Trusted(file)) return false;
        try
        {
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            var who = cert.GetNameInfo(X509NameType.SimpleName, false) + " " + cert.Subject;
            return names.Any(n => who.Contains(n, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    // WinVerifyTrust: the same check Windows does before it runs a signed program

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WINTRUST_FILE_INFO { public int cbStruct; public string pcwszFilePath; public IntPtr hFile; public IntPtr pgKnownSubject; }

    [StructLayout(LayoutKind.Sequential)]
    struct WINTRUST_DATA
    {
        public int cbStruct; public IntPtr pPolicyCallbackData; public IntPtr pSIPClientData; public int dwUIChoice;
        public int fdwRevocationChecks; public int dwUnionChoice; public IntPtr pFile; public int dwStateAction;
        public IntPtr hWVTStateData; public IntPtr pwszURLReference; public int dwProvFlags; public int dwUIContext; public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

    static bool Trusted(string file)
    {
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        var info = new WINTRUST_FILE_INFO { cbStruct = Marshal.SizeOf<WINTRUST_FILE_INFO>(), pcwszFilePath = file };
        var pInfo = Marshal.AllocHGlobal(info.cbStruct);
        try
        {
            Marshal.StructureToPtr(info, pInfo, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = Marshal.SizeOf<WINTRUST_DATA>(), dwUIChoice = 2 /* none */, fdwRevocationChecks = 0,
                dwUnionChoice = 1 /* file */, pFile = pInfo, dwStateAction = 1 /* verify */
            };
            int r = WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            data.dwStateAction = 2; // close
            WinVerifyTrust(IntPtr.Zero, ref action, ref data);
            return r == 0;
        }
        finally
        {
            Marshal.DestroyStructure<WINTRUST_FILE_INFO>(pInfo);
            Marshal.FreeHGlobal(pInfo);
        }
    }
}
