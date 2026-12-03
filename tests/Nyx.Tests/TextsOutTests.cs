using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class TextsOutTests
{
    static readonly DateTime Now = new(2026, 12, 3, 18, 0, 0);
    static SmsItem Phone(string body, int minAgo, bool inbox = false) => new() { Body = body, Time = Now.AddMinutes(-minAgo), Inbox = inbox };
    static SmsItem Mine(string body, int minAgo, TextState s) => new() { Body = body, Time = Now.AddMinutes(-minAgo), FromHere = true, State = s };

    [Fact]
    public void A_text_the_phone_lists_was_sent()
    {
        var mine = Mine("hello ", 3, TextState.Unsure);
        var all = TextsOut.Merge(new[] { Phone("hello", 3) }, new[] { mine }, Now);
        Assert.Single(all);
        Assert.Equal(TextState.Done, mine.State);
    }

    [Fact]
    public void Unsent_texts_survive_a_reload_in_order()
    {
        var all = TextsOut.Merge(new[] { Phone("a", 9, true), Phone("c", 1, true) },
            new[] { Phone("a", 9, true), Mine("b", 5, TextState.Failed) }, Now);
        Assert.Equal(new[] { "a", "b", "c" }, all.Select(i => i.Body));
    }

    [Fact]
    public void The_same_words_twice_match_one_each()
    {
        var all = TextsOut.Merge(new[] { Phone("ok", 2) }, new[] { Mine("ok", 2, TextState.Sending), Mine("ok", 1, TextState.Failed) }, Now);
        Assert.Equal(2, all.Count);
        Assert.Single(all, i => i.State == TextState.Failed);
    }

    [Fact]
    public void A_sent_text_waits_for_Android_to_file_it_then_goes_if_deleted()
    {
        Assert.Single(TextsOut.Merge(Array.Empty<SmsItem>(), new[] { Mine("x", 1, TextState.Done) }, Now));
        Assert.Empty(TextsOut.Merge(Array.Empty<SmsItem>(), new[] { Mine("x", 5, TextState.Done) }, Now));
        // what someone else wrote is never mistaken for yours
        Assert.Equal(2, TextsOut.Merge(new[] { Phone("x", 1, inbox: true) }, new[] { Mine("x", 1, TextState.Failed) }, Now).Count);
    }

    [Fact]
    public void Today_trusts_the_phone_and_adds_the_iPhone()
    {
        var here = Enumerable.Repeat(Now, 100).ToList();
        Assert.Equal(7, MainWindow.CountToday(7, here, Array.Empty<DateTime>(), Now));
        Assert.Equal(8, MainWindow.CountToday(7, here, new[] { Now, Now.AddDays(-1) }, Now));
        Assert.Equal(100, MainWindow.CountToday(null, here, Array.Empty<DateTime>(), Now));
    }

    [Fact]
    public void A_pop_up_you_may_need_is_never_pushed_out()
    {
        var open = new List<(string, bool)> { ("restart", true), ("a", false), ("b", false) };
        Assert.Equal(new[] { 1 }, ToastWindow.Leaving(open, "c"));
        Assert.Equal(new[] { 2 }, ToastWindow.Leaving(open, "b")); // an update takes its own place
        Assert.Empty(ToastWindow.Leaving(open.Take(2).ToList(), "c"));
    }

    [Theory]
    [InlineData("Virtual Display Driver", true)]
    [InlineData("Parsec Virtual Display Adapter", true)]
    [InlineData("NVIDIA GeForce RTX 4070 Laptop GPU", false)]
    [InlineData("DisplayLink USB Device", false)]
    [InlineData("AMD Radeon(TM) Graphics", false)]
    public void Only_a_virtual_display_becomes_the_second_screen(string adapter, bool virt) =>
        Assert.Equal(virt, SecondScreen.IsVirtualName(adapter));
}
