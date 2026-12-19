using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;
using Xunit.Abstractions;

namespace Nyx.Tests;

public class LyricsSourcesTests
{
    readonly ITestOutputHelper _out;
    public LyricsSourcesTests(ITestOutputHelper o) => _out = o;

    static readonly Lyrics.Credit By = new("x", "https://x.example");
    static readonly Lyrics.Wanted Yellow = new("Yellow", "Coldplay", "Parachutes", 267);

    static string File(string body, string dur = "4:26.773") =>
        $"<tt xmlns=\"http://www.w3.org/ns/ttml\" xmlns:ttm=\"http://www.w3.org/ns/ttml#metadata\"><head/><body dur=\"{dur}\"><div>{body}</div></body></tt>";

    // ---------------------------------------------------------------- Apple's files

    [Fact]
    public void Words_syllables_and_backing_singers()
    {
        var l = Lyrics.Ttml(File("<p begin=\"33.522\" end=\"35.789\"><span begin=\"33.522\" end=\"33.8\">Ev</span><span begin=\"33.9\" end=\"34\">ery</span> <span begin=\"34.176\" end=\"35\">star</span>" +
            "<span ttm:role=\"x-bg\"><span begin=\"35\" end=\"36\">(ooh)</span></span></p>\n<p begin=\"1:06.5\" end=\"1:08\">Whole line</p>"), By, 267)!;
        Assert.True(l.Timed);
        Assert.Equal(2, l.Lines.Count);
        Assert.Equal("Every star", l.Lines[0].Text);
        Assert.Equal(new[] { ("Every ", 33522), ("star", 34176) }, l.Lines[0].Words.Select(w => (w.Text, w.Start)));
        Assert.Equal(66500, l.Lines[1].Start);
        Assert.Empty(l.Lines[1].Words);
        Assert.Equal("x", l.From!.Name);
    }

    [Fact]
    public void Words_always_add_up_to_their_line()
    {
        var l = Lyrics.Ttml(File("<p begin=\"1\" end=\"3\">\n  <span begin=\"1\">one</span>\n  <span begin=\"2\">two </span><span begin=\"2.5\">three</span>\n</p><p begin=\"4\" end=\"5\">half <span begin=\"4\">timed</span></p>"), By)!;
        Assert.Equal("one two three", string.Concat(l.Lines[0].Words.Select(w => w.Text)));
        Assert.Equal("one two three", l.Lines[0].Text);
        Assert.Equal("half timed", l.Lines[1].Text);
        Assert.Empty(l.Lines[1].Words);
    }

    [Fact]
    public void A_file_without_times_is_just_the_words()
    {
        var l = Lyrics.Ttml(File("<p>one</p><p>two</p>"), By)!;
        Assert.False(l.Timed);
        Assert.Equal(new[] { "one", "two" }, l.Lines.Select(x => x.Text));
    }

    [Fact]
    public void Another_version_or_junk_is_nothing()
    {
        string p = "<p begin=\"1\" end=\"2\">a</p>";
        Assert.Null(Lyrics.Ttml(File(p, "6:00"), By, 267));
        Assert.NotNull(Lyrics.Ttml(File(p), By, 267));
        Assert.Null(Lyrics.Ttml(File("<p begin=\"500\" end=\"501\">a</p>", ""), By, 267)); // words after it's over
        foreach (var junk in new[] { "", "not xml", "<tt>", "<tt/>", File(""), "<!DOCTYPE tt [<!ENTITY a \"aaaa\">]>" + File("<p begin=\"1\">&a;</p>") })
            Assert.Null(Lyrics.Ttml(junk, By));
    }

    [Theory]
    [InlineData("33.522", 33522)]
    [InlineData("4:26.773", 266773)]
    [InlineData("1:00:01.5", 3601500)]
    [InlineData("12.5s", 12500)]
    [InlineData("500ms", 500)]
    [InlineData("", -1)]
    [InlineData("-5", -1)]
    [InlineData("1e9", -1)]
    [InlineData("99999999", -1)]
    public void Clocks(string s, int ms) => Assert.Equal(ms, Lyrics.Clock(s));

    // ---------------------------------------------------------------- the same song

    [Theory]
    [InlineData("Yellow", "Coldplay", 266.8, true)]
    [InlineData("YELLOW", "coldplay", 0, true)]
    [InlineData("Yellow", "Coldplay", 285, false)]
    [InlineData("Yellow (Live)", "Coldplay", 267, false)]
    [InlineData("Yellow", "Somebody Else", 267, false)]
    [InlineData("Humankind", "Coldplay", 267, false)]
    public void Only_the_same_song(string title, string artist, double seconds, bool same) => Assert.Equal(same, Lyrics.Same(title, artist, seconds, Yellow));

