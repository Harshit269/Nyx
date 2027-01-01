using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Media.Imaging;
using Windows.Media.Control;

namespace PhoneBridge;

/// <summary>
/// What's playing on this laptop (Spotify, a YouTube tab, any app in Windows' media pop-up),
/// for the phone's "Playing on your laptop" card and Android's media controls, and
/// play/pause and skip from the phone. Nyx's own entry (the phone's music, shown here) is
/// skipped, so the two never echo each other.
/// </summary>
public sealed class LaptopMedia : IDisposable
{
    GlobalSystemMediaTransportControlsSessionManager? _mgr;
    GlobalSystemMediaTransportControlsSession? _session;
    string _lastSent = "";
    readonly CoverSent _cover = new();
    int _newProps; // 1: the app changed something about the song, maybe its cover
    readonly SemaphoreSlim _gate = new(1, 1);
    CancellationTokenSource? _debounce;

    /// <summary>A message for the phone (raised on a background thread).</summary>
    public event Action<JsonObject>? Changed;

    public bool Enabled { get; private set; }

    public async Task StartAsync()
    {
        Enabled = true;
        if (_mgr != null) { await SendAsync(force: true); return; }
        try
        {
            var mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            if (!Enabled) return; // closed while Windows was answering
            _mgr = mgr;
            _mgr.CurrentSessionChanged += OnSessions;
            _mgr.SessionsChanged += OnSessions;
            Pick();
            await SendAsync(force: true);
        }
        catch (Exception ex) { Diag.Log("laptop media: " + ex.Message); }
    }

    /// <summary>The phone just linked: tell it again.</summary>
    public void Resend() { _lastSent = ""; _cover.Forget(); Later(); }

    static bool IsNyx(GlobalSystemMediaTransportControlsSession s) =>
        s.SourceAppUserModelId.Contains("Nyx", StringComparison.OrdinalIgnoreCase);

    readonly object _picking = new();

    void Pick() { lock (_picking) try { PickNow(); } catch (Exception ex) { Diag.Log("laptop media: " + ex.Message); } }

    /// <summary>Windows' current session, unless it's Nyx's own; then any other one, playing first.</summary>
    void PickNow()
    {
        if (_mgr == null) return;
        GlobalSystemMediaTransportControlsSession? next = _mgr.GetCurrentSession();
        if (next == null || IsNyx(next))
        {
            var others = _mgr.GetSessions().Where(s => !IsNyx(s)).ToList();
            next = others.FirstOrDefault(s => s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                   ?? others.FirstOrDefault();
        }
        if (ReferenceEquals(next, _session)) return; // (the same app can have a new session: a closed one reports nothing)
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnProps;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
        _session = next;
        if (_session != null)
        {
            _session.MediaPropertiesChanged += OnProps;
            _session.PlaybackInfoChanged += OnPlayback;
            _session.TimelinePropertiesChanged += OnTimeline;
        }
    }

    void OnSessions(GlobalSystemMediaTransportControlsSessionManager m, object e) => Later();
    void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) { Interlocked.Exchange(ref _newProps, 1); Later(); }
    void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => Later();

    // apps say where they are every second or so; the phone only needs to hear when it jumped
    void OnTimeline(GlobalSystemMediaTransportControlsSession s, TimelinePropertiesChangedEventArgs e)
    {
        if (At(s) is { } at && Jumped(_sentPos, _sentPlaying, DateTime.UtcNow - _sentAt, at.Pos)) Later();
    }

    long _sentPos = -1;
    bool _sentPlaying;
    DateTime _sentAt;

    internal static bool Jumped(long sentPos, bool playing, TimeSpan ago, long pos) =>
        sentPos < 0 || Math.Abs(pos - (sentPos + (playing ? ago.TotalMilliseconds : 0))) > 1500;

