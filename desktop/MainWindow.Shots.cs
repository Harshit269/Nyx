using System.Text.Json.Nodes;
using System.Windows;

namespace PhoneBridge;

/// <summary>This laptop's screenshots on the phone (its Laptop screenshots screen asks for them).</summary>
public partial class MainWindow
{
    ShotWatch? _shotWatch;

    partial void InitShots()
    {
        LaptopShotsBox.IsChecked = AppPrefs.Get("laptopShots", true);
        ShotAskBox.IsChecked = AppPrefs.Get("shotAsk", false);
        ShotAskBox.IsEnabled = LaptopShotsBox.IsChecked == true;
        _shotWatch = new ShotWatch(f => Dispatcher.InvokeAsync(() =>
        {
            if (ShotAskBox.IsChecked == true && !_byKey.Contains(f.FullName)) ShotTaken(f);
        }));
        Closed += (_, _) => _shotWatch.Dispose();
        if (_demo) { ShowShotKey(true); return; } // the running Nyx has the keys
        _shotKey = new ShotKey(this, TakeShot);
        Closed += (_, _) => _shotKey.Dispose();
        ShowShotKey(_shotKey.Use(ShotKeys));
    }

    // ------------------------------------------------------------------ the screenshot keys

    ShotKey? _shotKey;
    bool _pickingKeys, _takingShot;
    ShotPick? _shotPick;
    readonly HashSet<string> _byKey = new(StringComparer.OrdinalIgnoreCase); // already asked about

    static string ShotKeys => AppPrefs.GetText("shotKey", ShotKey.Standard);

    async void TakeShot()
    {
        if (_takingShot) { _shotPick?.Finish(null); return; } // the keys again: never mind
        _takingShot = true;
        System.Drawing.Bitmap? whole = null;
        try
        {
            if (await Task.Run(ShotKey.Grab) is not { } got)
            {
                ToastWindow.Show("Couldn't take the screenshot", "Windows didn't let Nyx see the screen.");
                return;
            }
            whole = got.Picture;
            if (ShotKey.Place(got.Screen) is not { } at) return; // unplugged just now
            var pick = _shotPick = new ShotPick(ShotKey.View(whole), at);
            var closed = new TaskCompletionSource();
            pick.Closed += (_, _) => closed.TrySetResult();
            pick.Show();
            await closed.Task;
            _shotPick = null;
            if (pick.Picked is not { } part) return;
            var path = await Task.Run(() => ShotKey.Save(whole, part));
            if (path == null) { ToastWindow.Show("Couldn't take the screenshot", "The Screenshots folder may be full or locked."); return; }
            if (_byKey.Count > 200) _byKey.Clear();
            _byKey.Add(path);
            bool ask = LaptopShotsBox.IsChecked == true && _client.IsConnected && ShotsTrusted;
            ToastWindow.Show("Screenshot taken", ask ? "Your phone asks whether to share it."
                : LaptopShotsBox.IsChecked != true ? "Saved. Switch on Show this laptop's screenshots on your phone to share it from there."
                : "Saved in Screenshots. Connect your phone to share it from there.");
            if (!ask) return;
            await Task.Delay(1600); // pictures are listed for the phone once they've settled
            ShotTaken(new System.IO.FileInfo(path));
        }
        catch (Exception ex) { Diag.Log("screenshot: " + ex.Message); }
        finally { whole?.Dispose(); _shotPick = null; _takingShot = false; }
    }

    void ShowShotKey(bool ok)
    {
        ShotKeyBtn.Content = ShotKey.Show(ShotKeys);
        ShotKeyNote.Text = ok ? "Drag over part of the screen; your phone asks whether to share it. Click to choose other keys."
            : "Another app uses these keys. Click to choose others.";
    }

    void ShotKey_Click(object sender, RoutedEventArgs e)
    {
        if (_pickingKeys) return;
        _pickingKeys = true;
        _shotKey?.Stop();
        ShotKeyBtn.Content = "Press the keys…";
        ShotKeyNote.Text = "Ctrl with Alt or Shift, and a letter or F-key. Delete for none, Esc to leave it.";
        ShotKeyBtn.Focus();
    }

