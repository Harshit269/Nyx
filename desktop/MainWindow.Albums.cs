using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>The phone's albums on the Photos page, and the one that's open.</summary>
public partial class MainWindow
{
    readonly ObservableCollection<AlbumItem> _albums = new();
    readonly List<PhotoItem> _album = new();               // the open one's pictures so far, newest first
    readonly ObservableCollection<PhotoRow> _rows = new(); // the same, as shown
    AlbumItem? _open;
    string _albumReq = "";
    int _albumTotal, _albumNext;
    bool _albumAsked, _albumFresh; // waiting for pictures; they replace what's shown
    bool _oldPhone;                // a Nyx on the phone from before albums: only the newest pictures
    DateTime _albumsAt;
    readonly List<AlbumItem> _albumsComing = new();

    IEnumerable<PhotoItem> EveryPhoto => _photos.Concat(_album);

    Dictionary<string, PhotoItem> Known()
    {
        var d = new Dictionary<string, PhotoItem>();
        foreach (var p in EveryPhoto) d.TryAdd(p.Id, p);
        return d;
    }

    /// <summary>The page came up: the albums as they are now.</summary>
    void PhotosOpened()
    {
        if (!_demo && _client.IsConnected && DateTime.UtcNow - _albumsAt > TimeSpan.FromSeconds(20) && _open == null) AskAlbums();
        PhotoState();
    }

    void AskAlbums()
    {
        if (_demo || !_client.IsConnected) return;
        _albumsAt = DateTime.UtcNow;
        _albumsComing.Clear();
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_albums" });
        var asked = _albumsAt;
        // an older Nyx on the phone doesn't know albums and says nothing
        _ = Task.Delay(6000).ContinueWith(_ => Dispatcher.InvokeAsync(() =>
        {
            if (_albums.Count == 0 && _albumsComing.Count == 0 && _albumsAt == asked && _photos.Count > 0 && _client.IsConnected) { _oldPhone = true; OpenRecent(); }
        }));
    }

    void OpenRecent()
    {
        _open ??= new AlbumItem { Id = "recent", Name = "Newest photos" };
        _album.Clear();
        _album.AddRange(_photos);
        _albumTotal = _albumNext = _album.Count;
        Rows();
        PhotoSay("Update Nyx on your phone to see your albums here.");
        PhotoState();
    }

    void PhotosOff()
    {
        _albums.Clear();
        _album.Clear();
        _open = null;
        _selecting = false;
        Rows();
        PhotosEmptyTitle.Text = "Photos are off on your phone";
        PhotosEmptySub.Text = "On your phone, open Nyx and tap Settings, then Photos on laptop. Your albums then show here.";
        PhotoState();
    }

