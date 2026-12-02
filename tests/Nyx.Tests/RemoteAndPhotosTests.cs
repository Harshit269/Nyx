using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class RemoteInputTests
{
    // only refusals are tested here: an accepted message would really move this PC's mouse

    [Theory]
    [InlineData("alt_f4")]
    [InlineData("ctrl")]
    [InlineData("delete")]
    [InlineData("")]
    public void KeysOutsideTheListAreRefused(string k) =>
        Assert.False(RemoteInput.Handle(new JsonObject { ["t"] = "key", ["k"] = k }));

    [Fact]
    public void UnknownMessagesAreRefused() =>
        Assert.False(RemoteInput.Handle(new JsonObject { ["t"] = "run", ["cmd"] = "calc" }));

    [Fact]
    public void UnknownMouseButtonIsRefused() =>
        Assert.False(RemoteInput.Handle(new JsonObject { ["t"] = "click", ["b"] = "x9" }));

    [Fact]
    public void TooMuchTextIsRefused() =>
        Assert.False(RemoteInput.Handle(new JsonObject { ["t"] = "type", ["text"] = new string('a', RemoteInput.MaxText + 1) }));

    [Fact]
    public void EmptyTextIsRefused() =>
        Assert.False(RemoteInput.Handle(new JsonObject { ["t"] = "type", ["text"] = "" }));

    [Theory]
    [InlineData(50, 50)]
    [InlineData(100_000, RemoteInput.MaxMove)]
    [InlineData(-100_000, -RemoteInput.MaxMove)]
    public void MovesAreCapped(int v, int expected) => Assert.Equal(expected, RemoteInput.Clamp(v, RemoteInput.MaxMove));

    [Fact]
    public void ShortcutKeysAreNotAllowed()
    {
        // no modifier keys at all, so the phone can't press Ctrl+anything or Alt+F4
        foreach (var vk in RemoteInput.Keys.Values)
            Assert.DoesNotContain(vk, new ushort[] { 0x10, 0x11, 0x12, 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x2E });
        Assert.Equal(new[] { "app_next", "app_prev", "task_view" }, RemoteInput.Gestures.Keys.Order()); // and only these combinations
    }
}

public class PhotoItemTests
{
    [Fact]
    public void ReadsAPhoto()
    {
        var p = PhotoItem.From(new JsonObject { ["id"] = "1234", ["name"] = "Screenshot_1.png", ["time"] = 1_700_000_000_000L, ["shot"] = true });
        Assert.NotNull(p);
        Assert.Equal("1234", p!.Id);
        Assert.True(p.Shot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12a")]
    [InlineData("../../etc")]
    [InlineData("123456789012345678901")]
    public void BadIdsAreDropped(string id) => Assert.Null(PhotoItem.From(new JsonObject { ["id"] = id }));

    [Fact]
    public void FolderNamesAreStripped() =>
        Assert.Equal("evil.jpg", PhotoItem.From(new JsonObject { ["id"] = "1", ["name"] = "..\\..\\evil.jpg" })!.Name);

    [Fact]
    public void BrokenPreviewIsIgnored() => Assert.Null(PhotoItem.Image("not base64!"));
}

public class AlbumTests
{
    [Theory]
    [InlineData("all", true)]
    [InlineData("-1739773001", true)]
    [InlineData("", false)]
    [InlineData("recent", false)]
    [InlineData("1;2", false)]
    public void Ids(string id, bool ok) => Assert.Equal(ok, AlbumItem.From(new JsonObject { ["id"] = id }) != null);

    [Fact]
    public void Odd_values_are_put_right()
    {
        var a = AlbumItem.From(new JsonObject { ["id"] = "1", ["name"] = new string('x', 500), ["count"] = -4, ["covers"] = new JsonArray("junk", 5) })!;
        Assert.Equal(80, a.Name.Length);
        Assert.Equal(0, a.Count);
        Assert.Empty(a.Covers);
        Assert.Equal("Pictures", AlbumItem.From(new JsonObject { ["id"] = "1", ["count"] = "x" })!.Name);
    }

    [Fact]
    public void Days()
    {
        var today = new DateTime(2026, 12, 3);
        Assert.Equal("Today", PhotoItem.DayOf(today.AddHours(5), today));
        Assert.Equal("Yesterday", PhotoItem.DayOf(today.AddMinutes(-1), today));
        Assert.Equal(today.AddDays(-4).ToString("dddd"), PhotoItem.DayOf(today.AddDays(-4), today));
        Assert.Equal(today.AddMonths(-2).ToString("MMMM"), PhotoItem.DayOf(today.AddMonths(-2), today));
        Assert.Equal(today.AddYears(-1).ToString("MMMM yyyy"), PhotoItem.DayOf(today.AddYears(-1), today));
    }

    [Fact]
    public void Rows()
    {
        static PhotoItem P(int id, int daysAgo) => PhotoItem.From(new JsonObject { ["id"] = id.ToString(), ["time"] = DateTimeOffset.Now.AddDays(-daysAgo).ToUnixTimeMilliseconds() })!;
        var rows = PhotoRow.Make(new[] { P(1, 0), P(2, 0), P(3, 0), P(4, 1), P(5, 400) }, 2, 160);
        Assert.Equal(new[] { 0, 2, 1, 0, 1, 0, 1 }, rows.Select(r => r.Items.Count));
        Assert.Equal("Today", rows[0].Head);
        Assert.Equal("Yesterday", rows[3].Head);
        Assert.Empty(PhotoRow.Make(Array.Empty<PhotoItem>(), 4, 160));
    }
}

public class SquareGridTests
{
    [Theory]
    [InlineData(1020, 6)]
    [InlineData(800, 5)]
    [InlineData(100, 2)]
    public void FillsTheWidth(double width, int columns)
    {
        var (c, cell) = SquareGrid.Fit(width);
        Assert.Equal(columns, c);
        Assert.Equal(width, c * cell, 6);
    }

    [Fact]
    public void UnknownWidthIsSafe() => Assert.Equal(4, SquareGrid.Fit(double.PositiveInfinity).Columns);
}

public class AuditTests
{
    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("a.HEIC", true)]
    [InlineData("a.jpg.exe", false)]
    [InlineData("a.lnk", false)]
    [InlineData("a", false)]
    [InlineData("a.hta", false)]
    public void Only_pictures_are_opened(string name, bool ok) => Assert.Equal(ok, MainWindow.IsPicture(name));

    [Fact]
    public void A_button_message_that_makes_no_sense_is_ignored() =>
        Assert.False(RemoteInput.Handle(new System.Text.Json.Nodes.JsonObject { ["t"] = "btn", ["b"] = "left", ["down"] = "yes" }));
}
