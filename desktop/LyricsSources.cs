using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PhoneBridge;

/// <summary>
/// Where the words come from: six open services, asked one after another until one has them timed. Each is
/// sent the song's title, artist, album and length and nothing else (no account, no key, no cookies).
/// What comes back is a stranger's text: it's only ever read as words and times.
/// </summary>
public sealed partial class Lyrics
{
    /// <summary>Who to thank, shown with the words. Unison asks for itself and whoever sent the words in, both as links.</summary>
    public sealed record Credit(string Name, string Url, string Who = "", string WhoUrl = "");
    public Credit? From { get; init; }

    internal sealed record Wanted(string Title, string Artist, string Album, int Seconds);
    internal sealed record Source(string Name, Func<Wanted, CancellationToken, Task<Lyrics?>> Ask);

    const string Unison = "Unison", LyricsPlus = "LyricsPlus";

    /// <summary>In the order they're asked.</summary>
    internal static readonly Source[] Sources =
    {
        new("lrc.red", AskLrcRed), new("BetterLyrics", AskBetter), new(LyricsPlus, AskPlus),
        new(Unison, AskUnison), new("LRCLIB", AskLrclib), new("KuGou", AskKuGou),
    };

    static readonly string[] PlusHosts = { "lyricsplus.prjktla.my.id", "lyricsplus.binimum.org" };
    static readonly string[] UnisonHosts = { "unison.betterlyrics.org", "unison.boidu.dev" };

    static readonly TimeSpan OneSource = TimeSpan.FromSeconds(8), AllSources = TimeSpan.FromSeconds(25), Rest = TimeSpan.FromMinutes(5);
    static readonly Dictionary<string, DateTime> Resting = new(); // a server that didn't answer, and till when it's left alone

    static bool IsResting(string who) { lock (Resting) return Resting.TryGetValue(who, out var t) && DateTime.UtcNow < t; }
    static void LetRest(string who) { lock (Resting) Resting[who] = DateTime.UtcNow + Rest; }

    /// <summary>
    /// The first timed words any of them has; else the first untimed; else null when at least one could say
    /// there are none. Throws when none of them could be reached.
    /// </summary>
    internal static async Task<Lyrics?> AskAll(IReadOnlyList<Source> sources, Wanted song, TimeSpan each, TimeSpan all, CancellationToken stop)
    {
        Lyrics? best = null;
        bool answered = false;
        Exception? trouble = null;
        var failed = new List<string>();
        using var whole = CancellationTokenSource.CreateLinkedTokenSource(stop);
        whole.CancelAfter(all);
        foreach (var s in sources)
        {
            if (whole.IsCancellationRequested) break;
            if (IsResting(s.Name)) continue;
            using var one = CancellationTokenSource.CreateLinkedTokenSource(whole.Token);
            one.CancelAfter(each);
            try
            {
                var got = await s.Ask(song, one.Token);
                answered = true;
                if (got is { Timed: true } or { Instrumental: true }) { best = got; break; }
                best ??= got;
            }
            catch (Exception ex)
            {
                stop.ThrowIfCancellationRequested(); // the song changed: nobody's fault
                trouble = ex;
                if (!whole.IsCancellationRequested) failed.Add(s.Name); // out of time altogether isn't this one's fault
            }
        }
        stop.ThrowIfCancellationRequested();
        // if the others answered, it's that service and not the internet
        if (answered) foreach (var f in failed) LetRest(f);
        if (best == null && !answered)
        {
            lock (Resting) foreach (var s in sources) Resting.Remove(s.Name);
            throw new HttpRequestException("No lyrics service answered", trouble);
        }
        return best;
    }

    // ------------------------------------------------------------------ the same song?

    static string[] Artists(string a) =>
        Regex.Split(a, @"\s*(?:,|;|&|/|\bfeat\.?|\bft\.?)\s+|、", RegexOptions.IgnoreCase).Select(Artist).Where(x => x.Length > 0).ToArray();

    // YouTube's own channels: "Coldplay - Topic"
    static string Artist(string a) => Plain(Regex.Replace(a, @"\s+-\s+Topic$", "", RegexOptions.IgnoreCase));

    /// <summary>Same title, at least one artist in common, and (when both are known) the same length.</summary>
    internal static bool Same(string title, string artist, double seconds, Wanted w)
    {
        if (Plain(Bare(title)) != Plain(Bare(w.Title))) return false;
        if (Plain(artist) != Plain(w.Artist) && !Artists(artist).Intersect(Artists(w.Artist)).Any()) return false;
        return w.Seconds <= 0 || seconds <= 0 || Math.Abs(seconds - w.Seconds) <= 3;
    }

    // ------------------------------------------------------------------ the six (LRCLIB is in Lyrics.cs)

