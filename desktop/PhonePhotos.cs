using System.ComponentModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>One of the phone's newest photos or screenshots, as a preview on the Photos page.</summary>
public sealed class PhotoItem : INotifyPropertyChanged
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public DateTime Time { get; init; }
    public bool Shot { get; init; }
    public BitmapImage? Thumb { get; init; }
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
    public Visibility ShotBadge => Shot ? Visibility.Visible : Visibility.Collapsed;
    public string When => Time.Date == DateTime.Today ? Time.ToString("HH:mm") : Time.ToString("d MMM, HH:mm");
    public string Tip => Name + " · " + Time.ToString("d MMM, HH:mm");

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>From the phone's message; null when it's malformed. The id is MediaStore's number.</summary>
    public static PhotoItem? From(JsonObject o)
    {
        var id = o["id"]?.ToString() ?? "";
        if (id.Length is 0 or > 20 || !id.All(char.IsDigit)) return null;
        long ms = 0;
        try { ms = o["time"]?.GetValue<long>() ?? 0; } catch { }
        return new PhotoItem
        {
            Id = id,
            Name = SafeName(o["name"]?.ToString()),
            Time = ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.Now,
            Shot = o["shot"]?.GetValue<bool>() == true,
            Thumb = Image(o["thumb"]?.ToString()),
        };
    }

    static string SafeName(string? n)
    {
        n = System.IO.Path.GetFileName(n ?? "");
        return string.IsNullOrWhiteSpace(n) ? "photo.jpg" : n.Length > 120 ? n[..120] : n;
    }

    /// <summary>A small JPEG sent as base64.</summary>
    public static BitmapImage? Image(string? b64) => PhoneMedia.Picture(b64);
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
