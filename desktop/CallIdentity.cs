using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Windows.Management.Deployment;

namespace PhoneBridge;

/// <summary>
/// Windows hands a call's sound only to apps it knows by name (a "package identity", as apps from
/// the Store have). A downloaded Nyx gives itself one here, once, with one Windows question: a tiny
/// package with no program in it (a name, the icon and the permissions it asks for) that points at
/// this Nyx.exe. Windows wants packages signed, so the admin copy of Nyx makes a certificate on the
/// spot, signs with it and has Windows trust it only until the package is in. Its key is thrown away
/// right after signing and the certificate is taken out seconds later, so nothing on the laptop
/// trusts anything new afterwards. Taking the package out again needs no admin.
/// </summary>
public static class CallIdentity
{
    public const string Arg = "--call-identity";
    internal const string Name = "Nyx.CallSound", Publisher = "CN=Nyx on this laptop", AppId = "Nyx";
    /// <summary>Goes up only when the manifest itself must change: a new one means the Windows question again.</summary>
    internal const string Version = "1.0.0.0";
    static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    static string? Exe => Environment.ProcessPath;
    static string Folder => Path.GetDirectoryName(Exe) ?? "";

    /// <summary>Where the admin copy leaves the finished package for this one to register.</summary>
    static string PackagePath(string id) => Path.Combine(AdminSetup.Root, "call", id, "nyx-call.msix");

    // ------------------------------------------------------------------ what's in place

    /// <summary>The id Windows starts Nyx by, with its identity; null while it has none (or it's for a Nyx somewhere else).</summary>
    public static string? Aumid()
    {
        try
        {
            if (Exe == null || !string.Equals(AppPrefs.GetText("callExe", ""), Exe, StringComparison.OrdinalIgnoreCase)) return null;
            return Mine(new PackageManager().FindPackagesForUser("", Name, Publisher)) is { } p ? p.Id.FamilyName + "!" + AppId : null;
        }
        catch (Exception ex) { Diag.Log("call identity: couldn't look (" + ex.GetType().Name + ")"); return null; }
    }

    static Windows.ApplicationModel.Package? Mine(IEnumerable<Windows.ApplicationModel.Package> all) =>
        all.FirstOrDefault(p => { try { return SameFolder(p.EffectiveExternalPath, Folder); } catch { return false; } });