    /// <summary>Where the song is and how long it is, in milliseconds; null when the app doesn't say.</summary>
    static (long Pos, long Length)? At(GlobalSystemMediaTransportControlsSession s)
    {
        try
        {
            var t = s.GetTimelineProperties();
            if (t == null || t.EndTime <= t.StartTime || t.EndTime - t.StartTime > TimeSpan.FromHours(24)) return null;
            var pos = t.Position - t.StartTime;
            var info = s.GetPlaybackInfo();
            if (info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            {
                var ago = DateTimeOffset.UtcNow - t.LastUpdatedTime;
                if (ago > TimeSpan.Zero && ago < TimeSpan.FromHours(6)) pos += ago * (info.PlaybackRate ?? 1);
            }
            long length = (long)(t.EndTime - t.StartTime).TotalMilliseconds;
            return (Math.Clamp((long)pos.TotalMilliseconds, 0, length), length);
        }
        catch { return null; }
    }

    /// <summary>The song playing now, for its lyrics.</summary>
    public (string Title, string Artist, string Album, int Seconds) Song { get; private set; } = ("", "", "", 0);

    // a skip changes several things at once: send them together
    void Later()
    {
        _debounce?.Cancel();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Delay(250, cts.Token).ContinueWith(t => { if (!t.IsCanceled) { Pick(); _ = SendAsync(force: false); } }, TaskScheduler.Default);
    }

    async Task SendAsync(bool force)
    {
        if (!Enabled) return;
        await _gate.WaitAsync();
        try
        {
            var o = new JsonObject { ["t"] = "pc_media" };
            var s = _session;
            GlobalSystemMediaTransportControlsSessionMediaProperties? p = null;
            (long Pos, long Length)? at = null;
            bool newProps = Interlocked.Exchange(ref _newProps, 0) != 0; // (before asking: what changes from here on says so again)
            try { if (s != null) p = await s.TryGetMediaPropertiesAsync(); } catch { p = null; }
            if (s == null || p == null || string.IsNullOrWhiteSpace(p.Title))
            {
                o["none"] = true;
                Song = ("", "", "", 0);
            }
            else
            {
                var info = s.GetPlaybackInfo();
                var c = info?.Controls;
                o["title"] = Cut(p.Title);
                o["artist"] = Cut(string.IsNullOrWhiteSpace(p.Artist) ? p.AlbumArtist : p.Artist);
                o["album"] = Cut(p.AlbumTitle);
                o["app"] = AppName(s.SourceAppUserModelId);
                o["playing"] = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                o["canNext"] = c?.IsNextEnabled == true;
                o["canPrev"] = c?.IsPreviousEnabled == true;
                at = At(s);
                if (at != null) { o["dur"] = at.Value.Length; o["canSeek"] = c?.IsPlaybackPositionEnabled == true; }
                Song = (S(o, "title"), S(o, "artist"), S(o, "album"), (int)Math.Round((at?.Length ?? 0) / 1000.0));
            }
            string key = o.ToJsonString();
            bool playing = o["playing"]?.GetValue<bool>() == true;
            bool jumped = at != null && Jumped(_sentPos, _sentPlaying, DateTime.UtcNow - _sentAt, at.Value.Pos);
            string song = o["none"] == null ? (o["app"] + "|" + o["title"] + "|" + o["artist"]) : "";
            string? art = song.Length > 0 && (newProps || _cover.Missing(song)) && p?.Thumbnail != null ? await ArtAsync(p.Thumbnail) : null;
            art = _cover.New(song, art);
            if (!force && !jumped && key == _lastSent && art == null) return;
            if (!Enabled) return; // closed meanwhile
            _lastSent = key;
            if (art != null) o["art"] = art;
            if (at != null) o["pos"] = at.Value.Pos;
            (_sentPos, _sentPlaying, _sentAt) = (at?.Pos ?? -1, playing, DateTime.UtcNow);
            Changed?.Invoke(o);
        }
        catch (Exception ex) { Diag.Log("laptop media: " + ex.Message); }
        finally { _gate.Release(); }
    }

    static string S(JsonObject o, string k) => o[k]?.ToString() ?? "";
    static string Cut(string? s) => string.IsNullOrEmpty(s) ? "" : s.Length > 200 ? s[..200] : s;

    /// <summary>"Spotify", "Chrome"... from Windows' app id ("Spotify.exe", "...!App").</summary>
    internal static string AppName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        var s = aumid;
        int bang = s.LastIndexOf('!');
        if (bang > 0) s = s[..bang];
        s = s.Split('\\', '/').Last();
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s[..^4]; // only a real file's ending: "Microsoft.ZuneMusic_..." keeps its dots
        int us = s.IndexOf('_');
        if (us > 0) s = s[..us];               // Microsoft.ZuneMusic_8wekyb3d8bbwe -> Microsoft.ZuneMusic
        if (s.Contains('.')) s = s.Split('.').Last(); // SpotifyAB.SpotifyMusic -> SpotifyMusic
        return s.ToLowerInvariant() switch
        {
            "chrome" => "Chrome", "msedge" => "Edge", "firefox" => "Firefox", "vivaldi" => "Vivaldi", "brave" => "Brave",
            "spotify" or "spotifymusic" => "Spotify", "zunemusic" => "Media Player", "vlc" => "VLC",
            _ => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s,
        };
    }

