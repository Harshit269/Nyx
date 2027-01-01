using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class ClipSyncTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\t")]
    public void Nothing_worth_sending_is_dropped(string? text) => Assert.Null(ClipSync.Clean(text));

    [Fact]
    public void Ordinary_text_goes_through_unchanged()
    {
        Assert.Equal("hello  world\n", ClipSync.Clean("hello  world\n"));
        Assert.Equal("नमस्ते 👋", ClipSync.Clean("नमस्ते 👋"));
    }

    [Fact]
    public void Huge_text_stays_on_the_laptop()
    {
        Assert.NotNull(ClipSync.Clean(new string('a', ClipSync.MaxChars)));
        Assert.Null(ClipSync.Clean(new string('a', ClipSync.MaxChars + 1)));
    }

    [Fact]
    public void Windows_and_Android_line_ends_count_as_the_same_copy()
    {
        // what the phone sent comes back from the laptop's clipboard with \r\n: no echo
        Assert.True(ClipSync.Same("a\nb\nc", "a\r\nb\r\nc"));
        Assert.False(ClipSync.Same("a\nb", "a\nc"));
    }

    [Fact]
    public void The_same_text_copied_again_goes_again_but_an_echo_doesnt()
    {
        Assert.True(ClipSync.IsEcho("a\r\nb", "a\nb", TimeSpan.FromMilliseconds(300))); // the phone's text, just put on this clipboard
        Assert.False(ClipSync.IsEcho("a\nb", "a\nb", TimeSpan.FromSeconds(5)));         // the phone may hold something else by now
        Assert.False(ClipSync.IsEcho("new", "old", TimeSpan.Zero));
    }
}