    internal static bool SameFolder(string? a, string? b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ putting it in

    /// <summary>Gives this Nyx its identity (Windows asks once). Null when it's in place, else what went wrong.</summary>
    public static async Task<string?> SetUpAsync()
    {
        if (Aumid() != null) return null;
        if (Exe == null) return "Couldn't find Nyx itself.";
        await RemoveAsync(); // one for a Nyx that has moved since
        string id = Guid.NewGuid().ToString("N"), file = PackagePath(id);
        using var done = new EventWaitHandle(false, EventResetMode.ManualReset, DoneName(id));
        var admin = AdminSetup.RunAsync(TimeSpan.FromMinutes(3), Arg, id);
        while (!File.Exists(file) && !admin.IsCompleted) await Task.Delay(150);
        if (!File.Exists(file))
        {
            var (_, problem) = await admin;
            return problem ?? "Windows didn't let Nyx prepare it (" + AdminSetup.LastReason() + ").";
        }
        string? wrong = null;
        try
        {
            var r = await new PackageManager().AddPackageByUriAsync(new Uri(file), new AddPackageOptions { ExternalLocationUri = new Uri(Folder), ForceUpdateFromAnyVersion = true });
            if (!r.IsRegistered) wrong = Explain(r.ExtendedErrorCode?.HResult ?? 0, r.ErrorText);
        }
        catch (Exception ex) { wrong = Explain(ex.HResult, ex.Message); }
        done.Set();
        await admin; // it takes its certificate back out before we go on
        if (wrong == null) AppPrefs.SetText("callExe", Exe);
        Diag.Log("call identity: " + (wrong == null ? "in place" : "not in place"));
        return wrong;
    }

    /// <summary>Takes it out again. No admin, no question.</summary>
    public static async Task RemoveAsync()
    {
        try
        {
            var m = new PackageManager();
            foreach (var p in m.FindPackagesForUser("", Name, Publisher).ToList()) await m.RemovePackageAsync(p.Id.FullName);
        }
        catch (Exception ex) { Diag.Log("call identity: couldn't take it out (" + ex.GetType().Name + ")"); }
    }

    internal static string Explain(int code, string? text) => unchecked((uint)code) switch
    {
        0x80073CFF => "This laptop only allows apps from the Microsoft Store (a work or school rule, or Windows' S mode), so Windows won't hand Nyx a call's sound.",
        0x80070005 => "Windows refused it (access denied). A work or school rule may forbid it.",
        0x800B0109 => "Windows didn't accept it this time. Try once more.",
        0x80070070 => "The laptop's disk is full.",
        var c => "Windows said no (0x" + c.ToString("X8") + (string.IsNullOrWhiteSpace(text) ? ")." : "): " + text.Split('\n')[0].Trim())
    };

    // ------------------------------------------------------------------ the admin copy

    static string DoneName(string id) => @"Local\NyxCall-" + id;

    /// <summary>In the admin copy: make, sign, have it trusted, wait until the normal Nyx has registered it, take the trust back.</summary>
    public static int RunElevated(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return AdminSetup.Log(2, "call sound: not a name Nyx gives");
        if (Exe == null) return AdminSetup.Log(3, "call sound: couldn't find Nyx itself");
        string dir = "";
        try
        {
            Untrust();
            dir = AdminSetup.NewLocked("call", id);
            Tidy(except: dir); // what a setup that was cut short may have left behind
            string part = Path.Combine(dir, "unfinished.msix"); // (Windows signs by the file's ending: it must be .msix already)
            Make(part, Path.GetFileName(Exe));
            using (var cert = Sign(part)) Trust(cert);
            File.Move(part, PackagePath(id)); // the normal Nyx waits for this name: it's ready and trusted

            EventWaitHandle.TryOpenExisting(DoneName(id), out var done); // (another user's admin can't open it: then look instead)
            for (var t = Stopwatch.StartNew(); t.Elapsed < Limit;)
            {
                if (done != null) { if (done.WaitOne(500)) return AdminSetup.Log(0, "call sound: done"); }
                else
                {
                    Thread.Sleep(300);
                    if (Mine(new PackageManager().FindPackages(Name, Publisher)) != null) return AdminSetup.Log(0, "call sound: in place");
                }
            }
            return AdminSetup.Log(4, "call sound: Windows took too long");
        }
        catch (Exception ex) { return AdminSetup.Log(5, "call sound: " + ex.Message); }
        finally
        {
            try { Untrust(); } catch (Exception ex) { AdminSetup.Log(6, "call sound: its certificate is still there (" + ex.Message + ")"); }
            GC.Collect(); GC.WaitForPendingFinalizers(); // Windows' packaging part lets go of the file
            if (dir.Length > 0) Tidy();
        }
    }

    /// <summary>In the admin copy: the packages' folders are only needed for the seconds a setup takes.</summary>
    static void Tidy(string except = "")
    {
        try
        {
            foreach (var d in new DirectoryInfo(Path.Combine(AdminSetup.Root, "call")).GetDirectories())
                try { if (d.FullName != except) d.Delete(true); } catch { }
        }
        catch { }
    }

    static void Trust(X509Certificate2 cert)
    {
        using var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine); // (apps only, this one signer; not a root)
        store.Open(OpenFlags.ReadWrite);
        store.Add(cert);
    }

    static void Untrust()
    {
        using var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        foreach (var c in store.Certificates.Where(c => c.Subject == Publisher).ToList()) store.Remove(c);
    }

    // ------------------------------------------------------------------ the package

