using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// Everything the island's tiles show, in one place, so the island and its copy in Settings
/// always agree: this laptop's music, the timer, what you copied, how busy the laptop is and the
/// phone. Lives on the UI thread. The clipboard list is kept in memory only, never saved.
/// </summary>
public static class IslandData
{
    // ------------------------------------------------------------------ the layout

    static IslandLayout? _layout;

    public static IslandLayout Layout => _layout ??= new IslandLayout(AppPrefs.GetText("island", ""), t => AppPrefs.SetText("island", t));

    // ------------------------------------------------------------------ what the app around it does

    /// <summary>Runs an action that needs the main window (find phone, send a file...).</summary>
    public static Action<string>? Act;

    /// <summary>Whether focus is on now (the main window knows).</summary>
    public static Func<bool>? FocusOn;

    /// <summary>A short message in the pill for a moment: (icon, text, red).</summary>
    public static event Action<string, string, bool>? Peeked;

    public static void Peek(string icon, string text, bool red = false) => Peeked?.Invoke(icon, text, red);

    /// <summary>Something any tile shows changed; tiles read what they need again.</summary>
    public static event Action? Changed;
    /// <summary>The timer just reached zero.</summary>
    public static event Action? TimerDone;

    static void Tell() => Changed?.Invoke();

    // ------------------------------------------------------------------ phone

    public sealed record PhoneNow(string Name, bool On, int Battery, bool Charging);

    public static PhoneNow Phone { get; private set; } = new("No phone", false, -1, false);

    public static void SetPhone(string name, bool on, int battery, bool charging)
    {
        var p = new PhoneNow(name, on, battery, charging);
        if (p == Phone) return;
        bool linked = on && !Phone.On && Phone.Name != "No phone" || on && !Phone.On;
        bool lost = !on && Phone.On;
        Phone = p;
        Tell();
        if (linked) Peek("phone", name + " linked");
        else if (lost) Peek("phone", "Phone unlinked");
    }

    // ------------------------------------------------------------------ music

    public sealed record Song(string Title, string Artist, string App, bool Playing, long Pos, long Length, bool CanSeek, bool CanNext, bool CanPrev, DateTime At, string Album = "")
    {
        /// <summary>Where it is now, counting time since the app last said.</summary>
        public long Now => Length <= 0 ? 0 : Math.Clamp(Pos + (Playing ? (long)(DateTime.UtcNow - At).TotalMilliseconds : 0), 0, Length);
    }

    static LaptopMedia? _media;
    public static Song? Music { get; private set; }
    public static BitmapSource? Art { get; private set; }

    static void StartMusic()
    {
        if (_media != null) return;
        var m = _media = new LaptopMedia();
        m.Changed += o => Application.Current?.Dispatcher.InvokeAsync(() => { if (ReferenceEquals(m, _media)) OnMusic(o); });
        _ = m.StartAsync();
    }

    static void StopMusic()
    {
        if (_media == null) return;
        var m = _media;
        _media = null;
        m.Dispose();
        Music = null;
        Art = null;
    }

    static void OnMusic(JsonObject o)
    {
        if (_media == null) return;
        if (o["none"] != null) { Music = null; Art = null; WantLyrics(); Tell(); return; }
        string Str(string k) => o[k]?.ToString() ?? "";
        bool B(string k) { try { return o[k]?.GetValue<bool>() == true; } catch { return false; } }
        long L(string k) { try { return o[k]?.GetValue<long>() ?? 0; } catch { return 0; } }
        var was = Music;
        Music = new Song(Str("title"), Str("artist"), Str("app"), B("playing"), L("pos"), L("dur"), B("canSeek"), B("canNext"), B("canPrev"), DateTime.UtcNow, Str("album"));
        if (o["art"]?.ToString() is { Length: > 0 } b64) Art = Picture(b64);
        else if (was == null || was.Title != Music.Title || was.Artist != Music.Artist) Art = null; // a new song brings its own
        WantLyrics();
        if (Music.Playing && (was == null || was.Title != Music.Title) && LyricLine() == null) Peek("music", Music.Title + (Music.Artist.Length > 0 ? " · " + Music.Artist : ""));
        Tell();
    }

