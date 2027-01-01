using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class EasySetupTests
{
    [Fact]
    public void Hardware_id_comes_from_the_inf()
    {
        const string inf = "[MyDevice_Install.NTamd64]\r\n%DeviceName%=MyDevice_Install, Root\\MttVDD\r\n";
        Assert.Equal(@"Root\MttVDD", VirtualDisplay.HardwareId(inf));
        Assert.Null(VirtualDisplay.HardwareId("[Version]\r\nClass=Display\r\n"));
    }

    [Fact]
    public void Phone_sizes_are_added_once()
    {
        const string xml = "<vdd_settings><resolutions><resolution><width>1920</width><height>1080</height></resolution></resolutions></vdd_settings>";
        var once = VirtualDisplay.WithPhoneSizes(xml);
        Assert.Contains("<width>2400</width>", once);
        Assert.Contains("<width>1600</width>", once);
        Assert.Equal(once, VirtualDisplay.WithPhoneSizes(once));
        Assert.Equal("<x/>", VirtualDisplay.WithPhoneSizes("<x/>")); // nothing to add into
    }

    static string Temp() => Path.Combine(Path.GetTempPath(), "nyx-vdd-test-" + Guid.NewGuid().ToString("N"), "d.zip");

    [Fact]
    public async Task Driver_download_is_kept_only_when_it_matches()
    {
        var bytes = RandomNumberGenerator.GetBytes(5000);
        string hash = Convert.ToHexString(SHA256.HashData(bytes));
        var good = Temp();
        var bad = Temp();
        try
        {
        await VirtualDisplay.SaveCheckedAsync(new MemoryStream(bytes), bytes.Length, hash, good);
        Assert.Equal(bytes, File.ReadAllBytes(good));

        await Assert.ThrowsAsync<InvalidDataException>(() => VirtualDisplay.SaveCheckedAsync(new MemoryStream(bytes), bytes.Length, new string('0', 64), bad));
        Assert.False(File.Exists(bad));
        Assert.False(File.Exists(bad + ".part"));
        await Assert.ThrowsAsync<InvalidDataException>(() => VirtualDisplay.SaveCheckedAsync(new MemoryStream(bytes), bytes.Length - 1, hash, bad));
        await Assert.ThrowsAsync<InvalidDataException>(() => VirtualDisplay.SaveCheckedAsync(new MemoryStream(bytes[..100]), bytes.Length, hash, bad));
        Assert.False(File.Exists(bad));
        }
        finally
        {
            foreach (var f in new[] { good, bad }) try { Directory.Delete(Path.GetDirectoryName(f)!, true); } catch { }
        }
    }

    [Fact]
    public void Control_grant_problems_are_explained()
    {
        Assert.Contains("USB debugging (Security settings)", Mirror.GrantProblem("java.lang.SecurityException: ...", "Xiaomi\n"));
        Assert.Contains("USB debugging (Security settings)", Mirror.GrantProblem("", "POCO"));
        Assert.Contains("Disable permission monitoring", Mirror.GrantProblem("java.lang.SecurityException: grantRuntimePermission", "OPPO"));
        Assert.Contains("Update Nyx", Mirror.GrantProblem("Exception: Unknown permission: x", "Google"));
        Assert.Contains("allowed this laptop", Mirror.GrantProblem("error: device unauthorized.", "Google"));
        // a Xiaomi phone that just hasn't allowed the laptop is told that, not sent to Developer options
        Assert.Contains("allowed this laptop", Mirror.GrantProblem("error: device unauthorized.", "Xiaomi"));
        Assert.Contains("Update Nyx", Mirror.GrantProblem("Exception: Unknown permission: x", "Redmi"));
    }
}

public class SignatureTests
{
    [Fact]
    public void Only_validly_signed_files_from_the_named_maker_pass()
    {
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "dotnet.exe");
        if (File.Exists(dotnet))
        {
            Assert.True(CallDrivers.SignedBy(dotnet, "Microsoft"));
            Assert.False(CallDrivers.IsVbAudio(dotnet)); // signed, but by someone else
        }
        var plain = Path.Combine(Path.GetTempPath(), "nyx-unsigned-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(plain, new byte[] { (byte)'M', (byte)'Z', 0, 0 });
        try { Assert.False(CallDrivers.SignedBy(plain, "VB-Audio")); }
        finally { File.Delete(plain); }
        if (File.Exists(dotnet))
        {
            // one byte changed after signing: Windows no longer trusts it
            var copy = Path.Combine(Path.GetTempPath(), "nyx-tampered-" + Guid.NewGuid().ToString("N") + ".exe");
            var bytes = File.ReadAllBytes(dotnet);
            bytes[bytes.Length / 3] ^= 0xFF;
            File.WriteAllBytes(copy, bytes);
            try { Assert.False(CallDrivers.SignedBy(copy, "Microsoft")); }
            finally { File.Delete(copy); }
        }
    }
}