    void ShowAlbums(JsonObject m)
    {
        if (m["allowed"] is JsonValue v && v.TryGetValue(out bool ok) && !ok) { _photos.Clear(); PhotosOff(); return; }
        if (_oldPhone) { _oldPhone = false; _open = null; _album.Clear(); Rows(); PhotoSay(""); }
        int part = m["part"] is JsonValue pv && pv.TryGetValue(out int n) ? n : 0;
        if (part == 0) _albumsComing.Clear();
        foreach (var o in (m["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(20))
            if (AlbumItem.From(o) is { } a && _albumsComing.Count < 300 && _albumsComing.All(x => x.Id != a.Id)) _albumsComing.Add(a);
        // in place, so the page doesn't jump
        for (int i = 0; i < _albumsComing.Count; i++)
            if (i >= _albums.Count) _albums.Add(_albumsComing[i]);
            else if (!ReferenceEquals(_albums[i], _albumsComing[i])) _albums[i] = _albumsComing[i];
        if (!B(m, "more"))
            while (_albums.Count > _albumsComing.Count) _albums.RemoveAt(_albums.Count - 1);
        PhotosEmptyTitle.Text = "No photos yet";
        PhotosEmptySub.Text = "Photos and screenshots you take on your phone show up here.";
        PhotoState();
    }

    void Album_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AlbumItem a) return;
        if (!_client.IsConnected && !_demo) { PhotoSay("Connect your phone to open its albums."); return; }
        _open = a;
        _album.Clear();
        _albumTotal = a.Count;
        _selecting = false;
        PhotoSay("");
        Rows();
        if (_demo) DemoAlbum(a); else AskAlbum(0);
        PhotoState();
        if (Theme.Motion) Rise(PhotoList, 0);
        AlbumBackBtn.Focus();
    }

    void AlbumBack_Click(object sender, RoutedEventArgs e) => CloseAlbum();

    void CloseAlbum()
    {
        if (_open == null) return;
        var was = _open;
        _open = null;
        _albumReq = "";
        _albumAsked = false;
        _selecting = false;
        foreach (var p in _album) p.Selected = false;
        _album.Clear();
        Rows();
        PhotoSay("");
        PhotoState();
        if (Theme.Motion) Rise(AlbumScroll, 0);
        if (DateTime.UtcNow - _albumsAt > TimeSpan.FromSeconds(60) || _albumsStale) { _albumsStale = false; AskAlbums(); }
        // back on the one it was
        Dispatcher.InvokeAsync(() =>
        {
            if (_albums.FirstOrDefault(a => a.Id == was.Id) is { } now && AlbumList.ItemContainerGenerator.ContainerFromItem(now) is ContentPresenter c
                && System.Windows.Media.VisualTreeHelper.GetChildrenCount(c) > 0 && System.Windows.Media.VisualTreeHelper.GetChild(c, 0) is Button b) b.Focus();
        }, DispatcherPriority.Loaded);
    }

    void AskAlbum(int from)
    {
        if (_open == null || _demo) return;
        if (!_client.IsConnected) { PhotoSay("Connect your phone to see the rest."); return; }
        _albumAsked = true;
        _albumFresh = from == 0;
        var req = _albumReq = Guid.NewGuid().ToString("N")[..12];
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_album", ["id"] = _open.Id, ["from"] = from, ["req"] = req });
        // nothing at all: let scrolling ask again
        _ = Task.Delay(30000).ContinueWith(_ => Dispatcher.InvokeAsync(() => { if (_albumReq == req && _albumAsked) { _albumAsked = false; PhotoState(); } }));
    }

    void ShowAlbum(JsonObject m)
    {
        if (_open == null || S(m, "req") != _albumReq || _albumReq.Length == 0) return; // another was opened since
        var known = Known();
        if (_albumFresh) { _album.Clear(); _albumFresh = false; }
        var have = _album.Select(p => p.Id).ToHashSet();
        var leaving = _trashReqs.Values.SelectMany(x => x).ToHashSet();
        foreach (var o in (m["items"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Take(60))
            if (PhotoItem.From(o) is { } p && have.Add(p.Id))
            {
                if (known.TryGetValue(p.Id, out var same)) p = same;
                if (leaving.Contains(p.Id)) { p.BusyText = ConfirmText; p.Busy = true; }
                p.BadgeOff = _open.Kind == "shots"; // they all are
                _album.Add(p);
            }
        _albumTotal = Math.Clamp(m["total"] is JsonValue t && t.TryGetValue(out int total) ? total : 0, _album.Count, 10_000_000);
        _albumNext = m["next"] is JsonValue x && x.TryGetValue(out int next) ? next : _album.Count;
        if (B(m, "done"))
        {
            _albumAsked = false;
            if ((m["items"] as JsonArray)?.Count is null or 0) _albumTotal = _album.Count; // that's all there is
        }
        Rows();
        PhotoState();
        Dispatcher.InvokeAsync(More, DispatcherPriority.Background); // a tall window may have room left
    }

    // ------------------------------------------------------------------ as rows

    double _photoWidth;

    void Rows()
    {
        double width = (_photoWidth > 0 ? _photoWidth : 800) - 32 - 14; // its margins, and the scroll bar
        var (columns, cell) = SquareGrid.Fit(width);
        var want = PhotoRow.Make(_album, columns, Math.Floor(cell));
        int same = 0;
        while (same < want.Count && same < _rows.Count && want[same].Same(_rows[same])) same++;
        while (_rows.Count > same) _rows.RemoveAt(_rows.Count - 1);
        for (int i = same; i < want.Count; i++) _rows.Add(want[i]);
    }

    void PhotoList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - _photoWidth) < 1) return;
        _photoWidth = e.NewSize.Width;
        Rows();
    }

