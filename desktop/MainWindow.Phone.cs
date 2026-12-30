using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>
/// The phone extras: music both ways here, with photos and the Remote in their own files
/// (MainWindow.Photos.cs, MainWindow.Remote.cs). Those plug in through the partial methods
/// below, so the app builds with or without them.
/// </summary>
public partial class MainWindow
{
    readonly PhoneMedia _media = new();
    readonly LaptopMedia _pcMedia = new();
    bool _mediaPlaying;
    string _coverFor = "", _coverShown = "";

    void InitPhoneExtras()
    {
        PhoneMusicBox.IsChecked = AppPrefs.Get("phoneMusic", true);
        MediaControlsBox.IsChecked = AppPrefs.Get("mediaControls", true);
        SetMediaControls();
        if (PhoneMusicBox.IsChecked != true) ShowMedia(new JsonObject { ["none"] = true });
        LyricsCardHolder.Children.Add(_lyricsCard);
        foreach (var v in new[] { LyricsPane, _lyricsCard })
        {
            v.Command += SendMediaCmd;
            v.Seek += ms =>
            {
                if (_mediaFrom == "laptop") _ = _pcMedia.CommandAsync("seek", (int)Math.Min(int.MaxValue, ms));
                else if (_client.IsConnected && PhoneMusicBox.IsChecked == true)
                    _ = _client.TrySendAsync(new JsonObject { ["t"] = "media_cmd", ["cmd"] = "seek", ["pos"] = ms });
            };
            v.Closed += () => { if (LyricsBtn.IsVisible) LyricsBtn.Focus(); };
        }
        FillLyricsLooks();
        LyricsPane.Switch += () => OpenLyrics(false);
        _lyricsCard.Switch += () => OpenLyrics(true);
        _media.Command += cmd => Dispatcher.InvokeAsync(() => SendMediaCmd(cmd));
        // and the other way: what plays on this laptop, on the phone
        LaptopMediaBox.IsChecked = AppPrefs.Get("laptopMedia", true);
        _pcMedia.Changed += o => Dispatcher.InvokeAsync(() =>
        {
            OnLaptopMedia(o); // this laptop's Now playing card
            if (_client.IsConnected && LaptopMediaBox.IsChecked == true) _ = _client.TrySendAsync(o); // and the phone's
        });
        _ = _pcMedia.StartAsync(); // always: the card shows this laptop's music too
        Closed += (_, _) => _pcMedia.Dispose();
        Closed += (_, _) => _media.Dispose();
        // a mirror left open from before Nyx (re)started gets its sound controls too
        if (Process.GetProcessesByName("scrcpy").Length > 0) ScrcpyMute.Attach();
        InitPhotos();
        InitShots();
        InitLaptop();
        InitFocus();
        InitPhoneTimer();
    }

    /// <summary>Asked for right after the phone links.</summary>
    async Task RequestPhoneExtras()
    {
        await AskMedia();
        if (LaptopMediaBox.IsChecked == true) _pcMedia.Resend();
        RequestPhotos();
        SendFocus();
        SendTimer(force: true);
        // whether this phone can already switch laptop control itself (its answer sets _controlReady)
        _controlReady = false;
        await _client.TrySendAsync(new JsonObject { ["t"] = "control_auto" });
    }

    /// <summary>Returns true when the message was one of these features'.</summary>
    bool OnPhoneExtraMessage(string t, JsonObject m)
    {
        switch (t)
        {
            case "media": ShowMedia(m); return true;
            case "get_pc_media": if (LaptopMediaBox.IsChecked == true) _pcMedia.Resend(); return true; // switched on again there
            case "pc_media_cmd": if (LaptopMediaBox.IsChecked == true) _ = _pcMedia.CommandAsync(S(m, "cmd"), RemoteInput.Int(m, "pos")); return true; // the phone's controls for this laptop's music
        }
        if (LaptopMessage(t, m) || FocusMessage(t, m)) return true;
        bool handled = false;
        PhotoMessage(t, m, ref handled);
        ShotMessage(t, m, ref handled);
        return handled;
    }

