using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>Photos from the phone: previews on their own page, full pictures on a click.</summary>
public partial class MainWindow
{
    readonly ObservableCollection<PhotoItem> _photos = new();
    // photos asked for, by request id: what to do once the full picture arrives
    readonly Dictionary<string, (PhotoItem Item, string Then)> _photoReqs = new();

    partial void InitPhotos()
    {
        PhotoList.ItemsSource = _photos;
        ShotPopupsBox.IsChecked = AppPrefs.Get("shotPopups", true);
    }

    partial void DemoPhotos()
    {
        var items = new JsonArray();
        for (int i = 0; i < 14; i++)
            items.Add(new JsonObject
            {
                ["id"] = (100 + i).ToString(), ["name"] = i % 4 == 1 ? $"Screenshot_{i}.png" : $"IMG_{i}.jpg", ["shot"] = i % 4 == 1,
                ["time"] = DateTimeOffset.Now.AddHours(-i * 5).ToUnixTimeMilliseconds(),
                ["thumb"] = DemoPicture(i, i % 3 == 0 ? 320 : 240, i % 3 == 0 ? 240 : 320)
            });
        ShowPhotos(new JsonObject { ["allowed"] = true, ["items"] = items });
    }

    partial void RequestPhotos() => _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_photos" });

    partial void PhotosGone()
    {
        foreach (var p in _photos) p.Busy = false;
        _photoReqs.Clear();
        if (_trashReqs.Count > 0) PhotoSay("The phone disconnected, so Nyx doesn't know whether the pictures were deleted. The list updates when it's back.");
        _trashReqs.Clear();
        PhotoState();
    }

    partial void PhotoMessage(string t, JsonObject m, ref bool handled)
    {
        if (t == "photos") { ShowPhotos(m); handled = true; }
        else if (t == "photo_new") { AddPhoto(m); handled = true; }
        else if (t == "photo_trash_wait") { TrashWaiting(m); handled = true; }
        else if (t == "photo_trash_done") { TrashDone(m); handled = true; }
    }

    // ------------------------------------------------------------------ photos

    void ShowPhotos(JsonObject m)
    {
        if (m["allowed"]?.GetValue<bool>() == false)
        {
            _photos.Clear();
            _selecting = false;
            PhotosEmptyTitle.Text = "Photos are off on your phone";
            PhotosEmptySub.Text = "On your phone, open Nyx and tap Settings, then Photos on laptop. Your newest photos and screenshots then show here: click one to open it.";
            PhotoState();
            return;
        }
        var keep = _photos.Where(p => p.Path != null).ToDictionary(p => p.Id, p => p.Path);
        var picked = _photos.Where(p => p.Selected).Select(p => p.Id).ToHashSet();
        var leaving = _trashReqs.Values.SelectMany(x => x).ToHashSet();
        _photos.Clear();
        if (m["items"] is JsonArray items)
            foreach (var o in items.OfType<JsonObject>().Take(60))
                if (PhotoItem.From(o) is { } p) { 
                    if (keep.TryGetValue(p.Id, out var path)) p.Path = path;
                    p.Selected = _selecting && picked.Contains(p.Id);
                    if (leaving.Contains(p.Id)) { p.BusyText = ConfirmText; p.Busy = true; }
                    _photos.Add(p);
                }
        PhotosEmptyTitle.Text = "No photos yet";
        PhotosEmptySub.Text = "Photos and screenshots you take on your phone show up here.";
        PhotoState();
    }

    void AddPhoto(JsonObject m)
    {
        if (PhotoItem.From(m) is not { } p || _photos.Any(x => x.Id == p.Id)) return;
        _photos.Insert(0, p);
        while (_photos.Count > 60) _photos.RemoveAt(_photos.Count - 1);
        PhotoState();
        if (!Watching(PagePictures)) _nav[PagePictures].Count++;
        if (p.Shot && ShotPopupsBox.IsChecked == true)
            ToastWindow.Show("Screenshot from your phone", "Click to open it on the laptop.", () => Dispatcher.InvokeAsync(() => FetchPhoto(p, "open")), 8);
    }

