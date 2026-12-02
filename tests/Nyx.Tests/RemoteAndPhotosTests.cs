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