    void PhoneExtrasGone()
    {
        ShowMedia(new JsonObject { ["none"] = true });
        PhotosGone();
        LaptopGone();
        FocusPhoneGone();
    }

    /// <summary>A received file that answers a photo request. True when it was one.</summary>
    bool OnPhotoArrived(FileTransfer.Received f)
    {
        bool handled = false;
        PhotoArrived(f, ref handled);
        return handled;
    }

    // filled in by MainWindow.Photos.cs and MainWindow.Remote.cs when they're part of the build
    partial void InitPhotos();
    partial void RequestPhotos();
    partial void PhotosGone();
    partial void PhotoMessage(string t, JsonObject m, ref bool handled);
    partial void PhotoArrived(FileTransfer.Received f, ref bool handled);
    partial void RemoteGone();
    partial void InitShots();
    partial void ShotMessage(string t, JsonObject m, ref bool handled);
    partial void DemoPhotos();

    // ------------------------------------------------------------------ now playing

    // the latest from each side, and which the card shows ("phone", "laptop" or "")
    JsonObject? _phoneSong, _laptopSong;
    DateTime _phoneStarted, _laptopStarted, _phonePaused, _laptopPaused;
    System.Windows.Threading.DispatcherTimer? _mediaRecheck;
    string _mediaFrom = "";
    bool _phoneMusicOff;

    /// <summary>The phone's music: Windows' own media controls follow it, and the card may show it.</summary>
    void ShowMedia(JsonObject m)
    {
        bool here = PhoneMusicBox.IsChecked == true;
        bool none = !here || B(m, "none") || string.IsNullOrEmpty(S(m, "title"));
        _phoneMusicOff = here && B(m, "off");
        _phoneStarted = Started(_phoneSong, none ? null : m, _phoneStarted);
        _phonePaused = Paused(_phoneSong, none ? null : m, _phonePaused);
        _phoneSong = none ? null : m;
        if (none) _media.Clear();
        else if (!_demo) _media.Show(S(m, "title"), S(m, "artist"), S(m, "album"), B(m, "playing"), B(m, "canNext"), B(m, "canPrev"), Art(S(m, "art")));
        ShowNowPlaying();
    }

    /// <summary>This laptop's music (Spotify, a browser, the radio...), for the card.</summary>
    void OnLaptopMedia(JsonObject o)
    {
        bool none = B(o, "none") || string.IsNullOrEmpty(S(o, "title"));
        _laptopStarted = Started(_laptopSong, none ? null : o, _laptopStarted);
        _laptopPaused = Paused(_laptopSong, none ? null : o, _laptopPaused);
        _laptopSong = none ? null : o;
        ShowNowPlaying();
    }

    /// <summary>When this side last began playing (a new song playing counts as beginning).</summary>
    static DateTime Started(JsonObject? was, JsonObject? now, DateTime before)
    {
        if (now == null || now["playing"]?.GetValue<bool>() != true) return before;
        bool wasPlaying = was?["playing"]?.GetValue<bool>() == true;
        bool sameSong = was != null && S(was, "title") == S(now, "title") && S(was, "app") == S(now, "app");
        return wasPlaying && sameSong ? before : DateTime.UtcNow;
    }

    /// <summary>When this side last stopped playing (a pause, or its song went away).</summary>
    static DateTime Paused(JsonObject? was, JsonObject? now, DateTime before) =>
        was?["playing"]?.GetValue<bool>() == true && now?["playing"]?.GetValue<bool>() != true ? DateTime.UtcNow : before;

    static byte[]? Art(string b64)
    {
        if (b64.Length is 0 or >= 400_000) return null;
        try { return Convert.FromBase64String(b64); } catch { return null; }
    }