    /// <summary>The cover, as a small JPEG for the phone.</summary>
    static async Task<string?> ArtAsync(Windows.Storage.Streams.IRandomAccessStreamReference thumb)
    {
        try
        {
            using var ws = await thumb.OpenReadAsync();
            using var src = ws.AsStreamForRead();
            var ms = new MemoryStream();
            await src.CopyToAsync(ms);
            if (ms.Length == 0 || ms.Length > 8_000_000) return null;
            ms.Position = 0;
            var frame = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            double scale = Math.Min(1, 240.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
            BitmapSource small = scale < 1 ? new TransformedBitmap(frame, new System.Windows.Media.ScaleTransform(scale, scale)) : frame;
            var enc = new JpegBitmapEncoder { QualityLevel = 82 };
            enc.Frames.Add(BitmapFrame.Create(small));
            var outMs = new MemoryStream();
            enc.Save(outMs);
            return Convert.ToBase64String(outMs.ToArray());
        }
        catch { return null; }
    }

    /// <summary>play_pause, next, prev or seek (to so many milliseconds) from the phone.</summary>
    public async Task CommandAsync(string cmd, int pos = 0)
    {
        var s = _session;
        if (s == null || !Enabled) return;
        try
        {
            switch (cmd)
            {
                case "play_pause": await s.TryTogglePlayPauseAsync(); break;
                case "play": await s.TryPlayAsync(); break;
                case "pause": await s.TryPauseAsync(); break;
                case "next": await s.TrySkipNextAsync(); break;
                case "prev": await s.TrySkipPreviousAsync(); break;
                case "seek":
                    if (At(s) is { } at)
                        await s.TryChangePlaybackPositionAsync((s.GetTimelineProperties().StartTime + TimeSpan.FromMilliseconds(Math.Clamp(pos, 0, at.Length))).Ticks);
                    break;
            }
        }
        catch (Exception ex) { Diag.Log("laptop media: " + ex.Message); }
    }

    public void Dispose()
    {
        Enabled = false; // it says nothing more
        _debounce?.Cancel();
        if (_mgr != null)
        {
            _mgr.CurrentSessionChanged -= OnSessions;
            _mgr.SessionsChanged -= OnSessions;
        }
        if (_session != null)
        {
            _session.MediaPropertiesChanged -= OnProps;
            _session.PlaybackInfoChanged -= OnPlayback;
            _session.TimelinePropertiesChanged -= OnTimeline;
        }
        _session = null;
        _mgr = null;
    }
}

/// <summary>
/// Which cover the phone and the cards here have. One can come later than its song's title (browsers
/// load it first), and until then the last song's may still be there.
/// </summary>
internal sealed class CoverSent
{
    string _song = "", _art = "";

    public void Forget() => _song = "";

    public bool Missing(string song) => song != _song;

    /// <summary>The cover to send along with this song ("" when nothing plays); null when it has none, or they have it.</summary>
    public string? New(string song, string? art)
    {
        if (song == _song && (art == null || art == _art)) return null;
        (_song, _art) = art == null ? ("", "") : (song, art);
        return art;
    }
}
