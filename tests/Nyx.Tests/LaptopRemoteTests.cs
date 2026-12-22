using System.Diagnostics;
using System.IO;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class LaptopRemoteTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "nyxfiles" + Guid.NewGuid().ToString("N")[..8]);
    readonly string _share;

    public LaptopRemoteTests()
    {
        _share = Path.Combine(_root, "share");
        Directory.CreateDirectory(Path.Combine(_share, "in", "deep"));
        Directory.CreateDirectory(Path.Combine(_share, ".secret"));
        Directory.CreateDirectory(Path.Combine(_root, "share2"));
        File.WriteAllText(Path.Combine(_share, "a.txt"), "a");
        File.WriteAllText(Path.Combine(_share, "in", "b.txt"), "b");
        File.WriteAllText(Path.Combine(_share, ".secret", "key.txt"), "k");
        File.WriteAllText(Path.Combine(_root, "outside.txt"), "x");
        File.WriteAllText(Path.Combine(_root, "share2", "x.txt"), "x");
        File.WriteAllText(Path.Combine(_share, "hidden.txt"), "h");
        File.SetAttributes(Path.Combine(_share, "hidden.txt"), FileAttributes.Hidden);
        // a way out that needs no special rights to make
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(_share, "out")}\" \"{Path.Combine(_root, "share2")}\"")
            { CreateNoWindow = true, UseShellExecute = false });
        p!.WaitForExit();
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.Combine(_share, "out")); Directory.Delete(_root, true); } catch { }
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("..\\outside.txt")]
    [InlineData("in/../../outside.txt")]
    [InlineData("../share2/x.txt")]
    [InlineData("/../outside.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("\\\\host\\share\\x")]
    [InlineData("a.txt:stream")]
    [InlineData("a.txt.")]
    [InlineData("a.txt ")]
    [InlineData("in/ ../outside.txt")]
    [InlineData(".secret/key.txt")]
    [InlineData("SECRET~1/key.txt")]
    [InlineData("hidden.txt")]
    [InlineData("out/x.txt")]
    [InlineData("out")]
    [InlineData("*.txt")]
    [InlineData("missing.txt")]
    [InlineData("a\0.txt")]
    public void Nothing_outside_the_folder_can_be_reached(string way)
    {
        Assert.True(Directory.Exists(Path.Combine(_share, "out"))); // the link is really there
        Assert.Null(LaptopFiles.Get(new[] { _share }, 0, way, out var why));
        Assert.NotEmpty(why);
    }

    [Fact]
    public void Files_in_the_folder_can_be()
    {
        Assert.Equal(Path.Combine(_share, "a.txt"), LaptopFiles.Get(new[] { _share }, 0, "a.txt", out _));
        Assert.Equal(Path.Combine(_share, "in", "b.txt"), LaptopFiles.Get(new[] { _share }, 0, "in/b.txt", out _));
        Assert.Null(LaptopFiles.Get(new[] { _share }, 1, "a.txt", out _));
        Assert.Null(LaptopFiles.Get(new[] { _share }, -1, "a.txt", out _));
        Assert.Null(LaptopFiles.Get(new[] { _share }, 0, "in", out _)); // a folder isn't a file
        var names = LaptopFiles.List(new[] { _share }, 0, "")["items"]!.AsArray().Select(i => i!["name"]!.ToString()).ToArray();
        Assert.Equal(new[] { "in", "a.txt" }, names); // no hidden, dotted or linked things
        Assert.NotNull(LaptopFiles.List(new[] { _share }, 0, "..")["msg"]);
        Assert.Equal("share", LaptopFiles.List(new[] { _share }, -1, "")["items"]![0]!["name"]!.ToString());
    }

    [Fact]
    public void Folders_that_hold_too_much_are_refused()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var no in new[] { @"C:\", "C:", home, home + "\\", Path.GetDirectoryName(home)!, Path.Combine(home, "AppData", "Local"), @"C:\Windows\System32",
                     @"C:\Program Files", @"\\server\share", Path.Combine(home, ".ssh"), Path.Combine(home, "Documents", "..") })
            Assert.NotNull(LaptopFiles.Refuse(no));
        Assert.Null(LaptopFiles.Refuse(Path.Combine(home, "Documents")));
    }

    [Fact]
    public void Busy_is_a_percentage()
    {
        Assert.Equal(25, LaptopState.Busy(75, 100));
        Assert.Equal(0, LaptopState.Busy(0, 0));
        Assert.Equal(0, LaptopState.Busy(500, 100));
    }

    [Fact]
    public void The_laptops_state_reads()
    {
        var s = new LaptopState();
        s.Read(true, true);
        Thread.Sleep(300);
        var o = s.Read(true, true);
        Assert.InRange((int)o["mem"]!, 1, 100);
        Assert.InRange((int)o["cpu"]!, 0, 100);
        Assert.NotNull(o["top"]);
        Assert.Null(s.Read(false, true)["cpu"]);
    }

    [Fact]
    public void A_jump_in_the_song_is_told_and_playing_on_is_not()
    {
        Assert.True(LaptopMedia.Jumped(-1, true, TimeSpan.Zero, 5000));
        Assert.False(LaptopMedia.Jumped(10_000, true, TimeSpan.FromSeconds(5), 15_300));
        Assert.True(LaptopMedia.Jumped(10_000, true, TimeSpan.FromSeconds(5), 60_000));
        Assert.True(LaptopMedia.Jumped(10_000, false, TimeSpan.FromSeconds(5), 15_000));
    }

    [Fact]
    public void The_ring_is_a_real_sound_file()
    {
        var w = LaptopRing.Wav();
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(w, 0, 4));
        Assert.Equal(w.Length - 8, BitConverter.ToInt32(w, 4));
    }

    [Theory]
    [InlineData("setup.exe", true)]
    [InlineData("run.PS1", true)]
    [InlineData("photos.zip", true)]
    [InlineData("old.DOC", true)]
    [InlineData("photo.jpg", false)]
    [InlineData("report.pdf", false)]
    public void Only_things_that_run_get_the_mark(string name, bool marked)
    {
        var p = Path.Combine(_share, name);
        File.WriteAllText(p, "x");
        FileTransfer.MarkFromElsewhere(p);
        bool has;
        try { has = File.ReadAllText(p + ":Zone.Identifier").Contains("ZoneId=3"); } catch (IOException) { has = false; }
        Assert.Equal(marked, has);
        Assert.Equal("x", File.ReadAllText(p));
    }
}