    void ShowNowPlaying()
    {
        static bool Playing(JsonObject? s) => s?["playing"]?.GetValue<bool>() == true;
        _mediaFrom = MediaPick.Choose(new(_phoneSong != null, Playing(_phoneSong), _phoneStarted, _phonePaused),
                                      new(_laptopSong != null, Playing(_laptopSong), _laptopStarted, _laptopPaused), _mediaFrom, DateTime.UtcNow);
        // a paused song keeping the card gives way after a while, even with nothing else changing
        if (_mediaRecheck == null)
        {
            _mediaRecheck = new() { Interval = MediaPick.Linger + TimeSpan.FromSeconds(1) };
            _mediaRecheck.Tick += (_, _) => { _mediaRecheck.Stop(); ShowNowPlaying(); };
        }
        _mediaRecheck.Stop();
        if (_phoneSong != null && _laptopSong != null && Playing(_phoneSong) != Playing(_laptopSong)) _mediaRecheck.Start();
        ShowCard(_mediaFrom == "laptop" ? _laptopSong! : _mediaFrom == "phone" ? _phoneSong! : new JsonObject { ["none"] = true });
    }

    void ShowCard(JsonObject m)
    {
        bool here = PhoneMusicBox.IsChecked == true;
        bool none = B(m, "none") || string.IsNullOrEmpty(S(m, "title"));
        if (none)
        {
            MediaTitle.Text = "Nothing playing";
            MediaArtist.Text = !here ? "Music on this laptop shows here. (Your phone's music is off in Settings.)"
                : _phoneMusicOff ? "Music on this laptop shows here. Your phone's is switched off there: Nyx > Settings > Music controls."
                : "Music playing on your phone or on this laptop shows here.";
            MediaApp.Text = "";
            ShowCover(null);
            _coverShown = "";
            _coverFor = "";
            MediaButtons.IsEnabled = false;
            LyricsBtn.Visibility = Visibility.Collapsed;
            LyricsPane.Song("", "", "", false, false, false, false, false, -1, -1, 1);
            _lyricsCard.Close();
            _lyricsCard.Song("", "", "", false, false, false, false, false, -1, -1, 1);
            _mediaPlaying = false;
            MediaPlaying(false);
            return;
        }
        string title = S(m, "title"), artist = S(m, "artist"), album = S(m, "album");
        _mediaPlaying = B(m, "playing");
        MediaTitle.Text = title;
        MediaArtist.Text = artist.Length > 0 ? artist : album;
        string app = S(m, "app");
        MediaApp.Text = _mediaFrom == "laptop" ? (app.Length > 0 ? app + " · on this laptop" : "On this laptop")
                                               : (app.Length > 0 ? app + " · on your phone" : "On your phone");
        var b64 = S(m, "art");
        if (b64.Length is > 0 and < 400_000)
        {
            // the same picture comes with every play, pause and seek: only a new one is worth redrawing (and re-blurring)
            if (b64 != _coverShown) { _coverShown = b64; ShowCover(PhoneMedia.Picture(b64)); }
        }
        else if (_coverFor != S(m, "app") + "|" + title + "|" + artist) { _coverShown = ""; ShowCover(null); } // a new song with no cover: not the last one's
        _coverFor = S(m, "app") + "|" + title + "|" + artist;
        MediaButtons.IsEnabled = true;
        // songs, not videos
        bool words = S(m, "app") != "YouTube" && m["canPause"] == null;
        LyricsBtn.Visibility = words ? Visibility.Visible : Visibility.Collapsed;
        double rate = m["speed"] is JsonValue sp && sp.TryGetValue(out double speed) ? speed : 1;
        if (!words) _lyricsCard.Close(); // a video: the plain card
        foreach (var v in new[] { LyricsPane, _lyricsCard })
            v.Song(title, artist, album, _mediaPlaying, m["canPause"] == null || B(m, "canPause"), B(m, "canPrev"), B(m, "canNext"), B(m, "canSeek"), Ms(m, "pos"), Ms(m, "dur"), rate);
        MediaPlayBtn.IsEnabled = m["canPause"] == null || B(m, "canPause"); // YouTube Shorts take no commands
        MediaPrevBtn.IsEnabled = B(m, "canPrev");
        MediaNextBtn.IsEnabled = B(m, "canNext");
        MediaPlaying(_mediaPlaying);
    }