    public static void MusicCommand(string cmd, int pos = 0)
    {
        if (_media == null) return;
        _ = _media.CommandAsync(cmd, pos);
        if (Music != null && cmd == "play_pause") { Music = Music with { Playing = !Music.Playing, Pos = Music.Now, At = DateTime.UtcNow }; Tell(); }
    }

    static BitmapSource? Picture(string b64)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new MemoryStream(Convert.FromBase64String(b64));
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ lyrics

    /// <summary>Whether the line being sung shows at the top (asked for like the lyrics player does).</summary>
    public static bool LyricsOn => AppPrefs.Get("islandLyrics", false); // it sends each song's name to the lyrics services: yours to switch on

    static Lyrics? _lyrics;
    static string _lyricsFor = "";
    static CancellationTokenSource? _lyricsStop;

    /// <summary>The song's timed lyrics, once found.</summary>
    public static Lyrics? SongLyrics => _lyrics;

    /// <summary>The lyrics setting changed: look again (or stop).</summary>
    public static void LyricsChanged() { _lyricsFor = "-"; WantLyrics(); Tell(); }

    /// <summary>A new song: its lyrics are asked for once (only while an island is up and the setting is on).</summary>
    static void WantLyrics()
    {
        var m = Music;
        string key = m == null || !LyricsOn || _users == 0 ? "" : m.Title + "\u0001" + m.Artist;
        if (key == _lyricsFor) return;
        _lyricsFor = key;
        _lyrics = null;
        _lyricsStop?.Cancel();
        _lyricsStop = null;
        if (key.Length == 0 || m!.Title.Length == 0) return;
        var stop = _lyricsStop = new CancellationTokenSource();
        _ = FetchLyrics(m, key, stop.Token);
    }

    /// <summary>20 seconds, then twice as long each time, up to 5 minutes.</summary>
    internal static TimeSpan LyricsWait(int tries) => TimeSpan.FromSeconds(Math.Min(300, 20 << Math.Min(tries, 4)));

    static async Task FetchLyrics(Song m, string key, CancellationToken stop)
    {
        for (int tries = 0; ; tries++)
        {
            try
            {
                var got = await Lyrics.GetAsync(m.Title, m.Artist, m.Album, (int)Math.Round(m.Length / 1000.0), stop, credited: false); // one line at the top: no room for names
                if (stop.IsCancellationRequested || key != _lyricsFor) return;
                _lyrics = got is { Timed: true, Instrumental: false, Lines.Count: > 0 } ? got : null;
                Tell();
                return;
            }
            catch (Exception ex)
            {
                if (stop.IsCancellationRequested) return;
                // no connection just now (or too slow): ask again in a while, if it's still the same song
                if (tries == 0) Diag.Log("island: lyrics: " + ex.GetType().Name);
            }
            try { await Task.Delay(LyricsWait(tries), stop); } catch (OperationCanceledException) { return; }
            if (key != _lyricsFor) return;
        }
    }

    static DateTime _playedAt;

    /// <summary>
    /// What the island shows while a song with lyrics is on, steadily: the line being sung; in a gap,
    /// the last one (not being sung); before the first, the song's name. Null once the music has
    /// stopped for a few seconds (a short "paused" from the app while it changes song doesn't count).
    /// </summary>
    public static (int At, string Text, bool Sung)? LyricShown()
    {
        var l = _lyrics;
        var m = Music;
        if (l == null || m == null) return null;
        if (m.Playing) _playedAt = DateTime.UtcNow;
        else if (DateTime.UtcNow - _playedAt > TimeSpan.FromSeconds(2.5)) return null;
        long now = m.Now;
        int i = l.At(now);
        for (int k = i; k >= 0; k--)
        {
            var line = l.Lines[k];
            string text = line.Text.Trim();
            if (text.Length == 0) continue;
            bool sung = k == i && m.Playing && !(line.End > line.Start && now > line.End + 800);
            return (k, text, sung);
        }
        return (-1, m.Title, false);
    }

    /// <summary>The line being sung now (its place and words), or null: nothing playing, no lyrics, or a gap.</summary>
    public static (int At, string Text)? LyricLine()
    {
        var l = _lyrics;
        var m = Music;
        if (l == null || m is not { Playing: true }) return null;
        long now = m.Now;
        int i = l.At(now);
        if (i < 0) return null;
        var line = l.Lines[i];
        string text = line.Text.Trim();
        if (text.Length == 0 || (line.End > line.Start && now > line.End + 800)) return null; // a pause between lines
        return (i, text);
    }