    internal static string Manifest(string exe) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
                 xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
                 xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10"
                 xmlns:uap13="http://schemas.microsoft.com/appx/manifest/uap/windows10/13"
                 xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
                 IgnorableNamespaces="uap uap10 uap13 rescap">
          <Identity Name="{Name}" Publisher="{Publisher}" Version="{Version}" ProcessorArchitecture="neutral" />
          <Properties>
            <DisplayName>Nyx call sound</DisplayName>
            <PublisherDisplayName>Nyx</PublisherDisplayName>
            <Logo>Assets\StoreLogo.png</Logo>
            <uap10:AllowExternalContent>true</uap10:AllowExternalContent>
          </Properties>
          <Resources><Resource Language="en-us" /></Resources>
          <Dependencies><TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" /></Dependencies>
          <Capabilities>
            <uap:Capability Name="phoneCall" />
            <rescap:Capability Name="runFullTrust" />
            <rescap:Capability Name="unvirtualizedResources" />
            <rescap:Capability Name="phoneLineTransportManagement" />
            <DeviceCapability Name="bluetooth" />
            <DeviceCapability Name="microphone" />
            <DeviceCapability Name="radios" />
          </Capabilities>
          <Applications>
            <Application Id="{AppId}" Executable="{SecurityElement.Escape(exe)}" uap10:TrustLevel="mediumIL" uap10:RuntimeBehavior="win32App">
              <uap:VisualElements AppListEntry="none" DisplayName="Nyx call sound" Description="Lets calls use this laptop's mic and speakers"
                                  BackgroundColor="transparent" Square150x150Logo="Assets\Square150x150Logo.png" Square44x44Logo="Assets\Square44x44Logo.png" />
              <Extensions>
                <!-- Nyx shows calls itself; without this Windows would open an empty call window of its own -->
                <uap13:Extension Category="windows.phoneCallActivation" />
              </Extensions>
            </Application>
          </Applications>
        </Package>
        """;

    static readonly string[] Pictures = { "StoreLogo.png", "Square150x150Logo.png", "Square44x44Logo.png" };

    /// <summary>Writes the package with Windows' own packaging part (nothing to download).</summary>
    internal static void Make(string file, string exe)
    {
        CreateUri("http://www.w3.org/2001/04/xmlenc#sha256", 1, IntPtr.Zero, out var sha);
        var settings = new AppxSettings { ForceZip32 = 1, HashMethod = sha };
        SHCreateStreamOnFileEx(file, 0x1001 /* create, write */, 0x80, true, IntPtr.Zero, out var output);
        IAppxPackageWriter? w = null;
        try
        {
            w = ((IAppxFactory)new AppxFactory()).CreatePackageWriter(output, ref settings);
            foreach (var name in Pictures)
            {
                using var s = typeof(CallIdentity).Assembly.GetManifestResourceStream("pkg/" + name) ?? throw new FileNotFoundException(name);
                var bytes = new byte[s.Length];
                s.ReadExactly(bytes);
                w.AddPayloadFile(@"Assets\" + name, "image/png", 0, SHCreateMemStream(bytes, (uint)bytes.Length));
            }
            var m = Encoding.UTF8.GetBytes(Manifest(exe));
            w.Close(SHCreateMemStream(m, (uint)m.Length));
        }
        finally
        {
            if (w != null) Marshal.ReleaseComObject(w);
            Marshal.ReleaseComObject(output); // lets go of the file
            Marshal.Release(sha);
        }
    }

    /// <summary>Signs it with a certificate made here and now. The key never leaves this method, and is gone when it returns.</summary>
    internal static X509Certificate2 Sign(string file)
    {
        using var key = CngKey.Create(CngAlgorithm.Rsa, "Nyx-once-" + Guid.NewGuid().ToString("N"), new CngKeyCreationParameters
        {
            ExportPolicy = CngExportPolicies.None,
            Parameters = { new CngProperty("Length", BitConverter.GetBytes(3072), CngPropertyOptions.None) },
        });
        try
        {
            using var rsa = new RSACng(key);
            var req = new CertificateRequest(Publisher, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true)); // can't vouch for anyone else
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
            req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") }, true)); // signing apps
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
            SignFile(file, cert);
            return new X509Certificate2(cert.Export(X509ContentType.Cert)); // the public half only
        }
        finally { key.Delete(); }
    }

    static unsafe void SignFile(string file, X509Certificate2 cert)
    {
        uint index = 0;
        IntPtr context = IntPtr.Zero;
        fixed (char* path = file)
        {
            var info = new SignerFileInfo { cb = (uint)sizeof(SignerFileInfo), name = (IntPtr)path };
            var subject = new SignerSubjectInfo { cb = (uint)sizeof(SignerSubjectInfo), index = (IntPtr)(&index), choice = 1 /* a file */, file = (IntPtr)(&info) };
            var store = new SignerCertStoreInfo { cb = (uint)sizeof(SignerCertStoreInfo), cert = cert.Handle, policy = 8 /* the chain, without a root */ };
            var signer = new SignerCert { cb = (uint)sizeof(SignerCert), choice = 2 /* from a store */, storeInfo = (IntPtr)(&store) };
            var signature = new SignerSignatureInfo { cb = (uint)sizeof(SignerSignatureInfo), algidHash = 0x800c /* SHA-256 */ };
            var sip = new AppxSipClientData();
            var p = new SignerSignEx2Params { subject = (IntPtr)(&subject), cert = (IntPtr)(&signer), signature = (IntPtr)(&signature), sipData = (IntPtr)(&sip), context = (IntPtr)(&context) };
            sip.signerParams = (IntPtr)(&p);
            int hr = SignerSignEx2(0, p.subject, p.cert, p.signature, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, p.sipData, p.context, IntPtr.Zero, IntPtr.Zero);
            if (context != IntPtr.Zero) SignerFreeSignerContext(context);
            if (sip.sipState != IntPtr.Zero) Marshal.Release(sip.sipState);
            Marshal.ThrowExceptionForHR(hr);
        }
    }

    // ------------------------------------------------------------------ Windows

    [ComImport, Guid("5842a140-ff9f-4166-8f5c-62f5b7b0c781")] class AppxFactory { }
    [StructLayout(LayoutKind.Sequential)] struct AppxSettings { public int ForceZip32; public IntPtr HashMethod; }

    [ComImport, Guid("beb94909-e451-438b-b5a7-d79e767b75d8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAppxFactory { IAppxPackageWriter CreatePackageWriter(IStream output, ref AppxSettings settings); }

    [ComImport, Guid("9099e33b-246f-41e4-881a-008eb613f858"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAppxPackageWriter
    {
        void AddPayloadFile([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string contentType, int compression, IStream input);
        void Close(IStream manifest);
    }

    [DllImport("urlmon.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void CreateUri(string uri, uint flags, IntPtr reserved, out IntPtr result);
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create, IntPtr template, out IStream stream);
    [DllImport("shlwapi.dll")] static extern IStream SHCreateMemStream(byte[] init, uint length);

    [StructLayout(LayoutKind.Sequential)] struct SignerFileInfo { public uint cb; public IntPtr name, handle; }
    [StructLayout(LayoutKind.Sequential)] struct SignerSubjectInfo { public uint cb; public IntPtr index; public uint choice; public IntPtr file; }
    [StructLayout(LayoutKind.Sequential)] struct SignerCertStoreInfo { public uint cb; public IntPtr cert; public uint policy; public IntPtr store; }
    [StructLayout(LayoutKind.Sequential)] struct SignerCert { public uint cb, choice; public IntPtr storeInfo, window; }
    [StructLayout(LayoutKind.Sequential)] struct SignerSignatureInfo { public uint cb, algidHash, attributeChoice; public IntPtr attributes, authenticated, unauthenticated; }
    [StructLayout(LayoutKind.Sequential)]
    struct SignerSignEx2Params
    {
        public uint flags; public IntPtr subject, cert, signature, provider; public uint timestampFlags;
        public IntPtr algorithmOid, timestampUrl, attributes, sipData, context, policy, reserved;
    }
    [StructLayout(LayoutKind.Sequential)] struct AppxSipClientData { public IntPtr signerParams, sipState; }

    [DllImport("mssign32.dll")]
    static extern int SignerSignEx2(uint flags, IntPtr subject, IntPtr cert, IntPtr signature, IntPtr provider, uint timestampFlags, IntPtr oid, IntPtr url,
                                    IntPtr attributes, IntPtr sipData, IntPtr context, IntPtr policy, IntPtr reserved);
    [DllImport("mssign32.dll")] static extern int SignerFreeSignerContext(IntPtr context);
}