    static async Task<Lyrics?> AskLrcRed(Wanted w, CancellationToken stop)
    {
        string artist = FirstArtist(w.Artist);
        var found = await GetJson(w.Seconds is > 0 and <= LongestSong
            ? $"https://lrc.red/match.json?title={E(Bare(w.Title))}&artist={E(artist)}&duration={w.Seconds}"
            : $"https://lrc.red/search.json?q={E(Bare(w.Title) + " " + artist)}", stop) as JsonObject;
        if (PickIsrc(found, w) is not { } isrc) return null;
        return await GetText($"https://lrc.red/s/{isrc}.ttml", stop) is { } ttml
            ? await Task.Run(() => Ttml(ttml, new("lrc.red", "https://lrc.red/s/" + isrc)), stop) : null;
    }

    internal static string? PickIsrc(JsonObject? found, Wanted w) =>
        (found?["hits"] as JsonArray ?? new()).OfType<JsonObject>().Take(40)
            .Where(h => Regex.IsMatch(S(h, "isrc"), "^[A-Za-z0-9]{12}$") && Same(S(h, "title"), S(h, "artist"), Num(h, "duration"), w))
            .OrderBy(h => w.Seconds > 0 ? Math.Abs(Num(h, "duration") - w.Seconds) : 0).Select(h => S(h, "isrc")).FirstOrDefault();

    static async Task<Lyrics?> AskBetter(Wanted w, CancellationToken stop)
    {
        var o = await GetJson($"https://lyrics-api.boidu.dev/getLyrics?s={E(Bare(w.Title))}&a={E(w.Artist)}"
            + (w.Album.Length > 0 ? "&al=" + E(w.Album) : "") + (w.Seconds > 0 ? "&d=" + w.Seconds : ""), stop) as JsonObject;
        if (o == null) return null;
        // it doesn't say which song it found: its length does
        return await Task.Run(() => Ttml(S(o, "ttml"), new("BetterLyrics", "https://betterlyrics.org"), w.Seconds), stop);
    }

    static async Task<Lyrics?> AskPlus(Wanted w, CancellationToken stop)
    {
        var o = await FirstHost(PlusHosts, $"/v2/lyrics/get?title={E(w.Title)}&artist={E(w.Artist)}"
            + (w.Album.Length > 0 ? "&album=" + E(w.Album) : "") + (w.Seconds > 0 ? "&duration=" + w.Seconds : ""), stop);
        return o == null ? null : await Task.Run(() => Plus(o, w), stop);
    }

    static async Task<Lyrics?> AskUnison(Wanted w, CancellationToken stop)
    {
        var o = await FirstHost(UnisonHosts, $"/lyrics?song={E(Bare(w.Title))}&artist={E(FirstArtist(w.Artist))}" + (w.Seconds > 0 ? "&duration=" + w.Seconds : ""), stop);
        return o == null ? null : await Task.Run(() => FromUnison(o, w), stop);
    }

    static async Task<Lyrics?> AskKuGou(Wanted w, CancellationToken stop)
    {
        if (w.Seconds <= 0) return null; // it only looks by length
        var found = await GetJson($"https://lyrics.kugou.com/search?ver=1&man=yes&client=pc&hash=&duration={w.Seconds * 1000L}&keyword={E(FirstArtist(w.Artist) + " - " + Bare(w.Title))}", stop) as JsonObject;
        var c = (found?["candidates"] as JsonArray ?? new()).OfType<JsonObject>().Take(40).FirstOrDefault(x => Same(S(x, "song"), S(x, "singer"), Num(x, "duration") / 1000, w));
        if (c == null) return null;
        var got = await GetJson($"https://lyrics.kugou.com/download?ver=1&client=pc&id={E(S(c, "id"))}&accesskey={E(S(c, "accesskey"))}&fmt=lrc&charset=utf8", stop) as JsonObject;
        return got == null ? null : await Task.Run(() => FromKuGou(S(got, "content"), w), stop);
    }

    // ------------------------------------------------------------------ asking

    static async Task<string?> GetText(string url, CancellationToken stop)
    {
        using var r = await Http.GetAsync(url, stop);
        // 401: BetterLyrics only gives out songs it already has, unless you have its own key
        if (SaysNone(r.StatusCode) || r.StatusCode == HttpStatusCode.Unauthorized) return null;
        r.EnsureSuccessStatusCode();
        return await r.Content.ReadAsStringAsync(stop);
    }

    static async Task<JsonNode?> GetJson(string url, CancellationToken stop)
    {
        var text = await GetText(url, stop);
        return text == null ? null : await Task.Run(() => JsonNode.Parse(text), stop); // can be megabytes: not on the window's thread
    }