    [Fact]
    public void Film_songs_and_many_singers()
    {
        var w = new Lyrics.Wanted("Kesariya", "Arijit Singh", "", 268);
        Assert.True(Lyrics.Same("Kesariya (From \"Brahmastra\")", "Pritam, Arijit Singh, Amitabh Bhattacharya", 268.2, w));
        Assert.True(Lyrics.Same("Kesariya - From \"Brahmastra\"", "Pritam、Arijit Singh", 268.2, w));
        Assert.False(Lyrics.Same("Kesariya (Lost Frequencies Remix)", "Pritam, Arijit Singh", 268, w));
        Assert.True(Lyrics.Same("Yellow", "Coldplay", 267, Yellow with { Artist = "Coldplay - Topic" }));
        Assert.Equal("Letters (from home)", Lyrics.Bare("Letters (from home)"));
    }

    [Fact]
    public void LrcRed_takes_the_closest_and_never_an_odd_address()
    {
        static JsonObject Hit(string isrc, string t, double d) => new() { ["isrc"] = isrc, ["title"] = t, ["artist"] = "Coldplay", ["duration"] = d };
        var found = new JsonObject { ["hits"] = new JsonArray(Hit("GBAYE2100903", "Humankind", 267), Hit("../../../../x", "Yellow", 267), Hit("GBAYE1600170", "Yellow", 269.2), Hit("GBAYE0000267", "Yellow", 266.77)) };
        Assert.Equal("GBAYE0000267", Lyrics.PickIsrc(found, Yellow));
        Assert.Null(Lyrics.PickIsrc(new JsonObject(), Yellow));
        Assert.Null(Lyrics.PickIsrc(null, Yellow));
    }

    // ---------------------------------------------------------------- the others' answers

    [Fact]
    public void LyricsPlus_words()
    {
        var o = JsonNode.Parse("""{"type":"Word","metadata":{"title":"Yellow","artist":"Coldplay"},"lyrics":[{"time":33522,"duration":2267,"text":"Look at","syllabus":[{"time":33522,"text":"Look "},{"time":33838,"text":"at"},{"time":34000,"text":" (ooh)","isBackground":true}]}]}""")!.AsObject();
        var l = Lyrics.Plus(o, Yellow)!;
        Assert.Equal(new[] { ("Look ", 33522), ("at", 33838) }, l.Lines[0].Words.Select(w => (w.Text, w.Start)));
        Assert.Equal(35789, l.Lines[0].End);
        Assert.Null(Lyrics.Plus(o, Yellow with { Title = "Clocks" }));
        Assert.Null(Lyrics.Plus(new JsonObject(), Yellow));
    }

    static JsonObject UnisonSays(string video, string key, string who) => new()
    {
        ["success"] = true,
        ["data"] = new JsonObject { ["song"] = "Yellow", ["artist"] = "Coldplay", ["videoId"] = video, ["format"] = "lrc", ["lyrics"] = "[00:33.50]Look", ["submitter"] = new JsonObject { ["keyId"] = key, ["displayName"] = who } }
    };

    [Fact]
    public void Unison_is_credited_with_its_sender()
    {
        var c = Lyrics.FromUnison(UnisonSays("9qnqYL0eNNI", "a0056c300d2bf3ee4f720e27804c45e8", "Some\u202Eone\n"), Yellow)!.From!;
        Assert.Equal(("Unison", "https://unison.betterlyrics.org/song/9qnqYL0eNNI", "Someone", "https://unison.betterlyrics.org/curator/a0056c300d2bf3ee4f720e27804c45e8"), (c.Name, c.Url, c.Who, c.WhoUrl));
        var odd = Lyrics.FromUnison(UnisonSays("../../evil?", "javascript:x", new string('a', 200)), Yellow)!.From!;
        Assert.Equal("https://unison.betterlyrics.org/", odd.Url);
        Assert.Equal("", odd.WhoUrl);
        Assert.True(odd.Who.Length <= 41);
    }