    // ------------------------------------------------------------------ timer

    public static int TimerSet { get; private set; } = 25 * 60;
    static int _left = 25 * 60;
    static long _endsMs; // on a steady clock: changing Windows' time doesn't move the timer
    public static bool TimerRunning { get; private set; }
    static DispatcherTimer? _tick;

    /// <summary>Seconds to go.</summary>
    public static int TimerLeft => TimerRunning ? Math.Max(0, (int)Math.Ceiling((_endsMs - Environment.TickCount64) / 1000.0)) : _left;

    /// <summary>True while it's set going or paused part way (the pill shows it).</summary>
    public static bool TimerActive => TimerRunning || _paused || _left != TimerSet;
    static bool _paused;

    public static void TimerToggle()
    {
        if (TimerRunning) { _left = TimerLeft; TimerRunning = false; _paused = true; }
        else
        {
            if (_left <= 0) _left = TimerSet;
            _endsMs = Environment.TickCount64 + _left * 1000L;
            TimerRunning = true;
            _paused = false;
            _tick ??= Ticker();
            _tick.Start();
        }
        Tell();
    }

    /// <summary>A minute or five more or less; while it runs it changes the time left.</summary>
    public static void TimerAdd(int seconds)
    {
        if (TimerRunning)
        {
            int left = Math.Clamp(TimerLeft + seconds, 1, 24 * 3600 - 1);
            _endsMs = Environment.TickCount64 + left * 1000L;
        }
        else if (_paused)
        {
            _left = Math.Clamp(_left + seconds, 1, 24 * 3600 - 1); // paused part way: exactly that much more, and the set time stays
        }
        else
        {
            bool fresh = _left == TimerSet;
            TimerSet = Math.Clamp((fresh ? TimerSet : _left) + seconds, 60, 24 * 3600 - 60);
            TimerSet = TimerSet / 60 * 60;
            _left = TimerSet;
        }
        Tell();
    }

    public static void TimerReset()
    {
        TimerRunning = false;
        _paused = false;
        _left = TimerSet;
        _tick?.Stop();
        Tell();
    }