    /// <summary>The main server, or its backup when that one's down. "I don't have it" counts as an answer.</summary>
    static async Task<JsonObject?> FirstHost(string[] hosts, string path, CancellationToken stop)
    {
        Exception? trouble = null;
        foreach (var h in hosts.OrderBy(IsResting).ToArray()) // stable: the main one first, unless it's resting
        {
            using var one = CancellationTokenSource.CreateLinkedTokenSource(stop);
            one.CancelAfter(OneSource / 2); // leaves time for the other one
            try { return await GetJson("https://" + h + path, one.Token) as JsonObject; }
            catch (Exception ex) when (!stop.IsCancellationRequested) { trouble = ex; LetRest(h); }
        }
        throw trouble ?? new HttpRequestException();
    }

    // ------------------------------------------------------------------ reading

    internal static Lyrics? Plus(JsonObject o, Wanted w)
    {
        if (o["metadata"] is JsonObject m && S(m, "title").Length > 0 && !Same(S(m, "title"), S(m, "artist"), 0, w)) return null;
        var lines = new List<Line>();
        foreach (var l in (o["lyrics"] as JsonArray ?? new()).OfType<JsonObject>().Take(1000))
        {
            var parts = (l["syllabus"] as JsonArray ?? new()).OfType<JsonObject>().Take(300)
                .Where(p => !(p["isBackground"] is JsonValue v && v.TryGetValue(out bool b) && b)).Select(p => (S(p, "text"), Ms(Num(p, "time")))).ToList();
            int start = Ms(Num(l, "time"));
            AddLine(lines, S(l, "text"), start, start + Ms(Num(l, "duration")), parts);
        }
        return Finish(lines, S(o, "type") != "None", new(LyricsPlus, "https://github.com/ibratabian17/lyricsplus"), w.Seconds);
    }

    internal static Lyrics? FromUnison(JsonObject o, Wanted w)
    {
        if (o["data"] is not JsonObject d || !Same(S(d, "song"), S(d, "artist"), 0, w)) return null;
        var by = d["submitter"] as JsonObject ?? new();
        string video = S(d, "videoId"), key = S(by, "keyId");
        var credit = new Credit(Unison, "https://unison.betterlyrics.org/" + (Regex.IsMatch(video, "^[A-Za-z0-9_-]{6,20}$") ? "song/" + video : ""),
            CleanName(S(by, "displayName")), Regex.IsMatch(key, "^[A-Fa-f0-9]{16,128}$") ? "https://unison.betterlyrics.org/curator/" + key : "");
        string text = S(d, "lyrics");
        if (S(d, "format") == "ttml") return Ttml(text, credit, w.Seconds);
        var timed = LineTimed(text);
        if (timed.Count > 0) return Finish(timed, true, credit, w.Seconds);
        return Finish(text.Replace("\r", "").Split('\n').Take(1000).Select(t => new Line(Cut(t.Trim()), 0, 0, Array.Empty<Word>())).ToList(), false, credit, 0);
    }

