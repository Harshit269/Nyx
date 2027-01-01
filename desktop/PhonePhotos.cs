using System.ComponentModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>One of the phone's newest photos or screenshots, as a preview on the Photos page.</summary>
public sealed class PhotoItem : INotifyPropertyChanged
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime Time { get; init; }
    public bool Shot { get; init; }
    /// <summary>Which album (the phone's number for the folder); "" when it doesn't say.</summary>
    public string Album { get; init; } = "";
    public string? Preview { get; init; } // the JPEG as it came; decoded only while it's on screen
    WeakReference<BitmapImage>? _thumb;
    public BitmapImage? Thumb
    {
        get
        {
            if (_thumb != null && _thumb.TryGetTarget(out var had)) return had;
            var img = Image(Preview);
            _thumb = img == null ? null : new(img);
            return img;
        }
    }
    /// <summary>The full picture on this laptop, once it has been fetched.</summary>
    public string? Path { get; set; }

    bool _busy;
    public bool Busy
    {
        get => _busy;
        set { _busy = value; PropertyChanged?.Invoke(this, new(nameof(BusyShown))); }
    }

    string _busyText = "Getting it…";
    /// <summary>What the dark cover says while it's busy.</summary>
    public string BusyText
    {
        get => _busyText;
        set { _busyText = value; PropertyChanged?.Invoke(this, new(nameof(BusyText))); }
    }

    bool _selected;
    public bool Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            PropertyChanged?.Invoke(this, new(nameof(SelectedShown)));
        }
    }

    public Visibility SelectedShown => _selected ? Visibility.Visible : Visibility.Collapsed;
    public Visibility BusyShown => _busy ? Visibility.Visible : Visibility.Collapsed;
    bool _badgeOff;
    public bool BadgeOff { get => _badgeOff; set { _badgeOff = value; PropertyChanged?.Invoke(this, new(nameof(ShotBadge))); } }
    public Visibility ShotBadge => Shot && !_badgeOff ? Visibility.Visible : Visibility.Collapsed;
    /// <summary>The heading it stands under.</summary>
    public string Day => DayOf(Time, DateTime.Today);

    internal static string DayOf(DateTime t, DateTime today) =>
        t.Date >= today ? "Today" : t.Date == today.AddDays(-1) ? "Yesterday"
        : t.Date > today.AddDays(-7) ? t.ToString("dddd") : t.Year == today.Year ? t.ToString("MMMM") : t.ToString("MMMM yyyy");

    public string When => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM, HH:mm");
    public string Tip => Name + " · " + Time.ToString("d MMM, HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>From the phone's message; null when it's malformed. The id is MediaStore's number.</summary>
    public static PhotoItem? From(JsonObject o)
    {
        var id = o["id"]?.ToString() ?? "";
        if (id.Length is 0 or > 20 || !id.All(char.IsDigit)) return null;
        return new PhotoItem
        {
            Id = id,
            Name = SafeName(o["name"]?.ToString()),
            Time = MainWindow.TimeOf(o),
            Shot = o["shot"] is JsonValue v && v.TryGetValue(out bool shot) && shot,
            Preview = o["thumb"]?.ToString(),
            Album = o["album"]?.ToString() ?? "",
        };
    }

    static string SafeName(string? n)
    {
        n = System.IO.Path.GetFileName(n ?? "");
        return string.IsNullOrWhiteSpace(n) ? "photo.jpg" : n.Length > 120 ? n[..120] : n;
    }

    /// <summary>A small JPEG sent as base64.</summary>
    public static BitmapImage? Image(string? b64) => PhoneMedia.Picture(b64);

    /// <summary>
    /// The full picture, the right way up. A phone saves a portrait photo lying on its side with a
    /// note of how to turn it, and Windows' decoder leaves the turning to whoever shows the picture.
    /// </summary>
    internal static BitmapSource Full(string path)
    {
        using var file = File.OpenRead(path);
        var saved = BitmapDecoder.Create(file, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        int note = 1;
        try { note = Convert.ToInt32((saved.Metadata as BitmapMetadata)?.GetQuery("System.Photo.Orientation") ?? 1); }
        catch { } // a kind of file that has no such note
        (bool mirrored, int turn) = note switch { 2 => (true, 0), 3 => (false, 180), 4 => (true, 180), 5 => (true, 270), 6 => (false, 90), 7 => (true, 90), 8 => (false, 270), _ => (false, 0) };
        if (!mirrored && turn == 0) return saved;
        return new TransformedBitmap(saved, new TransformGroup { Children = { new ScaleTransform(mirrored ? -1 : 1, 1), new RotateTransform(turn) } });
    }
}

/// <summary>Square cells, as many across as fit at 160 or wider, filling the width.</summary>
public sealed class SquareGrid : System.Windows.Controls.Panel
{
    internal const double MinCell = 160;

    internal static (int Columns, double Cell) Fit(double width)
    {
        if (double.IsInfinity(width) || double.IsNaN(width) || width <= 0) return (4, MinCell);
        int columns = Math.Max(2, (int)(width / MinCell));
        return (columns, width / columns);
    }

    protected override Size MeasureOverride(Size available)
    {
        var (columns, cell) = Fit(available.Width);
        foreach (UIElement c in InternalChildren) c.Measure(new Size(cell, cell));
        int rows = (InternalChildren.Count + columns - 1) / columns;
        return new Size(double.IsInfinity(available.Width) ? columns * cell : available.Width, rows * cell);
    }

    protected override Size ArrangeOverride(Size final)
    {
        var (columns, cell) = Fit(final.Width);
        for (int i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(new Rect(i % columns * cell, i / columns * cell, cell, cell));
        return final;
    }
}

/// <summary>One of the phone's albums, as a card.</summary>
public sealed class AlbumItem
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Kind { get; init; } = "";
    public int Count { get; init; }
    public IReadOnlyList<BitmapImage> Covers { get; init; } = Array.Empty<BitmapImage>();
    public BitmapImage? Big => Covers.Count > 0 ? Covers[0] : null;
    public BitmapImage? Top => Covers.Count > 2 ? Covers[1] : null;
    public BitmapImage? Low => Covers.Count > 2 ? Covers[2] : null;
    public Visibility Few => Covers.Count > 2 ? Visibility.Collapsed : Visibility.Visible;
    public Visibility Many => Covers.Count > 2 ? Visibility.Visible : Visibility.Collapsed;
    public string CountText => Count == 1 ? "1 picture" : Count.ToString("N0") + " pictures";
    public string Tip => Name + ", " + CountText;
    public override string ToString() => Tip; // what a screen reader says for the album, not the class name

    internal static string IconOf(string kind) => kind switch
    {
        "camera" => "IconCamera", "shots" => "IconSmartphone", "chat" => "IconMessage", "social" => "IconHeart", "download" => "IconDownload", "all" => "IconGrid", _ => "IconFolder"
    };
    public System.Windows.Media.Geometry? Icon => Application.Current?.TryFindResource(IconOf(Kind)) as System.Windows.Media.Geometry;

    internal static bool ValidId(string id) => id == "all" || System.Text.RegularExpressions.Regex.IsMatch(id, "^-?[0-9]{1,19}$");

    public static AlbumItem? From(JsonObject o)
    {
        var id = o["id"]?.ToString() ?? "";
        if (!ValidId(id)) return null;
        var name = (o["name"]?.ToString() ?? "").Trim();
        int count = o["count"] is JsonValue v && v.TryGetValue(out int n) ? Math.Max(0, n) : 0;
        return new AlbumItem
        {
            Id = id, Name = name.Length == 0 ? "Pictures" : name.Length > 80 ? name[..80] : name, Kind = o["kind"]?.ToString() ?? "", Count = count,
            Covers = (o["covers"] as JsonArray ?? new JsonArray()).Take(3).Select(c => PhotoItem.Image(c?.ToString())).OfType<BitmapImage>().ToList()
        };
    }
}

/// <summary>A row of an opened album: a heading, or as many pictures as go side by side.</summary>
public sealed record PhotoRow(string? Head, IReadOnlyList<PhotoItem> Items, double Cell)
{
    public bool Same(PhotoRow o) => Head == o.Head && Cell == o.Cell && Items.SequenceEqual(o.Items);

    public static List<PhotoRow> Make(IEnumerable<PhotoItem> items, int columns, double cell)
    {
        var rows = new List<PhotoRow>();
        string? day = null;
        var line = new List<PhotoItem>();
        void End() { if (line.Count > 0) rows.Add(new PhotoRow(null, line.ToArray(), cell)); line.Clear(); }
        foreach (var p in items)
        {
            if (p.Day != day) { End(); rows.Add(new PhotoRow(day = p.Day, Array.Empty<PhotoItem>(), cell)); }
            line.Add(p);
            if (line.Count == columns) End();
        }
        End();
        return rows;
    }
}

/// <summary>Album cards: as many across as fit, filling the width.</summary>
public sealed class CardGrid : System.Windows.Controls.Panel
{
    const double Min = 212, Words = 62;
    static (int, double, double) Fit(double w)
    {
        if (double.IsInfinity(w) || double.IsNaN(w) || w <= 0) w = 4 * Min;
        int cols = Math.Max(2, (int)(w / Min));
        double cell = w / cols;
        return (cols, cell, Math.Floor(cell * 0.8) + Words);
    }

    protected override Size MeasureOverride(Size a)
    {
        var (cols, w, h) = Fit(a.Width);
        foreach (UIElement c in InternalChildren) c.Measure(new Size(w, h));
        return new Size(double.IsInfinity(a.Width) ? cols * w : a.Width, (InternalChildren.Count + cols - 1) / cols * h);
    }

    protected override Size ArrangeOverride(Size f)
    {
        var (cols, w, h) = Fit(f.Width);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(new Rect(i % cols * w, i / cols * h, w, h));
        return f;
    }
}
