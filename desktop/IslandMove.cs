using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// Moving the island: hold it for three seconds (a line fills meanwhile) and it comes along with
/// the pointer, left and right along the top of the screen. It settles in the middle when it's
/// let go near there. Where it sits is kept as a share of the screen's width, so it stays put on
/// another resolution.
/// </summary>
public sealed partial class Island
{
    const double HoldSeconds = 3, SnapWithin = 24;

    readonly TranslateTransform _slide = new();
    readonly Border _fill = new() { Opacity = 0, IsHitTestVisible = false, RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0, 1) };
    readonly DispatcherTimer _hold = new() { Interval = TimeSpan.FromSeconds(HoldSeconds) };
    double _at = 0.5;       // its middle, as a share of the screen's width
    double _windowMid;      // the window's middle (it stays on the screen, whole)
    Point _from;
    double _grab;
    bool _carrying, _moved;

    void SetUpMove()
    {
        _hover.RenderTransform = _slide;
        _fill.SetResourceReference(Border.BackgroundProperty, "Red");
        Stylus.SetIsPressAndHoldEnabled(this, false); // a held finger is a held button, not a right click
        _hold.Tick += (_, _) => PickUp();
        _body.SizeChanged += (_, _) => Slide();
        PreviewMouseLeftButtonDown += (_, e) => { if (!_panel.Editing && !TakesDrags(e.OriginalSource)) HoldStart(Pointer()); };
        PreviewMouseMove += (_, _) => { if (_hold.IsEnabled || _carrying) Carry(Pointer()); };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            bool carried = _carrying, held = _hold.IsEnabled;
            PutDown();
            // a carried island doesn't open too, nor one whose press ended somewhere else
            if (carried || held && !_open && !new Rect(_hover.RenderSize).Contains(e.GetPosition(_hover))) e.Handled = true;
        };
        _hover.LostMouseCapture += (_, e) => { if (e.OriginalSource == _hover) PutDown(); };
    }

    /// <summary>Things you press and drag, or type in: holding those isn't holding the island.</summary>
    static bool TakesDrags(object source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is TextBox or LyricsView.DotBar or System.Windows.Controls.Primitives.ScrollBar) return true;
        return false;
    }

    void HoldStart(Point p)
    {
        _from = p;
        _moved = false;
        if (!_open) _hover.CaptureMouse(); // the closed bar is thin: a hand that shakes a little keeps it
        _hold.Start();
        // the thin bar fills up whole; a pill or the open island gets a line along its bottom
        bool thin = !_open && _body.ActualHeight < 16;
        double r = thin ? 0 : Math.Min(26, _body.ActualHeight / 2);
        _fill.Height = thin ? double.NaN : 3;
        _fill.CornerRadius = new CornerRadius(thin ? _body.ActualHeight / 2 : 1.5);
        _fill.VerticalAlignment = thin ? VerticalAlignment.Stretch : VerticalAlignment.Bottom;
        _fill.Margin = new Thickness(r, 0, r, 0);
        _fill.BeginAnimation(OpacityProperty, null);
        _fill.Opacity = 1;
        // it starts after a moment, so a plain click shows nothing
        _fill.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromSeconds(HoldSeconds - 0.4)) { BeginTime = TimeSpan.FromSeconds(0.4) });
    }

    /// <summary>Held long enough: from here it follows the pointer.</summary>
    void PickUp()
    {
        _hold.Stop();
        if (Mouse.LeftButton != MouseButtonState.Pressed || !_hover.CaptureMouse()) { PutDown(); return; }
        _carrying = true;
        _openLater.Stop();
        _from = Pointer();
        // the closed one keeps its place under the pointer; the open one folds and comes to it
        _grab = _open ? 0 : Middle() - _from.X;
        if (_open) Fold(now: true);
        _body.Cursor = _hover.Cursor = Cursors.SizeWE;
    }

    void Carry(Point p)
    {
        if (!_carrying)
        {
            // moved away before the time was up: a click or a swipe, not a hold
            if (Math.Abs(p.X - _from.X) > (_open ? 6 : 24) || Math.Abs(p.Y - _from.Y) > (_open ? 6 : 24)) PutDown();
            return;
        }
        if (!_moved && Math.Abs(p.X - _from.X) < 3) return;
        _moved = true;
        double screen = SystemParameters.PrimaryScreenWidth;
        _at = Snapped(Math.Clamp(p.X + _grab, 0, screen), screen) / screen; // past an edge means against it, however wide it gets
        Place();
    }

    void PutDown()
    {
        _hold.Stop();
        bool carried = _carrying;
        _carrying = false;
        _fill.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        if (carried) // the full line fades, so you see it has landed
        {
            ((ScaleTransform)_fill.RenderTransform).ScaleX = 1;
            Fade(_fill, 0, 260, then: () => { if (!_hold.IsEnabled) ((ScaleTransform)_fill.RenderTransform).ScaleX = 0; });
        }
        else { ((ScaleTransform)_fill.RenderTransform).ScaleX = 0; _fill.Opacity = 0; }
        _body.Cursor = _hover.Cursor = null;
        if (_hover.IsMouseCaptured) _hover.ReleaseMouseCapture();
        if (!carried) return;
        if (_moved) AppPrefs.SetText("islandAt", _at.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture));
        _tuckLater.Start();
    }

    // ------------------------------------------------------------------ where it sits

    /// <summary>At the top of the main screen, where you left it (the middle to start).</summary>
    void Place()
    {
        double screen = SystemParameters.PrimaryScreenWidth;
        _windowMid = Fit(_at * screen, Width, screen, 0);
        Left = Math.Round(_windowMid - Width / 2);
        Top = 0;
        Slide();
    }

    /// <summary>
    /// The window is as wide as the open island and stays on the screen, so near an edge the
    /// closed one sits off the window's middle, and moves in as it opens.
    /// </summary>
    void Slide() => _slide.X = Math.Round((Middle() - _windowMid) / _k);

    /// <summary>The island's middle on the screen at the width it has now.</summary>
    double Middle() => Fit(_at * SystemParameters.PrimaryScreenWidth, _body.ActualWidth * _k, SystemParameters.PrimaryScreenWidth, Shadow * _k);

    /// <summary>The nearest middle to the one asked for that keeps something this wide on the screen.</summary>
    public static double Fit(double middle, double width, double screen, double gap)
    {
        double least = width / 2 + gap;
        return least * 2 >= screen ? screen / 2 : Math.Clamp(middle, least, screen - least);
    }

    /// <summary>Near the middle of the screen counts as the middle.</summary>
    public static double Snapped(double middle, double screen) => Math.Abs(middle - screen / 2) <= SnapWithin ? screen / 2 : middle;

    /// <summary>The saved place (the middle when there's none, or it can't be read).</summary>
    public static double PlaceOf(string saved) =>
        double.TryParse(saved, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double at) && at is >= 0 and <= 1 ? at : 0.5;

    Point Pointer()
    {
        if (!GetCursorPos(out var p)) return _from;
        var at = new Point(p.X, p.Y);
        return PresentationSource.FromVisual(this)?.CompositionTarget is { } t ? t.TransformFromDevice.Transform(at) : at;
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
}
