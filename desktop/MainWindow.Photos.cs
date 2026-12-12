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
        PhotoList.ItemsSource = _rows;
        AlbumList.ItemsSource = _albums;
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
        DemoAlbums();
    }

    partial void RequestPhotos()
    {
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_photos" });
        // a phone just linked: its albums, when they're on screen (else when the page is opened)
        _albumsAt = default;
        if (NavList.SelectedIndex == PagePictures) { if (_open != null && !_oldPhone) AskAlbum(0); AskAlbums(); }
    }

    partial void PhotosGone()
    {
        foreach (var p in EveryPhoto) p.Busy = false;
        _photoReqs.Clear();
        _albumAsked = false; // whatever was coming isn't any more
        _albumReq = "";
        if (_trashReqs.Count > 0) PhotoSay("The phone disconnected, so Nyx doesn't know whether the pictures were deleted. The list updates when it's back.");
        _trashReqs.Clear();
        PhotoState();
    }

    partial void PhotoMessage(string t, JsonObject m, ref bool handled)
    {
        if (t == "photos") { ShowPhotos(m); handled = true; }
        else if (t == "albums") { ShowAlbums(m); handled = true; }
        else if (t == "album") { ShowAlbum(m); handled = true; }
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
            PhotosOff();
            return;
        }
        var known = Known();
        var leaving = _trashReqs.Values.SelectMany(x => x).ToHashSet();
        _photos.Clear();
        if (m["items"] is JsonArray items)
            foreach (var o in items.OfType<JsonObject>().Take(60))
                if (PhotoItem.From(o) is { } p) {
                    if (known.TryGetValue(p.Id, out var same)) p = same;
                    if (leaving.Contains(p.Id)) { p.BusyText = ConfirmText; p.Busy = true; }
                    _photos.Add(p);
                }
        PhotosEmptyTitle.Text = "No photos yet";
        PhotosEmptySub.Text = "Photos and screenshots you take on your phone show up here.";
        if (_oldPhone) OpenRecent();
        PhotoState();
    }

    void AddPhoto(JsonObject m)
    {
        if (PhotoItem.From(m) is not { } p || _photos.Any(x => x.Id == p.Id)) return;
        NewInAlbums(p);
        _photos.Insert(0, p);
        while (_photos.Count > 60) _photos.RemoveAt(_photos.Count - 1);
        PhotoState();
        if (!Watching(PagePictures)) _nav[PagePictures].Count++;
        if (p.Shot && ShotPopupsBox.IsChecked == true && !HeldForFocus("Screenshots"))
            ToastWindow.Show("Screenshot from your phone", "Click to open it on the laptop.", () => Dispatcher.InvokeAsync(() => FetchPhoto(p, "open")), 8);
    }

    void PhotoState()
    {
        bool open = _open != null;
        PhotosEmpty.Visibility = (open ? _album.Count == 0 && !_albumAsked : _albums.Count == 0) ? Visibility.Visible : Visibility.Collapsed;
        PhotoSummary.Text = open ? _open!.Name : "Albums";
        PhotoCap.Text = !open ? "From your phone" : _albumTotal == 1 ? "1 picture" : _albumTotal.ToString("N0") + " pictures";
        AlbumBackBtn.Visibility = open && !_oldPhone ? Visibility.Visible : Visibility.Collapsed;
        AlbumScroll.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        PhotoList.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

        if (_album.Count == 0) _selecting = false;
        int picked = _album.Count(p => p.Selected);
        PhotoSelectBtn.Visibility = open && _album.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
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
        foreach (var p in EveryPhoto) p.Selected = false;
        PhotoSay(on ? "Click the pictures to delete. Your phone asks before anything is moved to its trash." : "");
        PhotoState();
    }

    void PhotoDelete_Click(object sender, RoutedEventArgs e) => DeletePhotos(_album.Where(p => p.Selected).ToList());
    void PhotoDelete_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) DeletePhotos(new() { p }); }

    void PhotoList_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape) { if (_selecting) SelectMode(false); else if (!_oldPhone) CloseAlbum(); e.Handled = true; return; }
        if (e.Key != System.Windows.Input.Key.Delete) return;
        e.Handled = true;
        if (_selecting) DeletePhotos(_album.Where(p => p.Selected).ToList());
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
        foreach (var p in EveryPhoto) p.Selected = false;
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
        foreach (var p in EveryPhoto.Where(p => ids.Contains(p.Id))) p.Busy = false;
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
        n = EveryPhoto.Where(p => gone.Contains(p.Id)).Select(p => p.Id).Distinct().Count();
        for (int i = _photos.Count - 1; i >= 0; i--)
            if (gone.Contains(_photos[i].Id)) _photos.RemoveAt(i);
        GoneFromAlbums(gone);
        PhotoSay((n == 1 ? "1 picture" : n + " pictures") + " moved to your phone's trash, where you can restore " + (n == 1 ? "it." : "them."));
        PhotoState();
        if (_client.IsConnected) _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_photos" }); // older ones fill the gap
    }

    void PhotosRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_client.IsConnected) _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_photos" });
        if (_open != null && !_oldPhone) AskAlbum(0); else AskAlbums();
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
    void HomePhoto_Click(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "open"); }
    void PhotoOpen_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "open"); }
    void PhotoCopy_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "copy"); }
    void PhotoShare_Menu(object sender, RoutedEventArgs e) { if (PhotoOf(sender) is { } p) FetchPhoto(p, "share"); }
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

    string? _sharing;
    Windows.ApplicationModel.DataTransfer.DataTransferManager? _share;

    /// <summary>Windows' own share window: mail, WhatsApp, a nearby PC…</summary>
    void ShareFile(string path)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (_share == null)
        {
            _share = Windows.ApplicationModel.DataTransfer.DataTransferManagerInterop.GetForWindow(hwnd);
            _share.DataRequested += async (_, e) =>
            {
                var wait = e.Request.GetDeferral();
                try
                {
                    string p = _sharing!;
                    e.Request.Data.Properties.Title = Path.GetFileName(p);
                    e.Request.Data.SetStorageItems(new[] { await Windows.Storage.StorageFile.GetFileFromPathAsync(p) });
                }
                catch (Exception ex) { Diag.Log("share: " + ex.Message); e.Request.FailWithDisplayText("Couldn't open this picture."); }
                finally { wait.Complete(); }
            };
        }
        _sharing = path;
        Windows.ApplicationModel.DataTransfer.DataTransferManagerInterop.ShowShareUIForWindow(hwnd);
    }

    void PhotoThen(string path, string then)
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
                    try { Clipboard.SetImage(img); }
                    catch { ToastWindow.Show("Couldn't copy the picture", "Another app is using the clipboard. Try again."); break; }
                    ToastWindow.Show("Picture copied", "Paste it anywhere on the laptop.");
                    break;
                case "share": ShareFile(path); break;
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
