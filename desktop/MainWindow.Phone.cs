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
    string _coverFor = "";

    void InitPhoneExtras()
    {
        PhoneMusicBox.IsChecked = AppPrefs.Get("phoneMusic", true);
        MediaControlsBox.IsChecked = AppPrefs.Get("mediaControls", true);
        SetMediaControls();
        if (PhoneMusicBox.IsChecked != true) ShowMedia(new JsonObject { ["none"] = true });
        _media.Command += cmd => Dispatcher.InvokeAsync(() => SendMediaCmd(cmd));
        // and the other way: what plays on this laptop, on the phone
        LaptopMediaBox.IsChecked = AppPrefs.Get("laptopMedia", true);
        _pcMedia.Changed += o => Dispatcher.InvokeAsync(() => { if (_client.IsConnected) _ = _client.TrySendAsync(o); });
        if (LaptopMediaBox.IsChecked == true) _ = _pcMedia.StartAsync();
        Closed += (_, _) => _pcMedia.Dispose();
        Closed += (_, _) => _media.Dispose();
        // a mirror left open from before Nyx (re)started gets its sound controls too
        if (Process.GetProcessesByName("scrcpy").Length > 0) ScrcpyMute.Attach();
        InitPhotos();
        InitShots();
    }

    /// <summary>Asked for right after the phone links.</summary>
    async Task RequestPhoneExtras()
    {
        await AskMedia();
        if (LaptopMediaBox.IsChecked == true) _pcMedia.Resend();
        RequestPhotos();
    }

    /// <summary>Returns true when the message was one of these features'.</summary>
    bool OnPhoneExtraMessage(string t, JsonObject m)
    {
        switch (t)
        {
            case "media": ShowMedia(m); return true;
            case "get_pc_media": if (LaptopMediaBox.IsChecked == true) _pcMedia.Resend(); return true; // switched on again there
            case "pc_media_cmd": _ = _pcMedia.CommandAsync(S(m, "cmd")); return true; // the phone's controls for this laptop's music
        }
        bool handled = false;
        PhotoMessage(t, m, ref handled);
        RemoteMessage(t, m, ref handled);
        ShotMessage(t, m, ref handled);
        return handled;
    }

    void PhoneExtrasGone()
    {
        ShowMedia(new JsonObject { ["none"] = true });
        PhotosGone();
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
    partial void RemoteMessage(string t, JsonObject m, ref bool handled);
    partial void RemoteGone();
    partial void InitShots();
    partial void ShotMessage(string t, JsonObject m, ref bool handled);
    partial void DemoPhotos();

    // ------------------------------------------------------------------ now playing

    void ShowMedia(JsonObject m)
    {
        bool here = PhoneMusicBox.IsChecked == true;
        bool none = !here || B(m, "none") || string.IsNullOrEmpty(S(m, "title"));
        if (none)
        {
            MediaTitle.Text = here ? "Nothing playing" : "Music control is off";
            MediaArtist.Text = !here ? "Switch it on in Settings to see and control your phone's music."
                : B(m, "off") ? "Switched off on your phone: Nyx > Settings > Music controls."
                : "Music and videos playing on your phone show here.";
            MediaApp.Text = "";
            ShowCover(null);
            _coverFor = "";
            MediaButtons.IsEnabled = false;
            _mediaPlaying = false;
            MediaPlaying(false);
            _media.Clear();
            return;
        }
        string title = S(m, "title"), artist = S(m, "artist"), album = S(m, "album");
        _mediaPlaying = B(m, "playing");
        MediaTitle.Text = title;
        MediaArtist.Text = artist.Length > 0 ? artist : album;
        MediaApp.Text = S(m, "app");
        byte[]? art = null;
        var b64 = S(m, "art");
        if (b64.Length is > 0 and < 400_000)
        {
            try { art = Convert.FromBase64String(b64); } catch { art = null; }
            ShowCover(PhoneMedia.Picture(b64));
        }
        else if (_coverFor != S(m, "app") + "|" + title + "|" + artist) ShowCover(null); // a new song with no cover: not the last one's
        _coverFor = S(m, "app") + "|" + title + "|" + artist;
        MediaButtons.IsEnabled = true;
        MediaPrevBtn.IsEnabled = B(m, "canPrev");
        MediaNextBtn.IsEnabled = B(m, "canNext");
        MediaPlaying(_mediaPlaying);
        if (!_demo) _media.Show(title, artist, album, _mediaPlaying, B(m, "canNext"), B(m, "canPrev"), art);
    }

    void ShowCover(BitmapImage? img)
    {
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
            ["canNext"] = true, ["canPrev"] = true, ["art"] = DemoPicture(0, 240, 240)
        });
        DemoPhotos();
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
        if (!_client.IsConnected || PhoneMusicBox.IsChecked != true) return;
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "media_cmd", ["cmd"] = cmd });
    }

    void LaptopMedia_Click(object sender, RoutedEventArgs e)
    {
        bool on = LaptopMediaBox.IsChecked == true;
        AppPrefs.Set("laptopMedia", on);
        if (on) _ = _pcMedia.StartAsync(); else _pcMedia.Stop();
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