    static DispatcherTimer Ticker()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        int last = -1;
        t.Tick += (_, _) =>
        {
            if (!TimerRunning) { t.Stop(); return; }
            int left = TimerLeft;
            if (left <= 0)
            {
                TimerRunning = false;
                _paused = false;
                _left = TimerSet;
                t.Stop();
                System.Media.SystemSounds.Asterisk.Play();
                Peek("timer", "Time's up", red: true);
                Tell();
                TimerDone?.Invoke();
                return;
            }
            if (left != last) { last = left; Tell(); }
        };
        return t;
    }

    /// <summary>"25:00", or "1:05:00" past an hour.</summary>
    public static string Clock(int seconds)
    {
        seconds = Math.Max(0, seconds);
        int h = seconds / 3600, m = seconds / 60 % 60, s = seconds % 60;
        return h > 0 ? $"{h}:{m:00}:{s:00}" : $"{m:00}:{s:00}";
    }

    // ------------------------------------------------------------------ clipboard

    public const int ClipKept = 6;
    static readonly List<string> _clips = new();
    static ClipSync? _clip;

    public static IReadOnlyList<string> Clips => _clips;

    /// <summary>Starts noticing copies (through that window); password managers' copies are skipped.</summary>
    static void StartClips(Window w)
    {
        if (_clip != null) return;
        _clip = new ClipSync();
        _clip.Copied += s =>
        {
            var t = s.Trim();
            if (t.Length == 0) return;
            _clips.RemoveAll(x => ClipSync.Same(x, s));
            _clips.Insert(0, s.Length > 10_000 ? s[..10_000] : s);
            if (_clips.Count > ClipKept) _clips.RemoveRange(ClipKept, _clips.Count - ClipKept);
            Tell();
        };
        _clip.Attach(w);
    }

    static void StopClips()
    {
        _clip?.Dispose();
        _clip = null;
        _clips.Clear();
    }

    public static void CopyAgain(string text)
    {
        try { Clipboard.SetDataObject(text.Replace("\r\n", "\n").Replace("\n", "\r\n"), true); Peek("clip", "Copied"); }
        catch { Peek("clip", "Couldn't copy, try again", red: true); }
    }

    public static void ForgetClips() { _clips.Clear(); Tell(); }

    // ------------------------------------------------------------------ the laptop

    public sealed record Stats(int Cpu, int Mem, double MemUsed, double MemTotal, int Battery, bool Charging, IReadOnlyList<(string Name, int Cpu)> Top);

    static readonly LaptopState _state = new();
    public static Stats? Laptop { get; private set; }
    static DispatcherTimer? _poll;
    static int _watching;

    /// <summary>A tile that shows the stats is on screen; dispose to stop (they're only read while seen).</summary>
    public static IDisposable WatchStats()
    {
        if (_watching++ == 0)
        {
            _poll ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => ReadStats(), Dispatcher.CurrentDispatcher);
            ReadStats();
            _poll.Start();
        }
        return new Done(() => { if (--_watching == 0) _poll?.Stop(); });
    }

    static bool _reading;

    static async void ReadStats()
    {
        if (_reading) return; // the last one is still going
        _reading = true;
        try
        {
            var o = await Task.Run(() => _state.Read(stats: true, control: false, levels: false));
            int I(string k) { try { return o[k]?.GetValue<int>() ?? -1; } catch { return -1; } }
            double D(string k) { try { return o[k]?.GetValue<double>() ?? 0; } catch { return 0; } }
            var top = (o["top"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(x => (x["n"]?.ToString() ?? "", x["cpu"]?.GetValue<int>() ?? 0)).ToList();
            bool charging = false;
            try { charging = o["charging"]?.GetValue<bool>() == true; } catch { }
            Laptop = new Stats(I("cpu"), I("mem"), D("memUsed"), D("memTotal"), I("battery"), charging, top);
            Tell();
        }
        catch (Exception ex) { Diag.Log("island: stats: " + ex.Message); }
        finally { _reading = false; }
    }

    sealed class Done(Action a) : IDisposable { Action? _a = a; public void Dispose() { _a?.Invoke(); _a = null; } }

    // ------------------------------------------------------------------ sound

    /// <summary>Whether the laptop is muted, as last read (Windows' audio can be slow to answer, so not on the UI thread).</summary>
    public static bool Muted { get; private set; }
    static bool _readingMute;

    public static async void ReadMute()
    {
        if (_readingMute) return;
        _readingMute = true;
        try
        {
            bool m = await Task.Run(() => LaptopState.Volume() is { Muted: true });
            if (m != Muted) { Muted = m; Tell(); }
        }
        catch { }
        finally { _readingMute = false; }
    }

    public static async void ToggleMute()
    {
        // what Windows says afterwards, not what was asked for (there may be no speaker to mute)
        var got = await Task.Run(() => { var v = LaptopState.Volume(); if (v == null) return (bool?)null; LaptopState.SetMuted(!v.Value.Muted); return LaptopState.Volume()?.Muted; });
        if (got is not { } now) { Peek("muted", "No speakers to mute", red: true); return; }
        Muted = now;
        Peek(now ? "muted" : "volume", now ? "Muted" : "Sound on");
        Tell();
    }

    // ------------------------------------------------------------------ notes

    public static string Note
    {
        get => AppPrefs.GetText("islandNote", "");
        set => AppPrefs.SetText("islandNote", value.Length > 4000 ? value[..4000] : value);
    }

    // ------------------------------------------------------------------ on and off

    static int _users;

    /// <summary>An island (or its copy in Settings) is up: start listening. Dispose to stop.</summary>
    public static IDisposable Use(Window w)
    {
        if (_users++ == 0) { StartMusic(); _lyricsFor = "-"; }
        if (_clip == null && w is Island) StartClips(w);
        return new Done(() =>
        {
            if (--_users == 0) { StopMusic(); _lyricsStop?.Cancel(); _lyrics = null; _lyricsFor = ""; }
            if (w is Island) StopClips();
        });
    }

    /// <summary>Opens an app picked for the island, if it's still installed.</summary>
    public static async void Open(IslandLayout.App app)
    {
        var list = await Task.Run(LaptopApps.List);
        var found = list.FirstOrDefault(a => a.Parsing.Equals(app.Target, StringComparison.OrdinalIgnoreCase));
        if (found == null) { Peek("grid", app.Name + " isn't installed any more", red: true); return; }
        LaptopApps.Launch(found);
    }
}
