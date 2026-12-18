using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PhoneBridge;

/// <summary>
/// A song's lyrics from LRCLIB (lrclib.net: free and open, no account). Asked only while the lyrics are
/// open, with the song's title, artist, album and length and nothing else.
/// </summary>
public sealed class Lyrics
{
    /// <summary>Times are in milliseconds; a word's end is the next one's start.</summary>
    public sealed record Word(string Text, int Start);
    public sealed record Line(string Text, int Start, int End, IReadOnlyList<Word> Words);

    public IReadOnlyList<Line> Lines { get; init; } = Array.Empty<Line>();
    /// <summary>False when nobody has timed them: just the text.</summary>
    public bool Timed { get; init; }
    public bool Instrumental { get; init; }

    const string Api = "https://lrclib.net/api/";
    const int MaxAnswer = 4_000_000;
    static readonly HttpClient Http = MakeHttp();
    static readonly Dictionary<string, Lyrics> Cache = new(); // UI thread only

    static HttpClient MakeHttp()
    {
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = MaxAnswer };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Nyx");
        return h;
    }

    /// <summary>Null when there are none. Throws when LRCLIB can't be reached.</summary>
    public static async Task<Lyrics?> GetAsync(string title, string artist, string album, int seconds, CancellationToken stop)
    {
        string key = title + "\n" + artist + "\n" + seconds;
        if (Cache.TryGetValue(key, out var had)) return had;
        if (!CanAsk(title, artist)) return null; // a reel or a video: nobody to look under
        Lyrics? best = null;
        if (seconds is > 0 and <= LongestSong)
        {
            var q = $"get?track_name={E(title)}&artist_name={E(artist)}&duration={seconds}" + (album.Length > 0 ? "&album_name=" + E(album) : "");
            best = Read(await Ask(q, stop) as JsonObject);
        }
        if (best is not { Timed: true } and not { Instrumental: true })
        {
            var all = await Ask($"search?track_name={E(Bare(title))}&artist_name={E(FirstArtist(artist))}", stop) as JsonArray;
            best = Pick(all, title, artist, seconds) ?? best;
        }
        if (best == null) return null;
        if (Cache.Count > 30) Cache.Clear();
        return Cache[key] = best;
    }

    /// <summary>LRCLIB refuses an exact look-up for anything longer (in seconds).</summary>
    const int LongestSong = 3600;

    internal static bool CanAsk(string title, string artist) => title.Trim().Length > 0 && FirstArtist(artist).Length > 0;

    /// <summary>LRCLIB's "there's none" and "that's not a song": asking again gets the same answer.</summary>
    internal static bool SaysNone(HttpStatusCode c) => c is HttpStatusCode.NotFound or HttpStatusCode.BadRequest;

    static string E(string s) => Uri.EscapeDataString(s.Length > 200 ? s[..200] : s);

    static async Task<JsonNode?> Ask(string what, CancellationToken stop)
    {
        using var r = await Http.GetAsync(Api + what, stop);
        if (SaysNone(r.StatusCode)) return null;
        r.EnsureSuccessStatusCode();
        var text = await r.Content.ReadAsStringAsync(stop);
        return await Task.Run(() => JsonNode.Parse(text), stop); // a search can be megabytes: not on the window's thread
    }

    // ------------------------------------------------------------------ which song

    /// <summary>The best of a search: same song, artist and (when known) length; timed word by word before by line before not.</summary>
    internal static Lyrics? Pick(JsonArray? all, string title, string artist, int seconds)
    {
        Lyrics? best = null;
        int rank = -1;
        foreach (var o in (all ?? new JsonArray()).OfType<JsonObject>().Take(40))
        {
            if (Plain(Bare(S(o, "trackName"))) != Plain(Bare(title))) continue;
            string a = Plain(S(o, "artistName")), b = Plain(FirstArtist(artist));
            if (b.Length == 0 || (a != b && Plain(FirstArtist(S(o, "artistName"))) != b && a != Plain(artist))) continue;
            if (seconds > 0 && Math.Abs(Num(o, "duration") - seconds) > 3) continue;
            if (Read(o) is not { } l) continue;
            int r = l.Timed ? l.Lines.Any(x => x.Words.Count > 0) ? 2 : 1 : 0;
            if (r > rank) { best = l; rank = r; }
        }
        return best;
    }

    /// <summary>"Song (feat. Someone) - 2011 Remaster" is the same song as "Song".</summary>
    internal static string Bare(string title)
    {
        var t = Regex.Replace(title, @"\s*[\(\[](feat|ft|with)\b[^\)\]]*[\)\]]", "", RegexOptions.IgnoreCase);
        t = Regex.Replace(t, @"\s+[-–]\s+[^-–]*\b(remaster|remastered|mono|stereo|single version|album version|radio edit)\b.*$", "", RegexOptions.IgnoreCase);
        return t.Trim().Length > 0 ? t.Trim() : title.Trim();
    }

    internal static string FirstArtist(string a) => a.Split(new[] { ", ", "; ", " & ", " feat. ", " ft. " }, StringSplitOptions.None)[0].Trim();

    static string Plain(string s) => Regex.Replace(s.Normalize(NormalizationForm.FormKC), @"\s+", " ").Trim().ToLowerInvariant();

    // ------------------------------------------------------------------ reading the answer

    static string S(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue(out string? s) ? s : "";
    static double Num(JsonObject o, string k) => o[k] is JsonValue v && v.TryGetValue(out double d) ? d : 0;

    internal static Lyrics? Read(JsonObject? o)
    {
        if (o == null) return null;
        if (o["instrumental"] is JsonValue v && v.TryGetValue(out bool i) && i) return new Lyrics { Instrumental = true };
        var lines = WordTimed(S(o, "lyricsfile"));
        if (lines.Count == 0) lines = LineTimed(S(o, "syncedLyrics"));
        if (lines.Count > 0) return new Lyrics { Lines = lines, Timed = true };
        var plain = S(o, "plainLyrics").Replace("\r", "").Split('\n').Take(1000).Select(t => new Line(Cut(t.Trim()), 0, 0, Array.Empty<Word>())).ToList();
        return plain.Any(l => l.Text.Length > 0) ? new Lyrics { Lines = plain } : null;
    }

    static string Cut(string s) => s.Length > 300 ? s[..300] : s;

    /// <summary>"[01:02.50] words". A line without words is a pause.</summary>
    internal static List<Line> LineTimed(string lrc)
    {
        var got = new List<(int At, string Text)>();
        foreach (var raw in lrc.Replace("\r", "").Split('\n').Take(1000))
        {
            var m = Regex.Match(raw, @"^((?:\[\d{1,3}:\d{2}(?:[.:]\d{1,3})?\])+)(.*)$");
            if (!m.Success) continue;
            foreach (Match t in Regex.Matches(m.Groups[1].Value, @"\[(\d+):(\d{2})(?:[.:](\d{1,3}))?\]"))
                got.Add((int.Parse(t.Groups[1].Value) * 60000 + int.Parse(t.Groups[2].Value) * 1000 + (t.Groups[3].Success ? int.Parse(t.Groups[3].Value.PadRight(3, '0')) : 0),
                    Cut(m.Groups[2].Value.Trim())));
        }
        got = got.OrderBy(g => g.At).ToList();
        var lines = new List<Line>();
        for (int i = 0; i < got.Count; i++)
            if (got[i].Text.Length > 0)
                lines.Add(new Line(got[i].Text, got[i].At, i + 1 < got.Count ? got[i + 1].At : got[i].At + 6000, Array.Empty<Word>()));
        return lines;
    }

    /// <summary>LRCLIB's own file: each line and each of its words with a start.</summary>
    internal static List<Line> WordTimed(string yaml)
    {
        var lines = new List<Line>();
        if (yaml.Length == 0) return lines;
        bool inLines = false;
        string text = ""; int start = -1, end = -1;
        var words = new List<Word>();
        string? word = null;
        void Done()
        {
            if (start >= 0 && text.Trim().Length > 0)
            {
                // words that don't make up the line (an odd way of writing it) are left out: the line lights up whole
                bool same = words.Count > 0 && string.Concat(words.Select(w => w.Text)).Trim() == text.Trim()
                    && words.Zip(words.Skip(1)).All(p => p.Second.Start >= p.First.Start);
                lines.Add(new Line(Cut(text.Trim()), start, end > start ? end : start + 6000,
                    same && text.Trim().Length <= 300 ? words.ToArray() : Array.Empty<Word>()));
            }
            text = ""; start = end = -1; words.Clear(); word = null;
        }
        foreach (var raw in yaml.Replace("\r", "").Split('\n').Take(20000))
        {
            if (raw.Length > 0 && !char.IsWhiteSpace(raw[0]) && raw[0] != '-') { if (inLines) break; inLines = raw.TrimEnd() == "lines:"; continue; }
            if (!inLines) continue;
            var m = Regex.Match(raw, @"^(\s*)(- )?(text|start_ms|end_ms|words):\s?(.*)$");
            if (!m.Success) { if (raw.Trim().Length > 0 && words.Count > 0) words.Add(new Word("\0", int.MaxValue)); continue; } // a folded text: don't trust the words
            int depth = m.Groups[1].Length + m.Groups[2].Length;
            string k = m.Groups[3].Value, val = m.Groups[4].Value;
            if (depth <= 2)
            {
                if (m.Groups[2].Success) Done();
                if (k == "text") text = Scalar(val);
                else if (k == "start_ms") start = Int(val);
                else if (k == "end_ms") end = Int(val);
            }
            else if (k == "text") word = Scalar(val);
            else if (k == "start_ms" && word != null) { words.Add(new Word(word, Int(val))); word = null; }
        }
        Done();
        return lines.Count <= 1000 && lines.Zip(lines.Skip(1)).All(p => p.Second.Start >= p.First.Start) ? lines : new List<Line>();
    }

    static int Int(string s) => int.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n < 36_000_000 ? n : -1;

    static string Scalar(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && s[0] == '\'' && s[^1] == '\'') return s[1..^1].Replace("''", "'");
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') { try { return JsonNode.Parse(s)?.GetValue<string>() ?? ""; } catch { return ""; } }
        return s;
    }

    /// <summary>The line being sung at this moment (the last that has started), or -1 before the first.</summary>
    public int At(double ms)
    {
        int lo = 0, hi = Lines.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (Lines[mid].Start <= ms) lo = mid + 1; else hi = mid; }
        return lo - 1;
    }
}