    void ShotKey_Down(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (!_pickingKeys) return;
        e.Handled = true;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        var mods = System.Windows.Input.Keyboard.Modifiers;
        if (key == System.Windows.Input.Key.Escape) { KeysPicked(ShotKeys); return; }
        if (key is System.Windows.Input.Key.Delete or System.Windows.Input.Key.Back && mods == 0) { KeysPicked(""); return; }
        if (ShotKey.Text(key, mods) is { } text) KeysPicked(text);
    }

    // Windows gives Print Screen only when it's let go of
    void ShotKey_Up(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key == System.Windows.Input.Key.Snapshot) ShotKey_Down(sender, e);
    }

    void ShotKey_Left(object sender, RoutedEventArgs e) { if (_pickingKeys) KeysPicked(ShotKeys); }

    void KeysPicked(string keys)
    {
        _pickingKeys = false;
        bool ok = _shotKey?.Use(keys) ?? true;
        string before = ShotKeys;
        if (ok) AppPrefs.SetText("shotKey", keys);
        ShowShotKey(true);
        if (ok) { if (keys.Length == 0) ShotKeyNote.Text = "Off. Click to choose keys."; return; }
        bool back = _shotKey!.Use(before);
        ShowShotKey(back);
        ShotKeyNote.Text = "Another app uses " + ShotKey.Show(keys) + ". Click to choose others.";
    }

    /// <summary>The phone asks whether to share it; only a small preview goes until you say so there.</summary>
    async void ShotTaken(System.IO.FileInfo f)
    {
        if (LaptopShotsBox.IsChecked != true || !_client.IsConnected || !ShotsTrusted) return;
        try
        {
            var thumb = await Task.Run(() => LaptopShots.Jpeg(f.FullName, 640, 75));
            if (thumb == null) return;
            await _client.TrySendAsync(new JsonObject { ["t"] = "shot_new", ["id"] = LaptopShots.Id(f), ["thumb"] = thumb });
        }
        catch (Exception ex) { Diag.Log("screenshot: " + ex.Message); }
    }

    bool ShotsTrusted => _client.IsVerified || (_client.Kind == "Bluetooth" && PairStore.Find(_phoneId) != null);

    void ShotAsk_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("shotAsk", ShotAskBox.IsChecked == true);

    partial void ShotMessage(string t, JsonObject m, ref bool handled)
    {
        if (t is not ("get_shots" or "shot_view" or "shot_save" or "shot_trash")) return;
        handled = true;
        if (!ShotsTrusted || LaptopShotsBox.IsChecked != true)
        {
            _ = _client.TrySendAsync(new JsonObject { ["t"] = "shots", ["on"] = false });
            return;
        }
        string id = S(m, "id"), have = S(m, "have");
        switch (t)
        {
            case "get_shots": _ = ShotReply(() => LaptopShots.List(have)); break;
            case "shot_view": _ = ShotReply(() => LaptopShots.View(id)); break;
            case "shot_save":
                var want = Ids(m);
                if (want.Count == 0) want.Add(id); // an older phone names one
                var paths = want.Select(LaptopShots.Find).OfType<System.IO.FileInfo>().Select(f => f.FullName).ToList();
                if (paths.Count > 0) _ = SendFilesAsync(paths);
                break;
            case "shot_trash": _ = TrashShots(Ids(m)); break;
        }
    }

    static List<string> Ids(JsonObject m) =>
        (m["ids"] as JsonArray)?.Take(LaptopShots.Limit).Select(x => x?.ToString() ?? "").ToList() ?? new();

    /// <summary>The phone asked you first; here they go to the Recycle Bin.</summary>
    async Task TrashShots(List<string> ids)
    {
        var gone = await Task.Run(() => LaptopShots.Trash(ids));
        await _client.TrySendAsync(new JsonObject { ["t"] = "shot_trash_done", ["ids"] = new JsonArray(gone.Select(x => (JsonNode)x).ToArray()) });
        if (gone.Count > 0)
            ToastWindow.Show(gone.Count == 1 ? "Screenshot deleted" : gone.Count + " screenshots deleted", "From your phone. Find them in the Recycle Bin.");
    }

    async Task ShotReply(Func<JsonObject?> make)
    {
        var o = await Task.Run(make);
        if (o != null) await _client.TrySendAsync(o);
    }

    void LaptopShots_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Set("laptopShots", LaptopShotsBox.IsChecked == true);
        ShotAskBox.IsEnabled = LaptopShotsBox.IsChecked == true;
    }
}