    void PhotoState()
    {
        PhotosEmpty.Visibility = _photos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int shots = _photos.Count(p => p.Shot), pics = _photos.Count - shots;
        static string Some(int n, string one) => n == 1 ? "1 " + one : n + " " + one + "s";
        PhotoSummary.Text = _photos.Count == 0 ? "Photos"
            : shots == 0 ? Some(pics, "photo")
            : pics == 0 ? Some(shots, "screenshot")
            : Some(pics, "photo") + ", " + Some(shots, "screenshot");

        if (_photos.Count == 0) _selecting = false;
        int picked = _photos.Count(p => p.Selected);
        PhotoSelectBtn.Visibility = _photos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PhotoSelectBtn.Content = _selecting ? "Cancel" : "Select";
        PhotoRefreshBtn.Visibility = _selecting ? Visibility.Collapsed : Visibility.Visible;
        PhotoDeleteBtn.Visibility = _selecting ? Visibility.Visible : Visibility.Collapsed;
        PhotoDeleteBtn.Content = picked > 0 ? "Delete " + picked : "Delete";
        PhotoDeleteBtn.IsEnabled = picked > 0;
    }

    // ------------------------------------------------------------------ deleting (the phone asks first)

    const string ConfirmText = "Confirm on your phone";
    // deletions waiting for your answer on the phone: request id -> picture ids
    readonly Dictionary<string, List<string>> _trashReqs = new();
    bool _selecting;

