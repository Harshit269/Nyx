using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

[Collection("shots")]
public class LaptopShotsTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("nyxshots").FullName;

    public LaptopShotsTests() => LaptopShots.FolderForTests = _dir;
    public void Dispose() { LaptopShots.FolderForTests = null; Directory.Delete(_dir, true); }

    string Png(string name, int w = 3000, int h = 1000, int minutesOld = 1)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, new byte[w * h], w)));
        var p = Path.Combine(_dir, name);
        using (var s = File.Create(p)) enc.Save(s);
        File.SetLastWriteTimeUtc(p, DateTime.UtcNow.AddMinutes(-minutesOld));
        return p;
    }

    [Fact]
    public void ListsNewestFirstAndOnlyPictures()
    {
        Png("old.png", minutesOld: 9);
        Png("new.png", minutesOld: 2);
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "x");
        var broken = Path.Combine(_dir, "broken.png");
        File.WriteAllText(broken, "x");
        File.SetLastWriteTimeUtc(broken, DateTime.UtcNow.AddMinutes(-5));
        var l = LaptopShots.List("")!;
        Assert.Equal(new[] { "new.png", "old.png" }, l["items"]!.AsArray().Select(x => x!["name"]!.ToString()));
        Assert.Null(LaptopShots.List(l["stamp"]!.ToString())); // nothing new: nothing sent
        Png("newest.png", minutesOld: 1);
        Assert.NotNull(LaptopShots.List(l["stamp"]!.ToString()));
    }

    [Theory]
    [InlineData("..\\..\\secret")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("0123456789abcdef")]
    [InlineData("")]
    public void OnlyKnownIdsOpen(string id)
    {
        Png("a.png");
        Assert.Null(LaptopShots.Find(id));
        Assert.Null(LaptopShots.View(id)["data"]);
    }

    [Fact]
    public void BigPicturesAreMadeSmaller()
    {
        var b = Convert.FromBase64String(LaptopShots.Jpeg(Png("a.png"), 360, 75)!);
        var f = BitmapFrame.Create(new MemoryStream(b));
        Assert.Equal((360, 120), (f.PixelWidth, f.PixelHeight));
    }

    [Fact]
    public void Deletes_only_what_is_listed()
    {
        string a = Png("a.png"), b = Png("b.png", minutesOld: 3);
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "x");
        var asked = new List<string>();
        string id = LaptopShots.Id(new FileInfo(a)), id2 = LaptopShots.Id(new FileInfo(b));
        var gone = LaptopShots.Trash(new[] { id, id, "0000000000000000", "..", a, "notes.txt", id2 }, f => { asked.Add(f); return f == a; });
        Assert.Equal(new[] { a, b }, asked); // each once, and nothing outside the list
        Assert.Equal(new[] { id }, gone);    // only what really went
    }
}
