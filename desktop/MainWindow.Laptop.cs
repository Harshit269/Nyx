using System.IO;
using System.Text.Json.Nodes;
using System.Windows;

namespace PhoneBridge;

/// <summary>The phone's Home as a remote: this laptop's volume, brightness, stats, lyrics, Find laptop and chosen folders.</summary>
public partial class MainWindow
{
    readonly LaptopState _pcState = new();
    readonly LaptopRing _pcRing = new();
    System.Windows.Threading.DispatcherTimer? _pcTimer;
    DateTime _pcUntil;
    bool _pcStats, _pcReading;
    string _pcSent = "";

    void InitLaptop()
    {
        _pcRing.Ended += () => Dispatcher.InvokeAsync(() => { ToastWindow.Gone(RingTitle); if (_client.IsConnected) _ = _client.TrySendAsync(new JsonObject { ["t"] = "pc_find", ["on"] = false }); });
        Closed += (_, _) => _pcRing.Stop();
        LaptopFilesBox.IsChecked = LaptopFiles.On;
        ShowFolders();
    }

    void LaptopGone()
    {
        _pcTimer?.Stop();
        _pcSent = "";
    }

    bool LaptopMessage(string t, JsonObject m)
    {
        if (t is not ("pc_watch" or "pc_set" or "pc_find" or "pc_timer_cmd" or "get_lyrics" or "get_files" or "get_file")) return false;
        if (!ShotsTrusted) return true;
        bool control = AllowControlBox.IsChecked == true;
        switch (t)
        {
            case "pc_watch": // the phone's Home is open; it says so again every little while
                if (!B(m, "on")) { _pcTimer?.Stop(); break; }
                _pcStats = B(m, "stats");
                _pcUntil = DateTime.UtcNow.AddSeconds(45);
                _pcSent = "";
                _pcTimer ??= new(TimeSpan.FromSeconds(2), System.Windows.Threading.DispatcherPriority.Background, (_, _) => _ = SendLaptopState(), Dispatcher);
                _pcTimer.Start();
                _ = SendLaptopState();
                break;
            case "pc_set":
                if (!control) { _ = _client.TrySendAsync(new JsonObject { ["t"] = "remote_off" }); break; }
                string what = S(m, "what");
                if (what is not ("volume" or "mute" or "brightness")) break;
                int v = RemoteInput.Int(m, "value");
                lock (_pcWants) _pcWants[what] = v; // a finger moves faster than a screen: only the newest counts
                _ = Task.Run(ApplyWants).ContinueWith(_ => Dispatcher.InvokeAsync(() => { _pcSent = ""; _ = SendLaptopState(); })); // say where it really ended up
                break;
            case "pc_find":
                if (!control) { _ = _client.TrySendAsync(new JsonObject { ["t"] = "remote_off" }); break; }
                if (!B(m, "on")) { _ = Task.Run(_pcRing.Stop); break; }
                _ = RingLaptop();
                break;
            case "pc_timer_cmd":
                if (!control) { _ = _client.TrySendAsync(new JsonObject { ["t"] = "remote_off" }); break; }
                TimerCommand(S(m, "cmd"));
                break;
            case "get_lyrics": _ = SendLyrics(S(m, "of") == "phone"); break;
            case "get_files":
                int folder = m["folder"] == null ? -1 : RemoteInput.Int(m, "folder");
                string way = S(m, "way");
                // only a link that proved itself: a Bluetooth one only says who it is
                if (!_client.IsVerified) { _ = _client.TrySendAsync(new JsonObject { ["t"] = "pc_files", ["on"] = true, ["folder"] = folder, ["way"] = way, ["msg"] = "Files need the Wi-Fi or USB link." }); break; }
                if (!LaptopFiles.On) { _ = _client.TrySendAsync(new JsonObject { ["t"] = "pc_files", ["on"] = false }); break; }
                _ = ShotReply(() => LaptopFiles.List(LaptopFiles.Folders(), folder, way));
                break;
            case "get_file":
                if (LaptopFiles.On && _client.IsVerified) _ = SendLaptopFile(RemoteInput.Int(m, "folder"), S(m, "way"));
                break;
        }
        return true;
    }

    const string RingTitle = "Your phone is ringing this laptop";

    async Task RingLaptop()
    {
        bool ok = await Task.Run(() => { try { _pcRing.Start(); return true; } catch (Exception ex) { Diag.Log("ring: " + ex.GetType().Name); return false; } });
        if (ok) ToastWindow.Show(RingTitle, "Click here to stop.", () => Task.Run(_pcRing.Stop), LaptopRing.Seconds, always: true, keep: true);
        await _client.TrySendAsync(new JsonObject { ["t"] = "pc_find", ["on"] = ok });
    }

    readonly Dictionary<string, int> _pcWants = new();
    readonly object _pcApplying = new();