    static long Ms(JsonObject m, string k) => m[k] is JsonValue v && v.TryGetValue(out long n) && n is >= 0 and <= 86_400_000 ? n : -1;

    readonly LyricsView _lyricsCard = new(small: true);

    /// <summary>Settings: a switch for each look that can go on the lyrics bar.</summary>
    void FillLyricsLooks()
    {
        var on = LyricsView.Shown();
        var boxes = new List<(LyricsView.LookKind Kind, CheckBox Box)>();
        foreach (var (kind, name, _) in LyricsView.Looks)
        {
            if (kind == LyricsView.LookKind.List) continue;
            var parts = name.Split(':', 2);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = parts[0], TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = parts.Length > 1 ? char.ToUpper(parts[1].Trim()[0]) + parts[1].Trim()[1..] + "." : "", Style = (Style)FindResource("Sub") });
            var box = new CheckBox { Content = text, IsChecked = on.Contains(kind), Margin = new Thickness(0, 14, 0, 0) };
            box.Click += (_, _) => LyricsView.SetShown(boxes.Where(b => b.Box.IsChecked == true).Select(b => b.Kind));
            boxes.Add((kind, box));
            LyricsLooksList.Children.Add(box);
        }
    }

    /// <summary>The microphone opens the size used last; each has a button for the other.</summary>
    void Lyrics_Click(object sender, RoutedEventArgs e) => OpenLyrics(AppPrefs.Get("lyricsWhole", false));

    void OpenLyrics(bool whole)
    {
        AppPrefs.Set("lyricsWhole", whole);
        if (whole) { _lyricsCard.Close(); LyricsPane.Open(Everything); }
        else { LyricsPane.Close(); Go(PageHome); if (MediaCard.Visibility == Visibility.Visible) _lyricsCard.Open(MediaCard); }
    }

    void MediaCard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _lyricsCard.Width = Math.Max(0, MediaCard.ActualWidth - 2); // inside its line
        _lyricsCard.Height = Math.Max(0, MediaCard.ActualHeight - 2);
        FitMedia();
    }

    void ShowCover(BitmapImage? img)
    {
        LyricsPane.Cover(img);
        _lyricsCard.Cover(img);
        MediaCover.Background = img == null ? null : new System.Windows.Media.ImageBrush(img) { Stretch = System.Windows.Media.Stretch.UniformToFill };
        MediaNoArt.Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;
    }

    void MediaPlaying(bool on)
    {
        MediaPlayIcon.Data = System.Windows.Media.Geometry.Parse(on ? "M7 4h3v16H7z M14 4h3v16h-3z" : "M6 4l14 8-14 8z");
        MediaPlayBtn.ToolTip = on ? "Pause" : "Play";
        System.Windows.Automation.AutomationProperties.SetName(MediaPlayBtn, on ? "Pause" : "Play");
    }

    /// <summary>Sample music and pictures for --demo (drawn here, not real photos).</summary>
    void LoadDemoExtras()
    {
        ShowMedia(new JsonObject
        {
            ["title"] = "Night drive", ["artist"] = "Sample artist", ["app"] = "Sample music", ["playing"] = true,
            ["canNext"] = true, ["canPrev"] = true, ["art"] = DemoPicture(5, 320, 320),
            ["pos"] = 21500L, ["dur"] = 201000L, ["canSeek"] = true, ["speed"] = 1.0
        });
        LyricsPane.Sample = _lyricsCard.Sample = new Lyrics { Timed = true, Lines = SampleLines(), From = new("Unison", "https://unison.betterlyrics.org", "someone", "https://unison.betterlyrics.org") };
        DemoPhotos();
    }

    /// <summary>Made-up lines for --demo.</summary>
    static List<Lyrics.Line> SampleLines()
    {
        var lines = new List<Lyrics.Line>();
        int at = 2000;
        foreach (var s in new[] { "Streetlights hum a quiet tune", "The radio knows the way back home", "Every window is a little moon", "And none of them is mine alone",
            "So drive a little slower through the rain", "Let the wipers keep the time for us", "Tell me all the places you would change", "And I'll tell you where the good ones was",
            "Night drive, night drive", "Paint it on the dashboard light", "Night drive, night drive", "We could go around again tonight" })
        {
            var parts = s.Split(' ');
            var words = parts.Select((w, i) => new Lyrics.Word(i < parts.Length - 1 ? w + " " : w, at + i * 480)).ToArray();
            lines.Add(new Lyrics.Line(s, at, at + 4200, words));
            at += 4600;
        }
        return lines;
    }

    /// <summary>A made-up picture: a dot moon over dots, in one of a few tones.</summary>
    static string DemoPicture(int n, int w, int h)
    {
        var tones = new[] { "#1B1B1B", "#2A3440", "#3A2F2A", "#26362E", "#E8E6E1", "#402A2C" };
        var back = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(tones[n % tones.Length]);
        bool light = n % tones.Length == 4;
        var dot = new System.Windows.Media.SolidColorBrush(light ? System.Windows.Media.Color.FromRgb(30, 30, 30) : System.Windows.Media.Color.FromRgb(240, 240, 240));
        var v = new System.Windows.Media.DrawingVisual();
        using (var d = v.RenderOpen())
        {
            d.DrawRectangle(new System.Windows.Media.SolidColorBrush(back), null, new Rect(0, 0, w, h));
            double cx = w * (0.35 + 0.1 * (n % 4)), cy = h * (0.35 + 0.08 * (n % 3)), r = w * 0.24;
            for (double y = 8; y < h; y += 14)
                for (double x = 8; x < w; x += 14)
                {
                    bool moon = Math.Pow(x - cx, 2) + Math.Pow(y - cy, 2) < r * r;
                    bool ground = y > h * 0.72 + 10 * Math.Sin(x / 34 + n);
                    d.DrawEllipse(dot, null, new Point(x, y), moon ? 5 : ground ? 3 : 1, moon ? 5 : ground ? 3 : 1);
                }
            d.DrawEllipse(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(215, 25, 33)), null, new Point(cx + r * 1.25, cy - r * 0.6), 7, 7);
        }
        var bmp = new RenderTargetBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(v);
        var enc = new JpegBitmapEncoder { QualityLevel = 85 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        var ms = new MemoryStream();
        enc.Save(ms);
        return Convert.ToBase64String(ms.ToArray());
    }

    void MediaCmd_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.CommandParameter is string cmd) SendMediaCmd(cmd);
    }

    void SendMediaCmd(string cmd)
    {
        if (_mediaFrom == "laptop") { _ = _pcMedia.CommandAsync(cmd); return; } // this laptop's own music
        if (!_client.IsConnected || PhoneMusicBox.IsChecked != true) return;
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "media_cmd", ["cmd"] = cmd });
    }

    void LaptopMedia_Click(object sender, RoutedEventArgs e)
    {
        bool on = LaptopMediaBox.IsChecked == true;
        AppPrefs.Set("laptopMedia", on);
        // the card here keeps showing it either way; this only says whether the phone sees it too
        if (on) _pcMedia.Resend();
        else if (_client.IsConnected) _ = _client.TrySendAsync(new JsonObject { ["t"] = "pc_media", ["none"] = true });
    }

    void MediaControls_Click(object sender, RoutedEventArgs e)
    {
        bool on = MediaControlsBox.IsChecked == true;
        AppPrefs.Set("mediaControls", on);
        SetMediaControls();
        if (on) _ = AskMedia();
    }

    void PhoneMusic_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Set("phoneMusic", PhoneMusicBox.IsChecked == true);
        SetMediaControls();
        ShowMedia(new JsonObject { ["none"] = true });
        _ = AskMedia(); // switched off, this tells the phone to stop sending it
    }

    void SetMediaControls() => _media.SetEnabled(PhoneMusicBox.IsChecked == true && MediaControlsBox.IsChecked == true);

    async Task AskMedia()
    {
        if (_client.IsConnected)
            await _client.TrySendAsync(new JsonObject { ["t"] = "get_media", ["on"] = PhoneMusicBox.IsChecked == true });
    }
}