public class RealDownloadTests
{
    // set NYX_TEST_DL to a folder holding vb\VBCABLE_Setup_x64.exe and vdd.zip to run these against the real files
    static string? Dl => Environment.GetEnvironmentVariable("NYX_TEST_DL");

    [Fact]
    public void Real_vb_cable_installer_passes_the_signature_check()
    {
        if (Dl is not { } d) return;
        var exe = Path.Combine(d, "vb", "VBCABLE_Setup_x64.exe");
        Assert.True(CallDrivers.IsVbAudio(exe));
        Assert.False(CallDrivers.SignedBy(exe, "Microsoft"));
    }

    [Fact]
    public void Real_display_driver_has_what_the_installer_needs()
    {
        if (Dl is not { } d) return;
        var dir = Path.Combine(Path.GetTempPath(), "nyx-vdd-real-" + Guid.NewGuid().ToString("N"));
        try
        {
            System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(d, "vdd.zip"), dir);
            Assert.Equal(@"Root\MttVDD", VirtualDisplay.HardwareId(File.ReadAllText(Path.Combine(dir, "MttVDD.inf"))));
            var xml = VirtualDisplay.WithPhoneSizes(File.ReadAllText(Path.Combine(dir, "vdd_settings.xml")));
            Assert.Contains("<width>2400</width>", xml);
            System.Xml.Linq.XDocument.Parse(xml); // still a valid settings file
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}

public class DeviceLookupTests
{
    [Fact]
    public void Display_lookup_finds_only_present_devices()
    {
        var find = typeof(VirtualDisplay).GetMethod("DeviceExists", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        Assert.False((bool)find.Invoke(null, new object[] { @"Root\NyxNoSuchDevice" })!);
        // on a laptop with the Virtual Display Driver, it's found
        if (Environment.GetEnvironmentVariable("NYX_TEST_HAS_VDD") == "1")
            Assert.True((bool)find.Invoke(null, new object[] { @"Root\MttVDD" })!);
    }
}

public class AdminSetupTests
{
    [Fact]
    public void Download_bytes_are_used_only_when_they_match()
    {
        var f = Path.Combine(Path.GetTempPath(), "nyx-admin-" + Guid.NewGuid().ToString("N") + ".zip");
        var bytes = RandomNumberGenerator.GetBytes(3000);
        File.WriteAllBytes(f, bytes);
        try
        {
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            Assert.Equal(bytes, AdminSetup.ReadIfMatches(f, bytes.Length, hash));
            Assert.Null(AdminSetup.ReadIfMatches(f, bytes.Length, new string('0', 64)));
            Assert.Null(AdminSetup.ReadIfMatches(f, bytes.Length + 1, hash));
            Assert.Equal(bytes, AdminSetup.ReadIfMatches(f, 0, null));       // VB-Cable: checked by signature after
            Assert.Null(AdminSetup.ReadIfMatches(f, 0, null, max: 100));    // but never bigger than allowed
            Assert.Null(AdminSetup.ReadIfMatches(f + ".missing", 0, null));
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void The_admin_copy_works_where_nobody_else_can_leave_something_first()
    {
        // a folder or a link that somebody without admin made there under Nyx's name would decide where the admin copy writes
        var place = new DirectoryInfo(Path.GetDirectoryName(AdminSetup.Root)!);
        var anybody = new[] { WellKnownSidType.WorldSid, WellKnownSidType.AuthenticatedUserSid, WellKnownSidType.InteractiveSid, WellKnownSidType.BuiltinUsersSid };
        const FileSystemRights change = FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories | FileSystemRights.Delete |
            FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        Assert.DoesNotContain(place.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>(), r =>
            r.AccessControlType == AccessControlType.Allow && !r.PropagationFlags.HasFlag(PropagationFlags.InheritOnly) &&
            (r.FileSystemRights & change) != 0 && anybody.Any(((SecurityIdentifier)r.IdentityReference).IsWellKnown));
        Assert.Equal(AdminSetup.Root, Path.GetDirectoryName(AdminSetup.LogPath)); // the log too
    }
}
