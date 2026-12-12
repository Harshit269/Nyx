using System.IO;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace PhoneBridge;

/// <summary>
/// The phone's music in Windows' own media controls: the volume flyout and the lock screen
/// show the song, and the laptop's play/pause and skip keys control the phone.
/// </summary>
public sealed class PhoneMedia : IDisposable
{
    MediaPlayer? _player;
    SystemMediaTransportControls? _smtc;
    string _artFor = "";

    /// <summary>play_pause, next or prev, from Windows' controls or the media keys.</summary>
    public event Action<string>? Command;

    public bool Enabled { get; private set; }

    public void SetEnabled(bool on)
    {
        Enabled = on;
        if (!on) Clear();
    }

    SystemMediaTransportControls? Controls()
    {
        if (_smtc != null) return _smtc;
        try
        {
            _player = new MediaPlayer();
            _player.CommandManager.IsEnabled = false; // nothing plays here: the buttons go to the phone
            _smtc = _player.SystemMediaTransportControls;
            _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = true;
            _smtc.ButtonPressed += (_, e) =>
            {
                var cmd = e.Button switch
                {
                    SystemMediaTransportControlsButton.Play => "play",
                    SystemMediaTransportControlsButton.Pause => "pause",
                    SystemMediaTransportControlsButton.Next => "next",
                    SystemMediaTransportControlsButton.Previous => "prev",
                    _ => null,
                };
                if (cmd != null) Command?.Invoke(cmd);
            };
            return _smtc;
        }
        catch (Exception ex) { Diag.Log("media controls: " + ex.Message); return null; }
    }

    /// <summary>Shows what's playing on the phone (art is JPEG bytes, sent once per song).</summary>
    public void Show(string title, string artist, string album, bool playing, bool canNext, bool canPrev, byte[]? art)
    {
        if (!Enabled) return;
        var c = Controls();
        if (c == null) return;
        try
        {
            c.IsEnabled = true;
            c.IsNextEnabled = canNext;
            c.IsPreviousEnabled = canPrev;
            c.PlaybackStatus = playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            var d = c.DisplayUpdater;
            string key = title + "|" + artist;
            if (key != _artFor || art != null)
            {
                d.ClearAll();
                d.Type = MediaPlaybackType.Music;
                d.MusicProperties.Title = title;
                d.MusicProperties.Artist = artist;
                d.MusicProperties.AlbumTitle = album;
                if (art != null)
                {
                    var stream = new InMemoryRandomAccessStream();
                    using (var w = new DataWriter(stream.GetOutputStreamAt(0)))
                    {
                        w.WriteBytes(art);
                        w.StoreAsync().AsTask().Wait(1000);
                        w.DetachStream();
                    }
                    d.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
                }
                _artFor = key;
            }
            d.Update();
        }
        catch (Exception ex) { Diag.Log("media controls: " + ex.Message); }
    }

    /// <summary>Nothing playing, or the phone left: Windows' controls let go.</summary>
    public void Clear()
    {
        if (_smtc == null) return;
        try
        {
            _smtc.PlaybackStatus = MediaPlaybackStatus.Closed;
            _smtc.DisplayUpdater.ClearAll();
            _smtc.DisplayUpdater.Update();
            _smtc.IsEnabled = false;
        }
        catch { }
        _artFor = "";
    }

    /// <summary>A small JPEG sent as base64 (album art, photo previews).</summary>
    public static System.Windows.Media.Imaging.BitmapImage? Picture(string? b64)
    {
        if (string.IsNullOrEmpty(b64) || b64.Length > 400_000) return null;
        try
        {
            var bytes = Convert.FromBase64String(b64);
            // a tiny file can claim to be a huge picture: look at its size before unpacking it
            var head = System.Windows.Media.Imaging.BitmapDecoder.Create(new MemoryStream(bytes), System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None).Frames[0];
            if ((long)head.PixelWidth * head.PixelHeight > 12_000_000) return null;
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(bytes);
            img.EndInit();
            img.Freeze();
            return img;
        }
        catch { return null; }
    }

    public void Dispose()
    {
        Clear();
        _player?.Dispose();
        _player = null;
        _smtc = null;
    }
}