    void ApplyWants()
    {
        lock (_pcApplying)
            while (true)
            {
                string what; int v;
                lock (_pcWants)
                {
                    if (_pcWants.Count == 0) return;
                    (what, v) = _pcWants.First();
                    _pcWants.Remove(what);
                }
                if (what == "volume") LaptopState.SetVolume(v);
                else if (what == "mute") LaptopState.SetMuted(v != 0);
                else LaptopState.SetBrightness(Math.Max(1, v)); // never a black screen
            }
    }

    async Task SendLaptopState()
    {
        if (!_client.IsConnected || DateTime.UtcNow > _pcUntil) { _pcTimer?.Stop(); return; }
        if (_pcReading) return;
        _pcReading = true;
        try
        {
            bool stats = _pcStats, control = AllowControlBox.IsChecked == true;
            var o = await Task.Run(() => _pcState.Read(stats, control));
            string text = o.ToJsonString();
            if (text == _pcSent) return;
            _pcSent = text;
            await _client.TrySendAsync(o);
        }
        catch (Exception ex) { Diag.Log("laptop state: " + ex.GetType().Name); }
        finally { _pcReading = false; }
    }

    /// <summary>
    /// The lyrics of the song on this laptop, or of the one the phone said it's playing (its own
    /// player shows them too). The phone can't ask for any other song.
    /// </summary>
    async Task SendLyrics(bool phoneSong = false)
    {
        var p = _phoneSong;
        (string Title, string Artist, string Album, int Seconds) song = !phoneSong ? _pcMedia.Song
            : p == null ? ("", "", "", 0)
            : (S(p, "title"), S(p, "artist"), S(p, "album"), (int)Math.Round(Math.Max(0, Ms(p, "dur")) / 1000.0));
        var o = new JsonObject { ["t"] = "lyrics", ["title"] = song.Title, ["artist"] = song.Artist };
        bool allowed = phoneSong ? PhoneMusicBox.IsChecked == true : LaptopMediaBox.IsChecked == true;
        try
        {
            var got = allowed && song.Title.Length > 0
                ? await Lyrics.GetAsync(song.Title, song.Artist, song.Album, song.Seconds, CancellationToken.None) : null;
            if (got?.From is { } by) o["by"] = new JsonObject { ["name"] = by.Name, ["url"] = by.Url, ["who"] = by.Who, ["whoUrl"] = by.WhoUrl };
            if (got == null) o["none"] = true;
            else if (got.Instrumental) o["instrumental"] = true;
            else
            {
                o["timed"] = got.Timed;
                o["lines"] = new JsonArray(got.Lines.Take(1000).Select(l =>
                {
                    var e = new JsonObject { ["s"] = l.Start, ["e"] = l.End, ["x"] = l.Text };
                    if (l.Words.Count > 0) e["w"] = new JsonArray(l.Words.Select(w => (JsonNode)new JsonArray(w.Start, w.Text.Length)).ToArray());
                    return (JsonNode)e;
                }).ToArray());
            }
        }
        catch (Exception ex) { Diag.Log("lyrics: " + ex.GetType().Name); o["error"] = true; }
        await _client.TrySendAsync(o);
    }

    async Task SendLaptopFile(int folder, string way)
    {
        string why = "";
        var path = await Task.Run(() => LaptopFiles.Get(LaptopFiles.Folders(), folder, way, out why));
        if (path != null && _sendingFiles) { path = null; why = "The laptop is still sending something else."; }
        if (path == null) await _client.TrySendAsync(new JsonObject { ["t"] = "pc_file_no", ["way"] = way, ["msg"] = why });
        else if (await SendFilesAsync(new[] { path }) is { } failed) await _client.TrySendAsync(new JsonObject { ["t"] = "pc_file_no", ["way"] = way, ["msg"] = failed });
    }

    // ------------------------------------------------------------------ the folders, in Settings

    void LaptopFiles_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Set("laptopFiles", LaptopFilesBox.IsChecked == true);
        ShowFolders();
        if (LaptopFilesBox.IsChecked == true && LaptopFiles.Folders().Count == 0) AddFolder_Click(sender, e);
    }

    void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "A folder your phone may look in" };
        if (dlg.ShowDialog(this) != true) return;
        var now = LaptopFiles.Folders();
        string path = Path.GetFullPath(dlg.FolderName);
        if (now.Contains(path, StringComparer.OrdinalIgnoreCase)) return;
        string? no = now.Count >= LaptopFiles.MaxFolders ? "That's as many folders as fit." : LaptopFiles.Refuse(path);
        LaptopFilesNote.Text = no ?? "";
        LaptopFilesNote.Visibility = no == null ? Visibility.Collapsed : Visibility.Visible;
        if (no != null) return;
        LaptopFiles.Save(now.Append(path));
        ShowFolders();
    }

    void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not string path) return;
        LaptopFiles.Save(LaptopFiles.Folders().Where(f => f != path));
        ShowFolders();
    }

    void ShowFolders()
    {
        LaptopFolderList.ItemsSource = LaptopFiles.Folders();
        LaptopFoldersPanel.Visibility = LaptopFiles.On ? Visibility.Visible : Visibility.Collapsed;
    }
}
