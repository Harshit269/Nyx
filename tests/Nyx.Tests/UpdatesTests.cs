using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public sealed class UpdatesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "nyx-upd-" + Guid.NewGuid().ToString("N"));
    public UpdatesTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    static readonly string Hash = new('a', 64);

    static string Json(string tag = "v1.6.0", string? url = null, string? digest = null, string state = "uploaded", long size = 1000,
        bool draft = false, bool pre = false, string name = Updates.Asset) => $$"""
        {"tag_name":"{{tag}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(pre ? "true" : "false")}},"assets":[
          {"name":"Nyx-phone.apk","state":"uploaded","size":5,"digest":"sha256:{{Hash}}","browser_download_url":"https://github.com/Harshit269/Nyx/releases/download/{{tag}}/Nyx-phone.apk"},
          {"name":"{{name}}","state":"{{state}}","size":{{size}},"digest":"{{digest ?? "sha256:" + Hash}}","browser_download_url":"{{url ?? Updates.Releases + "download/" + tag + "/" + Updates.Asset}}"}]}
        """;

    [Fact]
    public void ReadsARelease()
    {
        var r = Updates.Parse(Json());
        Assert.Equal(new Version(1, 6, 0), r!.Version);
        Assert.Equal(Hash, r.Sha256);
        Assert.Equal("https://github.com/Harshit269/Nyx/releases/tag/v1.6.0", r.Page);
    }

    [Theory]
    [InlineData("v1.10.0", 1, 10, 0)]
    [InlineData("1.6", 1, 6, 0)]
    public void ReadsTags(string tag, int a, int b, int c) => Assert.Equal(new Version(a, b, c), Updates.Tag(tag));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("v1.6.0-beta")]
    [InlineData("v1.6.0/../../x")]
    [InlineData("v99999.1")]
    public void OddTagsAreIgnored(string tag) => Assert.Null(Updates.Tag(tag));

    [Fact] public void TenIsNewerThanNine() => Assert.True(Updates.Tag("v1.10.0") > Updates.Tag("v1.9.0"));

    [Fact]
    public void UnfinishedOrOddReleasesAreIgnored()
    {
        Assert.Null(Updates.Parse(Json(draft: true)));
        Assert.Null(Updates.Parse(Json(pre: true)));
        Assert.Null(Updates.Parse(Json(state: "starter")));
        Assert.Null(Updates.Parse(Json(name: "other.exe"))); // still being built
        Assert.Null(Updates.Parse(Json(digest: "")));
        Assert.Null(Updates.Parse(Json(digest: "md5:abc")));
        Assert.Null(Updates.Parse(Json(size: 0)));
        Assert.Null(Updates.Parse(Json(size: 999_000_000_000)));
        Assert.Null(Updates.Parse(Json(url: "https://evil.example/Nyx-windows-x64.exe")));
        Assert.Null(Updates.Parse(Json(url: "http://github.com/Harshit269/Nyx/releases/download/v1.6.0/Nyx-windows-x64.exe")));
        Assert.Null(Updates.Parse("not json"));
        Assert.Null(Updates.Parse("[]"));
    }

    [Theory]
    [InlineData(0, true)]   // right size and hash
    [InlineData(1, false)]  // says one byte more: cut off
    [InlineData(-1, false)] // says one byte less: too big
    public async Task OnlyTheExactFileIsKept(int off, bool kept)
    {
        var data = RandomNumberGenerator.GetBytes(300_000);
        var to = Path.Combine(_dir, "f.tmp");
        var t = Updates.SaveAsync(new MemoryStream(data), data.Length + off, Convert.ToHexString(SHA256.HashData(data)), to, null);
        if (kept) await t; else await Assert.ThrowsAsync<InvalidDataException>(() => t);
        Assert.Equal(kept, File.Exists(to));
    }

    [Fact]
    public async Task ATamperedFileIsThrownAway()
    {
        var to = Path.Combine(_dir, "f.tmp");
        await Assert.ThrowsAsync<InvalidDataException>(() => Updates.SaveAsync(new MemoryStream(new byte[50]), 50, Hash, to, null));
        Assert.False(File.Exists(to));
    }

    [Fact]
    public void ARunningExeIsReplacedAndClearedAway()
    {
        var exe = Path.Combine(_dir, "Nyx app (1).exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), exe);
        using var running = Process.Start(new ProcessStartInfo(exe, "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var fresh = Updates.TempFor(exe);
            File.WriteAllText(fresh, "new");
            Updates.Swap(exe, fresh);
            Assert.Equal("new", File.ReadAllText(exe));
            Assert.False(running.HasExited);
            Updates.CleanUp(exe); // still running: can't go yet, and nothing breaks
            Assert.True(File.Exists(Updates.OldOf(exe)));
        }
        finally { running.Kill(); running.WaitForExit(); }
        Updates.CleanUp(exe);
        Assert.Single(Directory.EnumerateFiles(_dir));
    }

    [Fact]
    public void AFailedSwapKeepsTheOldOne()
    {
        var exe = Path.Combine(_dir, "Nyx.exe");
        File.WriteAllText(exe, "old");
        Assert.ThrowsAny<IOException>(() => Updates.Swap(exe, Path.Combine(_dir, "missing.tmp")));
        Assert.Equal("old", File.ReadAllText(exe));
    }

    [Fact]
    public void ANewVersionThatWontStartIsUndone()
    {
        var exe = Path.Combine(_dir, "Nyx.exe");
        var fresh = Updates.TempFor(exe);
        File.WriteAllText(exe, "old");
        File.WriteAllText(fresh, "new");
        Updates.Swap(exe, fresh);
        Updates.SwapBack(exe);
        Assert.Equal("old", File.ReadAllText(exe));
        Assert.Single(Directory.EnumerateFiles(_dir));
    }
}
