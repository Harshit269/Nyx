using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public sealed class ScrcpyDownloadTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "nyx-scrcpy-" + Guid.NewGuid().ToString("N"));
    string Folder => Path.Combine(_root, "v1");

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static byte[] Zip(params string[] names)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var n in names)
                using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("x");
        return ms.ToArray();
    }

    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    Task Install(byte[] b, long? size = null, string? hash = null) =>
        ScrcpyDownload.InstallFromAsync(new MemoryStream(b), size ?? b.Length, hash ?? Hash(b), Folder, null);

    void NothingLeftBehind()
    {
        Assert.False(Directory.Exists(Folder));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Fact]
    public async Task GoodDownloadIsUnpacked()
    {
        await Install(Zip("scrcpy-win64-v1/scrcpy.exe", "scrcpy-win64-v1/adb.exe", "scrcpy-win64-v1/SDL3.dll"));
        Assert.True(File.Exists(Path.Combine(Folder, "scrcpy.exe")));
        Assert.True(File.Exists(Path.Combine(Folder, "adb.exe")));
        Assert.Single(Directory.EnumerateFileSystemEntries(_root)); // no temporary files
    }

    [Fact]
    public async Task HalfDoneFolderIsReplaced()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "scrcpy.exe"), "half");
        await Install(Zip("a/scrcpy.exe", "a/adb.exe"));
        Assert.True(File.Exists(Path.Combine(Folder, "adb.exe")));
    }

    [Fact]
    public async Task WrongFileIsThrownAway()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Zip("a/scrcpy.exe", "a/adb.exe"), hash: new string('0', 64)));
        NothingLeftBehind();
    }

    [Fact]
    public async Task CutOffDownloadIsThrownAway()
    {
        var b = Zip("a/scrcpy.exe", "a/adb.exe");
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(b, size: b.Length + 1));
        NothingLeftBehind();
    }

    [Fact]
    public async Task OversizedDownloadIsThrownAway()
    {
        var b = Zip("a/scrcpy.exe", "a/adb.exe");
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(b, size: b.Length - 1));
        NothingLeftBehind();
    }

    [Fact]
    public async Task EntriesOutsideTheFolderAreRefused()
    {
        await Assert.ThrowsAnyAsync<IOException>(() => Install(Zip("a/scrcpy.exe", "a/adb.exe", "../../../evil.exe")));
        NothingLeftBehind();
    }

    [Fact]
    public async Task ZipWithoutScrcpyIsRefused()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => Install(Zip("a/readme.txt")));
        NothingLeftBehind();
    }

    [Fact]
    public void PointsAtTheOfficialRelease()
    {
        Assert.StartsWith("https://github.com/Genymobile/scrcpy/releases/download/v" + ScrcpyDownload.Version + "/", ScrcpyDownload.Url);
        Assert.Equal(64, ScrcpyDownload.Sha256.Length);
    }
}