    void PhotoSay(string text)
    {
        PhotoNote.Text = text;
        PhotoNote.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void PhotoSelect_Click(object sender, RoutedEventArgs e) => SelectMode(!_selecting);

    void SelectMode(bool on)
    {
        _selecting = on;
        foreach (var p in _photos) p.Selected = false;
        PhotoSay(on ? "Click the pictures to delete. Your phone asks before anything is moved to its trash." : "");
        PhotoState();
    }

    void PhotoDelete_Click(object sender, RoutedEventArgs e) => DeletePhotos(_photos.Where(p => p.Selected).ToList());
    void PhotoDelete_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) DeletePhotos(new() { p }); }

    void PhotoList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && _selecting) { SelectMode(false); e.Handled = true; }
        if (e.Key != System.Windows.Input.Key.Delete) return;
        e.Handled = true;
        if (_selecting) DeletePhotos(_photos.Where(p => p.Selected).ToList());
        else if (PhotoOf(e.OriginalSource) is { } p) DeletePhotos(new() { p });
    }

    /// <summary>Asks the phone to move them to its trash. Nothing happens until you allow it there.</summary>
    void DeletePhotos(List<PhotoItem> items)
    {
        items = items.Where(p => !p.Busy).Take(60).ToList();
        if (items.Count == 0) return;
        if (!_client.IsConnected) { PhotoSay("Connect your phone to delete pictures from it."); return; }
        var req = Guid.NewGuid().ToString("N")[..12];
        _trashReqs[req] = items.Select(p => p.Id).ToList();
        _selecting = false;
        foreach (var p in _photos) p.Selected = false;
        foreach (var p in items) { p.BusyText = ConfirmText; p.Busy = true; }
        PhotoSay("Asking your phone…");
        PhotoState();
        _ = _client.TrySendAsync(new JsonObject
        {
            ["t"] = "photo_trash", ["req"] = req, ["ids"] = new JsonArray(items.Select(p => (JsonNode)p.Id).ToArray())
        });
        // no answer in two minutes: let go (a late answer is still handled)
        _ = Task.Delay(TimeSpan.FromSeconds(125)).ContinueWith(_ => Dispatcher.InvokeAsync(() =>
        {
            if (!_trashReqs.ContainsKey(req)) return;
            TrashOver(req);
            PhotoSay("Nothing was confirmed on your phone, so nothing was deleted. If it never asked, update Nyx on the phone.");
        }));
    }

    List<string> TrashOver(string req)
    {
        if (!_trashReqs.Remove(req, out var ids)) return new();
        foreach (var p in _photos.Where(p => ids.Contains(p.Id))) p.Busy = false;
        return ids;
    }

    void TrashWaiting(JsonObject m)
    {
        if (!_trashReqs.ContainsKey(S(m, "req"))) return;
        PhotoSay(B(m, "notif")
            ? "Tap Nyx's notification on your phone, then Allow, to move them to its trash."
            : "Tap Allow on your phone to move them to its trash.");
    }

    void TrashDone(JsonObject m)
    {
        TrashOver(S(m, "req"));
        if (!B(m, "ok"))
        {
            var why = S(m, "msg");
            PhotoSay(why.Length is > 0 and < 200 ? why : "Your phone didn't delete them.");
            return;
        }
        var gone = (m["ids"] as JsonArray)?.Select(x => x?.ToString() ?? "").ToHashSet() ?? new();
        int n = 0;
        for (int i = _photos.Count - 1; i >= 0; i--)
            if (gone.Contains(_photos[i].Id)) { _photos.RemoveAt(i); n++; }
        PhotoSay((n == 1 ? "1 picture" : n + " pictures") + " moved to your phone's trash, where you can restore " + (n == 1 ? "it." : "them."));
        PhotoState();
        if (_client.IsConnected) _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_photos" }); // older ones fill the gap
    }

    void PhotosRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_client.IsConnected) _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_photos" });
    }

    static PhotoItem? PhotoOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as PhotoItem;

    void Photo_Click(object sender, RoutedEventArgs e)
    {
        if (PhotoOf(sender) is not { } p) return;
        if (!_selecting) { FetchPhoto(p, "open"); return; }
        if (!p.Busy) p.Selected = !p.Selected;
        PhotoState();
    }
    void PhotoOpen_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "open"); }
    void PhotoCopy_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "copy"); }
    void PhotoFolder_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "folder"); }

    /// <summary>Gets the full picture from the phone (once), then opens, copies or shows it.</summary>
    void FetchPhoto(PhotoItem p, string then)
    {
        if (p.Path != null && File.Exists(p.Path)) { PhotoThen(p.Path, then); return; }
        if (!_client.IsConnected) { ToastWindow.Show("Phone not connected", "Connect your phone to get this picture."); return; }
        if (p.Busy) return;
        p.BusyText = "Getting it…";
        p.Busy = true;
        var req = Guid.NewGuid().ToString("N")[..12];
        _photoReqs[req] = (p, then);
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "photo_get", ["id"] = p.Id, ["req"] = req });
        // the phone may be gone or say no: don't spin forever
        _ = Task.Delay(TimeSpan.FromSeconds(60)).ContinueWith(_ => Dispatcher.InvokeAsync(() =>
        {
            if (_photoReqs.Remove(req)) p.Busy = false;
        }));
    }

    partial void PhotoArrived(FileTransfer.Received f, ref bool handled)
    {
        if (f.Req == null || !_photoReqs.Remove(f.Req, out var r)) return;
        handled = true;
        r.Item.Busy = false;
        if (!f.Ok || f.Path == null) { ToastWindow.Show("Couldn't get " + f.Name, f.Message); return; }
        r.Item.Path = f.Path;
        PhotoThen(f.Path, r.Then);
    }

    internal static bool IsPicture(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant()
        is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".heic" or ".heif" or ".avif" or ".dng" or ".tif" or ".tiff";

    static void PhotoThen(string path, string then)
    {
        try
        {
            switch (then)
            {
                case "copy":
                    var img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.UriSource = new Uri(path);
                    img.EndInit();
                    Clipboard.SetImage(img);
                    ToastWindow.Show("Picture copied", "Paste it anywhere on the laptop.");
                    break;
                case "folder":
                    Process.Start(new ProcessStartInfo(Sys.Explorer) { ArgumentList = { "/select," + path } });
                    break;
                default:
                    // the phone chose the file's name: only a picture is ever opened, anything else just shown
                    if (!IsPicture(path)) { PhotoThen(path, "folder"); break; }
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    break;
            }
        }
        catch (Exception ex) { Diag.Log("photo: " + ex.Message); }
    }

    void ShotPopups_Click(object sender, RoutedEventArgs e) =>
        AppPrefs.Set("shotPopups", ShotPopupsBox.IsChecked == true);
}