    void PhotoList_Scrolled(object sender, ScrollChangedEventArgs e) => More();

    /// <summary>Near the end: the next pictures.</summary>
    void More()
    {
        if (_open == null || _albumAsked || _oldPhone || _demo || _album.Count >= _albumTotal || !PhotoList.IsVisible) return;
        if (Scroller(PhotoList) is not { } sv || sv.VerticalOffset + sv.ViewportHeight * 2.5 < sv.ExtentHeight) return;
        if (!_client.IsConnected) return;
        AskAlbum(_albumNext);
    }

    // ------------------------------------------------------------------ changes on the phone

    bool _albumsStale;
    DispatcherTimer? _albumsSoon;

    void NewInAlbums(PhotoItem p)
    {
        if (_open != null && !_oldPhone && (_open.Id == "all" || (p.Album.Length > 0 && _open.Id == p.Album)) && _album.All(x => x.Id != p.Id) && !_albumFresh)
        {
            _album.Insert(0, p);
            _albumTotal++;
            _albumNext++;
            Rows();
        }
        AlbumsChanged();
    }

    void GoneFromAlbums(HashSet<string> gone)
    {
        int n = _album.RemoveAll(p => gone.Contains(p.Id));
        _albumTotal = Math.Max(_album.Count, _albumTotal - n);
        _albumNext = Math.Max(0, _albumNext - n);
        Rows();
        AlbumsChanged();
    }

    /// <summary>Counts and covers are out of date: again shortly, when they're on screen.</summary>
    void AlbumsChanged()
    {
        _albumsAt = default;
        if (_open != null) { _albumsStale = true; return; }
        if (!Watching(PagePictures)) return;
        _albumsSoon ??= new DispatcherTimer(TimeSpan.FromSeconds(1.5), DispatcherPriority.Background, (_, _) => { _albumsSoon!.Stop(); AskAlbums(); }, Dispatcher);
        _albumsSoon.Stop();
        _albumsSoon.Start();
    }

    // ------------------------------------------------------------------ --demo

    void DemoAlbums()
    {
        var names = new[] { ("all", "All photos", "all", 1284), ("1", "Camera", "camera", 742), ("2", "Screenshots", "shots", 318), ("3", "WhatsApp Images", "chat", 96),
            ("4", "Instagram", "social", 41), ("5", "Download", "download", 17), ("6", "Trips", "folder", 69), ("7", "Wallpapers", "folder", 1) };
        var items = new JsonArray();
        for (int i = 0; i < names.Length; i++)
        {
            var covers = new JsonArray();
            for (int c = 0; c < Math.Min(3, names[i].Item4); c++) covers.Add(DemoPicture(i * 2 + c * 3, 320, 320));
            items.Add(new JsonObject { ["id"] = names[i].Item1, ["name"] = names[i].Item2, ["kind"] = names[i].Item3, ["count"] = names[i].Item4, ["covers"] = covers });
        }
        ShowAlbums(new JsonObject { ["allowed"] = true, ["items"] = items });
    }

    void DemoAlbum(AlbumItem a)
    {
        for (int i = 0; i < Math.Min(40, a.Count); i++)
            if (PhotoItem.From(new JsonObject
            {
                ["id"] = (500 + i).ToString(), ["name"] = $"IMG_{i}.jpg", ["time"] = DateTimeOffset.Now.AddHours(-i * 7).ToUnixTimeMilliseconds(),
                ["shot"] = a.Kind == "shots", ["thumb"] = DemoPicture(i, 320, 320)
            }) is { } p) _album.Add(p);
        Rows();
    }
}