    [Fact]
    public void KuGou_without_its_credits()
    {
        static string B(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        var l = Lyrics.FromKuGou(B("\uFEFF[ti:Yellow]\n[00:00.00]Yellow - Coldplay\n[00:08.39]Lyrics by：Guy\n[00:16.79]Composed by: Guy\n[00:33.58]Look at the stars\n[00:40.00]Time：now"), Yellow)!;
        Assert.Equal(new[] { "Look at the stars", "Time：now" }, l.Lines.Select(x => x.Text));
        Assert.Null(Lyrics.FromKuGou("not base64!", Yellow));
        Assert.Null(Lyrics.FromKuGou("", Yellow));
    }

    // ---------------------------------------------------------------- one after another

    static Lyrics Words(bool timed) => new() { Timed = timed, Lines = new[] { new Lyrics.Line("a", 1, 2, Array.Empty<Lyrics.Word>()) } };
    static readonly TimeSpan Each = TimeSpan.FromMilliseconds(150), All = TimeSpan.FromSeconds(10);

    /// <summary>Names are new each time: a service that failed is left alone for a while, by name.</summary>
    static Lyrics.Source Src(List<string> asked, string name, Func<CancellationToken, Task<Lyrics?>> say, string id) =>
        new(name + id, (_, stop) => { asked.Add(name); return say(stop); });

    [Fact]
    public async Task The_first_timed_words_win_and_nobody_else_is_asked()
    {
        var asked = new List<string>(); string id = Guid.NewGuid().ToString();
        var plain = Words(false); var timed = Words(true);
        var got = await Lyrics.AskAll(new[]
        {
            Src(asked, "none", _ => Task.FromResult<Lyrics?>(null), id), Src(asked, "plain", _ => Task.FromResult<Lyrics?>(plain), id),
            Src(asked, "timed", _ => Task.FromResult<Lyrics?>(timed), id), Src(asked, "late", _ => Task.FromResult<Lyrics?>(timed), id),
        }, Yellow, Each, All, default);
        Assert.Same(timed, got);
        Assert.Equal(new[] { "none", "plain", "timed" }, asked);
    }

    [Fact]
    public async Task A_dead_or_slow_one_is_passed_over_then_left_alone()
    {
        var asked = new List<string>(); string id = Guid.NewGuid().ToString();
        var plain = Words(false);
        var all = new[]
        {
            Src(asked, "dead", _ => throw new HttpRequestException(), id), Src(asked, "slow", async stop => { await Task.Delay(60_000, stop); return null; }, id),
            Src(asked, "plain", _ => Task.FromResult<Lyrics?>(plain), id),
        };
        Assert.Same(plain, await Lyrics.AskAll(all, Yellow, Each, All, default));
        Assert.Same(plain, await Lyrics.AskAll(all, Yellow, Each, All, default));
        Assert.Equal(new[] { "dead", "slow", "plain", "plain" }, asked);
    }

    [Fact]
    public async Task No_internet_is_said_and_everyone_is_asked_again()
    {
        var asked = new List<string>(); string id = Guid.NewGuid().ToString();
        var all = new[] { Src(asked, "a", _ => throw new HttpRequestException(), id), Src(asked, "b", _ => throw new HttpRequestException(), id) };
        for (int i = 0; i < 2; i++) await Assert.ThrowsAsync<HttpRequestException>(() => Lyrics.AskAll(all, Yellow, Each, All, default));
        Assert.Equal(new[] { "a", "b", "a", "b" }, asked);
    }

    [Fact]
    public async Task The_next_song_stops_it()
    {
        var asked = new List<string>(); string id = Guid.NewGuid().ToString();
        using var stop = new CancellationTokenSource();
        var t = Lyrics.AskAll(new[]
        {
            Src(asked, "a", async s => { stop.Cancel(); await Task.Delay(60_000, s); return null; }, id), Src(asked, "b", _ => Task.FromResult<Lyrics?>(null), id),
        }, Yellow, TimeSpan.FromSeconds(30), All, stop.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
        Assert.Equal(new[] { "a" }, asked);
    }

    // ---------------------------------------------------------------- the real services (only when NYX_TEST_LYRICS is set)

    [Fact]
    public async Task The_real_ones()
    {
        if (Environment.GetEnvironmentVariable("NYX_TEST_LYRICS") is null or "") return;
        var songs = new Lyrics.Wanted[]
        {
            Yellow, new("Kesariya", "Arijit Singh", "", 268), new("Tum Hi Ho", "Arijit Singh", "", 262), new("Apna Bana Le", "Sachin-Jigar, Arijit Singh", "", 261),
            new("Blinding Lights", "The Weeknd", "After Hours", 200), new("Chaiyya Chaiyya", "Sukhwinder Singh, Sapna Awasthi", "", 407), new("zzqq nothing", "nobody zzqq", "", 200),
        };
        foreach (var w in songs)
        {
            foreach (var s in Lyrics.Sources)
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var clock = System.Diagnostics.Stopwatch.StartNew();
                string said;
                try
                {
                    var l = await s.Ask(w, stop.Token);
                    said = l == null ? "none" : $"{(l.Timed ? "timed" : "plain")}, {l.Lines.Count} lines, {l.Lines.Count(x => x.Words.Count > 0)} by word, first at {l.Lines[0].Start}, {l.From!.Url} {l.From.Who}";
                    if (l != null) foreach (var x in l.Lines.Where(x => x.Words.Count > 0)) Assert.Equal(x.Text.Trim(), string.Concat(x.Words.Select(y => y.Text)).Trim());
                }
                catch (Exception ex) when (ex is not Xunit.Sdk.XunitException) { said = ex.GetType().Name + ": " + ex.Message; }
                _out.WriteLine($"{w.Title,-16} {s.Name,-13} {clock.ElapsedMilliseconds,5} ms  {said}");
            }
            var best = await Lyrics.GetAsync(w.Title, w.Artist, w.Album, w.Seconds, default);
            _out.WriteLine($"{w.Title,-16} ==> {best?.From?.Name ?? "none"}");
        }
    }
}
