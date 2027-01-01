using System.Diagnostics;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public sealed class InstallerTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "nyx-inst-" + Guid.NewGuid().ToString("N"));
    public InstallerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    string Has(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    const string OddName = "Nyx 100% & new (1) %TEMP%.exe";

    [Fact]
    public void TheInstalledCopyIsToldWhomToWaitForAndWhichDownloadToTidyAway()
    {
        const string downloads = @"C:\Users\Some One\Downloads";
        var start = Installer.HandOver(Path.Combine(downloads, OddName), downloads);
        Assert.Equal(Installer.InstalledExe, start.FileName);
        Assert.Equal(new[] { "--after-update", Environment.ProcessId.ToString(), "--tidy=" + Path.Combine(downloads, OddName) }, start.ArgumentList);
        // anywhere else it's where somebody put it: that one stays
        Assert.Equal(2, Installer.HandOver(@"D:\Tools\Nyx.exe", downloads).ArgumentList.Count);
        Assert.Equal(2, Installer.HandOver(downloads + @" kept\Nyx.exe", downloads).ArgumentList.Count);
    }

    [Fact]
    public async Task TheInstalledCopyWaitsUntilTheOtherOneHasClosed()
    {
        using var other = Busy(Sys.Tool("ping.exe"), 3);
        await Updates.AfterUpdateAsync(new[] { "--after-update", other.Id.ToString() });
        Assert.True(other.HasExited);
    }

    static Process Busy(string ping, int seconds) =>
        Process.Start(new ProcessStartInfo(ping, "-n " + (seconds + 1) + " 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;

    [Fact]
    public async Task ANyxThatHangsWhileClosingIsStoppedAndAnyOtherProgramLeftAlone()
    {
        string old = Path.Combine(_dir, "Nyx old.exe");
        File.Copy(Sys.Tool("ping.exe"), old);
        using Process stuck = Busy(old, 60), other = Busy(Sys.Tool("ping.exe"), 60);
        try
        {
            foreach (var p in new[] { stuck, other }) await Updates.AfterUpdateAsync(new[] { "--after-update", p.Id.ToString() }, seconds: 1);
            Assert.True(stuck.HasExited);
            Assert.False(other.HasExited);
        }
        finally { foreach (var p in new[] { stuck, other }) try { p.Kill(); } catch { } }
    }

    [Fact]
    public void UninstallStopsWhatStillRunsFromNyxsFolderAndNothingElse()
    {
        string mine = Path.Combine(_dir, "Nyx", "scrcpy", "adb.exe"), beside = Path.Combine(_dir, "Nyx kept", "adb.exe");
        foreach (var f in new[] { mine, beside }) { Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.Copy(Sys.Tool("ping.exe"), f); }
        using Process tool = Busy(mine, 60), other = Busy(beside, 60);
        try
        {
            Installer.StopToolsIn(Path.Combine(_dir, "Nyx"));
            Assert.True(tool.HasExited);
            Assert.False(other.HasExited);
            Directory.Delete(Path.Combine(_dir, "Nyx"), true); // nothing holds it any more
        }
        finally { foreach (var p in new[] { tool, other }) try { p.Kill(); p.WaitForExit(2000); } catch { } }
    }

    [Fact]
    public async Task TheDownloadGoesOnlyOnceTheSameNyxIsInstalled()
    {
        string download = Has(OddName, "the new one"), other = Has("Other.exe", "another one"), installed = Path.Combine(_dir, "Nyx.exe");
        await Installer.TidyAsync(download, installed);
        Assert.True(File.Exists(download)); // nothing is installed: it's the only Nyx there is

        Has("Nyx.exe", "the new one");
        await Installer.TidyAsync(other, installed);
        await Installer.TidyAsync(download, installed);
        Assert.Equal(new[] { "Nyx.exe", "Other.exe" }, Directory.GetFiles(_dir).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void AShortcutOpensItsProgramWithTheIconAndFolderOfNyx()
    {
        string link = Path.Combine(_dir, "Nyx.lnk"), alias = Has("alias.exe", ""), exe = Has("Nyx.exe", "");
        Installer.MakeShortcut(link, alias, exe, "Your phone");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        dynamic made = shell.CreateShortcut(link);
        string[] says = { made.TargetPath, made.WorkingDirectory, made.IconLocation, made.Description };
        Assert.Equal(new[] { "alias.exe", Path.GetFileName(_dir), "Nyx.exe,0", "Your phone" }, says.Select(Path.GetFileName)); // (Windows may write the folders before it another way)
    }

    [Fact]
    public async Task ADownloadThatIsStillHeldGoesAMomentLater()
    {
        string download = Has(OddName, "the new one"), installed = Has("Nyx.exe", "the new one");
        Task tidy;
        using (new FileStream(download, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            tidy = Installer.TidyAsync(download, installed);
            Assert.True(File.Exists(download));
        }
        await tidy;
        Assert.False(File.Exists(download));
    }
}
