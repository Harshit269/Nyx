using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>The screen held still: drag over the part to keep. Enter keeps all of it, Esc or a right-click none.</summary>
public sealed class ShotPick : Window
{
    readonly Int32Rect _at;
    readonly int _w, _h;
    internal readonly Shade Cover = new();
    Point? _from;
    bool _done;

    /// <summary>In the picture's pixels; null when nothing was picked.</summary>
    public Int32Rect? Picked { get; private set; }

    /// <param name="picture">The whole screen.</param>
    /// <param name="at">Where the screen is, as this app sees it.</param>
    public ShotPick(BitmapSource picture, Int32Rect at)
    {
        _at = at; _w = picture.PixelWidth; _h = picture.PixelHeight;
        Title = "Choose what to screenshot";
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual; Left = Top = -32000; Width = Height = 100;
        Background = Brushes.Black; Cursor = Cursors.Cross;
        var all = new Grid();
        var img = new Image { Source = picture, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor); // one to one
        all.Children.Add(img);
        all.Children.Add(Cover);
        Content = all;
        SourceInitialized += (_, _) => Place();
        Loaded += (_, _) => { Place(); if (ShowActivated) { Activate(); Focus(); } }; // again: the first may have changed the scaling
        Deactivated += (_, _) => Finish(null);
        Closing += (_, _) => _done = true;
    }

    void Place() => SetWindowPos(new WindowInteropHelper(this).Handle, new IntPtr(-1), _at.X, _at.Y, _at.Width, _at.Height, 0x10);

    public void Finish(Int32Rect? part)
    {
        if (_done) return;
        _done = true;
        Picked = part;
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Finish(null);
        else if (e.Key == Key.Enter) Finish(new Int32Rect(0, 0, _w, _h));
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e) => Finish(null);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { _from = e.GetPosition(Cover); CaptureMouse(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_from is { } f) Mark(Part(f, e.GetPosition(Cover)));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (_from is not { } f) return;
        _from = null;
        ReleaseMouseCapture();
        if (Part(f, e.GetPosition(Cover)) is { } p) Finish(p); // only a click: try again
    }

    protected override void OnLostMouseCapture(MouseEventArgs e) { _from = null; if (!_done) Mark(null); }

    Int32Rect? Part(Point a, Point b) => Crop(a, b, new Size(Cover.ActualWidth, Cover.ActualHeight), _w, _h);

    internal void Mark(Int32Rect? part)
    {
        double sx = Cover.ActualWidth / _w, sy = Cover.ActualHeight / _h;
        Cover.Part = part is { } p ? new Rect(p.X * sx, p.Y * sy, p.Width * sx, p.Height * sy) : null;
        Cover.Label = part is { } q ? $"{q.Width} × {q.Height}" : "";
        Cover.InvalidateVisual();
    }

    /// <summary>The picture's pixels between two points of the view, or null when that's hardly anything.</summary>
    internal static Int32Rect? Crop(Point a, Point b, Size view, int w, int h)
    {
        if (view.Width <= 0 || view.Height <= 0) return null;
        int X(double v) => (int)Math.Round(Math.Clamp(v / view.Width, 0, 1) * w);
        int Y(double v) => (int)Math.Round(Math.Clamp(v / view.Height, 0, 1) * h);
        int l = X(Math.Min(a.X, b.X)), r = X(Math.Max(a.X, b.X)), t = Y(Math.Min(a.Y, b.Y)), d = Y(Math.Max(a.Y, b.Y));
        return r - l < 8 || d - t < 8 ? null : new Int32Rect(l, t, r - l, d - t);
    }

    /// <summary>Darkens all but the part.</summary>
    internal sealed class Shade : FrameworkElement
    {
        public Rect? Part;
        public string Label = "";
        static readonly Brush Dim = Frozen(Color.FromArgb(0x80, 0, 0, 0)), Pill = Frozen(Color.FromArgb(0xE6, 0x10, 0x10, 0x10));
        static readonly Typeface Font = new("Segoe UI Variable Text, Segoe UI");

        static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (Part is not { } p)
            {
                dc.DrawRectangle(Dim, null, new Rect(0, 0, w, h));
                var hint = Text("Drag over what to screenshot  ·  Enter for the whole screen  ·  Esc to cancel");
                Pillow(dc, hint, (w - hint.Width) / 2, 40);
                return;
            }
            dc.DrawRectangle(Dim, null, new Rect(0, 0, w, p.Top));
            dc.DrawRectangle(Dim, null, new Rect(0, p.Bottom, w, Math.Max(0, h - p.Bottom)));
            dc.DrawRectangle(Dim, null, new Rect(0, p.Top, p.Left, p.Height));
            dc.DrawRectangle(Dim, null, new Rect(p.Right, p.Top, Math.Max(0, w - p.Right), p.Height));
            dc.DrawRectangle(null, new Pen(Brushes.White, 1), p);
            var t = Text(Label);
            double y = p.Bottom + 14 + t.Height > h - 8 ? p.Bottom - t.Height - 14 : p.Bottom + 14;
            Pillow(dc, t, Math.Clamp(p.Right - t.Width - 12, 14, Math.Max(14, w - t.Width - 14)), y);
        }

        FormattedText Text(string s) => new(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Font, 13,
            Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);

        static void Pillow(DrawingContext dc, FormattedText t, double x, double y)
        {
            dc.DrawRoundedRectangle(Pill, null, new Rect(x - 12, y - 6, t.Width + 24, t.Height + 12), 14, 14);
            dc.DrawText(t, new Point(x, y));
        }
    }

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int cy, uint flags);
}
