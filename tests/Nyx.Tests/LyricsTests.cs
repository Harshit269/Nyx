using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class LyricsTests
{
    const string Yaml = "version: '1.0'\nmetadata:\n  title: A\nlines:\n- text: 'Hello, it''s me'\n  start_ms: 1000\n  end_ms: 2000\n  words:\n  - text: 'Hello, '\n    start_ms: 1000\n  - text: 'it''s '\n    start_ms: 1300\n  - text: me\n    start_ms: 1600\n- text: Second line\n  start_ms: 3000\n  end_ms: 4000\n  words:\n  - text: 'Other '\n    start_ms: 3000\nplain: x\n";

    [Fact]
    public void Words_with_times()
    {
        var l = Lyrics.WordTimed(Yaml);
        Assert.Equal(2, l.Count);
        Assert.Equal("Hello, it's me", l[0].Text);
        Assert.Equal(new[] { 1000, 1300, 1600 }, l[0].Words.Select(w => w.Start));
        Assert.Equal(2000, l[0].End);
        Assert.Empty(l[1].Words); // they aren't that line's
    }

    [Fact]
    public void Lines_with_times()
    {
        var l = Lyrics.LineTimed("[ar:x]\n[00:05.50] two\r\n[00:01.2]one\n[00:07.00]\n[00:09.00][00:20.00]again");
        Assert.Equal(new[] { (1200, "one"), (5500, "two"), (9000, "again"), (20000, "again") }, l.Select(x => (x.Start, x.Text)));
        Assert.Equal(7000, l[1].End);
    }

    [Theory]
    [InlineData("")]
    [InlineData("lines:\n- text: a\n  start_ms: x\n")]
    [InlineData("lines:\n- text: b\n  start_ms: 900\n- text: a\n  start_ms: 100\n")]
    public void Junk_is_nothing(string s) => Assert.Empty(Lyrics.WordTimed(s));

    [Fact]
    public void The_line_now()
    {
        var l = new Lyrics { Timed = true, Lines = Lyrics.LineTimed("[00:01.00]a\n[00:02.00]b\n[00:03.00]c") };
        Assert.Equal(new[] { -1, 0, 0, 1, 2 }, new double[] { 999, 1000, 1999, 2000, 99999 }.Select(l.At));
    }

    static JsonObject Song(string t, string a, double d, string synced) => new() { ["trackName"] = t, ["artistName"] = a, ["duration"] = d, ["syncedLyrics"] = synced, ["plainLyrics"] = "x" };

    [Fact]
    public void Only_the_same_song()
    {
        var all = new JsonArray(Song("Other", "Bean", 180, "[00:01.00]no"), Song("Night", "Someone", 180, "[00:01.00]no"), Song("Night", "Bean", 240, "[00:01.00]no"), Song("night", "bean", 181, "[00:01.00]yes"));
        Assert.Equal("yes", Lyrics.Pick(all, "Night (feat. Z) - 2011 Remaster", "Bean, Z", 180)!.Lines[0].Text);
        Assert.Null(Lyrics.Pick(all, "Nigh", "Bean", 180));
        Assert.Null(Lyrics.Pick(null, "Night", "Bean", 180));
    }

    [Theory]
    [InlineData("Song - Live", "Song - Live")]
    [InlineData("Song - Remastered 2009", "Song")]
    [InlineData("Song (with Bean)", "Song")]
    [InlineData("(feat. x)", "(feat. x)")]
    public void Bare_title(string a, string b) => Assert.Equal(b, Lyrics.Bare(a));

    [Fact]
    public void Untimed_and_instrumental()
    {
        Assert.False(Lyrics.Read(new JsonObject { ["plainLyrics"] = "a\nb" })!.Timed);
        Assert.True(Lyrics.Read(new JsonObject { ["instrumental"] = true })!.Instrumental);
        Assert.Null(Lyrics.Read(new JsonObject { ["plainLyrics"] = "" }));
    }

    [Theory]
    [InlineData("Yellow", "Coldplay", true)]
    [InlineData("A reel", "", false)] // LRCLIB answers 400 to these, however often it's asked
    [InlineData("A reel", "  ", false)]
    [InlineData(" ", "Coldplay", false)]
    public void Only_songs_with_an_artist_are_asked_for(string title, string artist, bool ask) => Assert.Equal(ask, Lyrics.CanAsk(title, artist));

    [Fact]
    public async Task No_artist_means_no_lyrics_not_no_internet() =>
        Assert.Null(await Lyrics.GetAsync("A reel", "", "", 30, new CancellationToken(true))); // a request would throw

    [Theory]
    [InlineData(404, true)]
    [InlineData(400, true)]
    [InlineData(429, false)]
    [InlineData(503, false)]
    public void A_refusal_is_final_but_an_outage_is_not(int code, bool none) => Assert.Equal(none, Lyrics.SaysNone((System.Net.HttpStatusCode)code));

    [Fact]
    public void Outages_are_asked_about_less_and_less()
    {
        Assert.Equal(new[] { 20.0, 40, 80, 160, 300, 300 }, new[] { 0, 1, 2, 3, 4, 500 }.Select(t => IslandData.LyricsWait(t).TotalSeconds));
    }
}