    /// <summary>A name somebody chose: one short line, nothing that turns the text around.</summary>
    internal static string CleanName(string s)
    {
        s = string.Concat(s.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format)).Trim();
        return s.Length > 40 ? s[..40].TrimEnd() + "…" : s;
    }

    internal static Lyrics? FromKuGou(string base64, Wanted w)
    {
        string lrc;
        try { lrc = Encoding.UTF8.GetString(Convert.FromBase64String(base64)); } catch (FormatException) { return null; }
        var lines = LineTimed(lrc.TrimStart('\uFEFF'));
        // it begins with the song's name, then who wrote it ("Composed by：Someone"), before the words
        int skip = 0;
        while (skip < lines.Count && skip < 20 && (Regex.IsMatch(lines[skip].Text, @"：|\bby\s*:", RegexOptions.IgnoreCase)
            || (skip == 0 && lines[0].Text.Contains(" - ") && Plain(lines[0].Text).Contains(Plain(Bare(w.Title)))))) skip++;
        return Finish(lines.Skip(skip).ToList(), true, new("KuGou", "https://www.kugou.com"), w.Seconds);
    }

    /// <summary>
    /// Apple's lyric files, which lrc.red, BetterLyrics and Unison use: a p for each line, a span for each
    /// word or part of one. <paramref name="seconds"/> is the song's length, when the file should be checked against it.
    /// </summary>
    internal static Lyrics? Ttml(string xml, Credit from, int seconds = 0)
    {
        if (xml.Length == 0) return null;
        XElement root;
        try
        {
            using var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxAnswer });
            root = XElement.Load(r, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException) { return null; }
        var body = root.Elements().FirstOrDefault(e => e.Name.LocalName == "body");
        if (body == null) return null;
        int length = Clock(Attr(body, "dur"));
        if (seconds > 0 && length > 0 && Math.Abs(length / 1000.0 - seconds) > 5) return null; // another version
        var lines = new List<Line>();
        bool timed = true;
        foreach (var p in body.Descendants().Where(e => e.Name.LocalName == "p").Take(1000))
        {
            var parts = new List<(string Text, int Start)>();
            Parts(p, parts, backing: false);
            if (parts.All(x => string.IsNullOrWhiteSpace(x.Text))) { parts.Clear(); Parts(p, parts, backing: true); } // only the backing singers
            int start = Clock(Attr(p, "begin")), end = Clock(Attr(p, "end"));
            if (start < 0) start = parts.Where(x => x.Start >= 0).Select(x => x.Start).DefaultIfEmpty(-1).First();
            if (start < 0) timed = false;
            AddLine(lines, string.Concat(parts.Select(x => x.Text)), Math.Max(0, start), end, parts);
        }
        return Finish(lines, timed, from, seconds);
    }

    static void Parts(XElement e, List<(string Text, int Start)> to, bool backing, int deep = 0)
    {
        if (deep > 8) return;
        foreach (var n in e.Nodes())
        {
            if (n is XText t) to.Add((t.Value, -1));
            else if (n is XElement x)
            {
                string role = Attr(x, "role");
                if (role is "x-translation" or "x-roman" || (role == "x-bg" && !backing)) continue;
                if (x.Name.LocalName == "br") to.Add((" ", -1));
                else if (x.HasElements) Parts(x, to, backing, deep + 1);
                else to.Add((x.Value, Clock(Attr(x, "begin"))));
            }
        }
    }

    static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

    /// <summary>"12.5", "12.5s", "500ms", "1:02.5" or "1:02:03.5" in milliseconds; -1 for anything else.</summary>
    internal static int Clock(string s)
    {
        s = s.Trim();
        double unit = 1000;
        if (s.EndsWith("ms", StringComparison.Ordinal)) { unit = 1; s = s[..^2]; }
        else if (s.EndsWith('s')) s = s[..^1];
        var parts = s.Split(':');
        if (parts.Length > 3) return -1;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double v)) return -1;
            total = total * 60 + v;
        }
        total *= unit;
        return total < 36_000_000 ? (int)Math.Round(total) : -1;
    }

    static int Ms(double v) => v is > 0 and < 36_000_000 ? (int)Math.Round(v) : 0;

    /// <summary>
    /// Puts a line together from its timed parts. Parts with no space between them are one word ("ev" "ery"),
    /// and its words always add up to the line exactly: the looks light it up by counting letters.
    /// </summary>
    static void AddLine(List<Line> lines, string text, int start, int end, List<(string Text, int Start)> parts)
    {
        text = Cut(Regex.Replace(text, @"\s+", " ").Trim());
        if (text.Length == 0) return;
        var words = new List<Word>();
        bool open = false, good = true; // open: the last word can still grow
        foreach (var (raw, at) in parts)
        {
            string t = Regex.Replace(raw, @"\s+", " ");
            if (t.Length == 0) continue;
            if (t[0] == ' ')
            {
                if (words.Count > 0 && !words[^1].Text.EndsWith(' ')) words[^1] = words[^1] with { Text = words[^1].Text + " " };
                open = false;
                t = t[1..];
                if (t.Length == 0) continue;
            }
            if (open) words[^1] = words[^1] with { Text = words[^1].Text + t };
            else if (at < 0) { good = false; break; } // words with no time of their own: the line lights up whole
            else words.Add(new Word(t, at));
            open = !t.EndsWith(' ');
        }
        if (words.Count > 0) words[^1] = words[^1] with { Text = words[^1].Text.TrimEnd() };
        good &= words.Count > 0 && string.Concat(words.Select(x => x.Text)) == text && words.Zip(words.Skip(1)).All(p => p.Second.Start >= p.First.Start);
        lines.Add(new Line(text, start, end > start ? end : start + 6000, good ? words : Array.Empty<Word>()));
    }

    static Lyrics? Finish(List<Line> lines, bool timed, Credit from, int seconds)
    {
        if (!lines.Any(l => l.Text.Length > 0)) return null;
        if (!timed || lines.All(l => l.Start == 0))
            return new Lyrics { Lines = lines.Select(l => new Line(l.Text, 0, 0, Array.Empty<Word>())).ToList(), From = from };
        var sorted = lines.OrderBy(l => l.Start).ToList();
        if (seconds > 0 && sorted[^1].Start > (seconds + 5) * 1000L) return null; // words after the song is over: not this song
        return new Lyrics { Lines = sorted, Timed = true, From = from };
    }
}
