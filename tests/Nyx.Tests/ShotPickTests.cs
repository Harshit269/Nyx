using System.IO;
using System.Windows;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

[Collection("shots")]
public class ShotPickTests
{
    static readonly Size View = new(1536, 864); // 1920x1080 at 125%

    [Fact]
    public void Either_way_round() =>
        Assert.Equal(ShotPick.Crop(new(80, 40), new(400, 200), View, 1920, 1080), ShotPick.Crop(new(400, 200), new(80, 40), View, 1920, 1080));

    [Fact]
    public void In_the_pictures_pixels() =>
        Assert.Equal(new Int32Rect(100, 50, 400, 200), ShotPick.Crop(new(80, 40), new(400, 200), View, 1920, 1080));

    [Fact]
    public void Stays_inside() =>
        Assert.Equal(new Int32Rect(0, 0, 1920, 1080), ShotPick.Crop(new(-50, -9), new(9000, 9000), View, 1920, 1080));

    [Fact]
    public void A_click_is_nothing() => Assert.Null(ShotPick.Crop(new(80, 40), new(82, 300), View, 1920, 1080));

    [Fact]
    public void Saves_just_that_part()
    {
        string dir = Directory.CreateTempSubdirectory("nyxpick").FullName;
        using var b = new System.Drawing.Bitmap(100, 80);
        b.SetPixel(30, 20, System.Drawing.Color.Red);
        try
        {
            LaptopShots.FolderForTests = dir;
            string path = ShotKey.Save(b, new Int32Rect(30, 20, 40, 25))!;
            using var got = new System.Drawing.Bitmap(path);
            Assert.Equal(new System.Drawing.Size(40, 25), got.Size);
            Assert.Equal(255, got.GetPixel(0, 0).R);
            Assert.Equal(0, got.GetPixel(1, 0).R);
        }
        finally { LaptopShots.FolderForTests = null; Directory.Delete(dir, true); }
    }
}
