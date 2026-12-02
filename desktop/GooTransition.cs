using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>
/// The light/dark switch, with the website's own numbers (docs/index.html, "theme switch"): the new
/// theme oozes out of the theme button as a gooey, dotted blob, and the page is never blank. A
/// picture of the window in its NEW look is laid over the (still old) window and revealed through a
/// mask with two parts:
///  1. dotted goo: a growing circle plus 18 wriggling tendrils, melted together like SVG's goo
///     filter (blur, then alpha × 22 − 9), seen through a 9 px dot grid whose dots swell from 1.6
///     to 6.4 until they merge;
///  2. a solid core 90 px inside the blob's edge with a soft rim.
/// The circle follows one ease-in-out from start to end, so it never slows halfway. At the end the
/// theme swaps under the picture, which stays until the page beneath has been drawn: both look the
/// same at that moment, so nothing flashes and nothing waits.
///
/// The masks run on the graphics card; only the goo's small grid is worked out on the processor.
/// </summary>
public static class GooTransition
{
    const double FieldCell = 4;              // the goo is worked out on a 4 px grid
    const double Pitch = 9;                  // the dots' grid
    const double DotFrom = 1.6, DotTo = 6.4; // 6.4 > 9·√2 / 2, so by the end the dots have merged
    public const double SpreadMs = 1500;
    const double CoreInset = 90, CoreSoft = 18;

    /// <summary>Time run ahead at the start: the website's curve, but it winds up sooner.</summary>
    static double Sooner(double t) => Math.Pow(t, 0.65);

    /// <summary>How far the circle has spread: quick to get going, soft at the edges.</summary>
    public static double Spread(double t)
    {
        double u = Sooner(t);
        return u < 0.5 ? 4 * u * u * u : 1 - Math.Pow(-2 * u + 2, 3) / 2;
    }

    /// <summary>The share of a normal distribution below z: a blurred edge's profile.</summary>
    static double Below(double z) => 1 / (1 + Math.Exp(-1.702 * z));

    /// <param name="newLook">The window as it will look in the new theme (a device-pixel picture).</param>
    /// <param name="swap">Switches the theme underneath; called once at the end (or when cut short).</param>
    /// <param name="face">The theme button, to draw on top while it plays. Null: none was pressed.</param>
    /// <returns>Jumps straight to the end. Null if the overlay couldn't be set up (swap then yourself).</returns>
    public static Action? Run(Window window, Point origin, BitmapSource newLook, Action swap, Action ended, SwitchFace? face)
    {
        if (window.Content is not FrameworkElement root || root.ActualWidth < 1) return null;
        var layer = AdornerLayer.GetAdornerLayer(root);
        if (layer == null) return null;

        double w = root.ActualWidth, h = root.ActualHeight;
        int cols = (int)Math.Ceiling(w / FieldCell) + 1, rows = (int)Math.Ceiling(h / FieldCell) + 1;
        // as far as the farthest corner, and a bit, so even its rim clears the window
        double maxR = new[] { new Point(0, 0), new Point(w, 0), new Point(0, h), new Point(w, h) }.Max(p => (p - origin).Length) + 80;

        // pixel for pixel: the picture is whole pixels, which can be a hair more than the window
        ImageBrush Picture() => new(newLook) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, newLook.Width, newLook.Height) };
        var field = new WriteableBitmap(cols, rows, 96, 96, PixelFormats.Pbgra32, null);
        var cells = new byte[cols * rows * 4];
        var gooMask = new ImageBrush(field)
        {
            Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, cols * FieldCell, rows * FieldCell)
        };
        RenderOptions.SetBitmapScalingMode(gooMask, BitmapScalingMode.Linear);
        var dot = new EllipseGeometry(new Point(Pitch / 2, Pitch / 2), DotFrom, DotFrom);
        var dotMask = new DrawingBrush(new GeometryDrawing(Brushes.Black, null, dot))
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            Viewbox = new Rect(0, 0, Pitch, Pitch), ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(0, 0, Pitch, Pitch), ViewportUnits = BrushMappingMode.Absolute
        };
        var dotted = new Border { OpacityMask = dotMask, Child = new System.Windows.Shapes.Rectangle { Fill = Picture(), OpacityMask = gooMask } };

        // the solid core: a circle with an 18 px blur, its rim drawn as a fade of nine steps
        var coreFade = new RadialGradientBrush { MappingMode = BrushMappingMode.Absolute, Center = origin, GradientOrigin = origin, RadiusX = 1, RadiusY = 1 };
        var rim = new List<(GradientStop Stop, double Z)>();
        for (int i = -4; i <= 4; i++)
        {
            double z = i * 0.65;
            var stop = new GradientStop(Color.FromArgb(i == -4 ? (byte)255 : i == 4 ? (byte)0 : (byte)(255 * Below(-z)), 0, 0, 0), 0);
            rim.Add((stop, z));
            coreFade.GradientStops.Add(stop);
        }
        var core = new System.Windows.Shapes.Rectangle { Fill = Picture(), OpacityMask = coreFade, Opacity = 0 };

        var host = new Grid { IsHitTestVisible = false };
        host.Children.Add(dotted);
        host.Children.Add(core);
        if (face != null) host.Children.Add(face);
        var veil = new Host(root, host);
        layer.Add(veil);

        // 18 tendrils, evenly spread with a little jitter
        var rnd = new Random();
        var tendrils = Enumerable.Range(0, 18).Select(i => new Tendril(
            i / 18.0 * Math.PI * 2 + (rnd.NextDouble() - 0.5) * 0.35, maxR * (0.25 + rnd.NextDouble() * 0.25),
            rnd.NextDouble() * Math.PI * 2)).ToArray();
        var goo = new float[cols * rows];
        var tmp = new float[cols * rows];

        var clock = new Stopwatch();
        bool done = false;
        int after = 0;
        double worst = 0, last = 0, work = 0, workMax = 0, settle = 0;
        int frames = 0;
        EventHandler? tick = null;

        void Remove()
        {
            CompositionTarget.Rendering -= tick;
            root.SizeChanged -= Resized;
            try { layer.Remove(veil); } catch { }
            Diag.Log($"theme goo: {frames} frames, longest gap {worst:0} ms, work {work / Math.Max(1, frames):0.0} ms avg / {workMax:0.0} max, new page drawn in {settle:0} ms");
            ended();
        }

        // cut short: straight to the end
        void Finish()
        {
            if (done) return;
            done = true;
            Swap();
            Remove();
        }

        // the picture only fits the size it was taken at
        void Resized(object s, SizeChangedEventArgs e) { if (done) Remove(); else Finish(); }

        void Swap()
        {
            try { swap(); } catch (Exception ex) { Diag.Log("theme swap: " + ex.Message); }
        }

        tick = (_, _) =>
        {
            try
            {
                if (done)
                {
                    // swapped; the picture goes once the page beneath has been drawn in its new colours
                    if (after++ == 0) return;
                    if (after < 4) { settle = clock.Elapsed.TotalMilliseconds - last; return; }
                    Remove();
                    return;
                }
                clock.Start(); // at the first frame, so none of it is missed
                double ms = clock.Elapsed.TotalMilliseconds;
                if (frames++ > 0) worst = Math.Max(worst, ms - last);
                last = ms;
                double t = Math.Clamp(ms / SpreadMs, 0, 1);
                double mainR = maxR * Spread(t);
                var fw = Stopwatch.StartNew();
                Field(goo, tmp, cols, rows, origin, mainR, tendrils, t);
                for (int i = 0; i < goo.Length; i++)
                {
                    byte al = (byte)(goo[i] * 255);
                    int j = i * 4;
                    cells[j] = cells[j + 1] = cells[j + 2] = cells[j + 3] = al; // white, premultiplied
                }
                field.WritePixels(new Int32Rect(0, 0, cols, rows), cells, cols * 4, 0);
                dot.RadiusX = dot.RadiusY = DotFrom + (DotTo - DotFrom) * t * t * t;
                double coreR = mainR - CoreInset;
                if (coreR < 1) core.Opacity = 0;
                else
                {
                    double outer = coreR + 2.6 * CoreSoft;
                    coreFade.RadiusX = coreFade.RadiusY = outer;
                    foreach (var (stop, z) in rim) stop.Offset = Math.Max(0, coreR + z * CoreSoft) / outer;
                    // a circle smaller than its blur is faint all over
                    core.Opacity = 1 - Math.Exp(-coreR * coreR / (2 * CoreSoft * CoreSoft));
                }
                face?.At(ms);
                double fms = fw.Elapsed.TotalMilliseconds; work += fms; workMax = Math.Max(workMax, fms);
                if (t >= 1) { done = true; Swap(); }
            }
            catch (Exception ex)
            {
                // never leave the window half-covered: finish the switch instead
                Diag.Log("theme goo stopped: " + ex.Message);
                if (!done) Finish(); else Remove();
            }
        };
        CompositionTarget.Rendering += tick;
        root.SizeChanged += Resized;
        return () => { if (done) Remove(); else Finish(); };
    }

    sealed record Tendril(double Angle, double Length, double Phase);

    /// <summary>One frame of the goo on its grid: rasterise, blur 12 px, sharpen to 0..1.</summary>
    static void Field(float[] a, float[] tmp, int cols, int rows, Point o, double mainR, Tendril[] tendrils, double t)
    {
        Array.Clear(a);
        // the circle, its edge softened over one cell so it grows smoothly rather than cell by cell
        for (int y = 0; y < rows; y++)
        {
            double dy = y * FieldCell + FieldCell / 2 - o.Y, reach = mainR + FieldCell;
            if (Math.Abs(dy) >= reach) continue;
            double half = Math.Sqrt(reach * reach - dy * dy);
            int x0 = Math.Max(0, (int)Math.Floor((o.X - half) / FieldCell)), x1 = Math.Min(cols - 1, (int)Math.Ceiling((o.X + half) / FieldCell));
            for (int x = x0; x <= x1; x++)
            {
                double dx = x * FieldCell + FieldCell / 2 - o.X;
                a[y * cols + x] = (float)Math.Clamp((mainR - Math.Sqrt(dx * dx + dy * dy)) / FieldCell + 0.5, 0, 1);
            }
        }
        // 12 round-ended pieces per tendril, tapering and wriggling more toward the tip; all shoot out fast, then ease
        double ext = 1 - Math.Pow(1 - Sooner(t), 3);
        foreach (var k in tendrils)
        {
            double len = k.Length * ext, ca = Math.Cos(k.Angle), sa = Math.Sin(k.Angle), px = o.X, py = o.Y;
            for (int s = 0; s < 12; s++)
            {
                double f = (s + 1) / 12.0, off = Math.Sin(f * Math.PI * 2.2 + k.Phase + t * 7) * 16 * f, d = len * f;
                double x = o.X + ca * d - sa * off, y = o.Y + sa * d + ca * off;
                Segment(a, cols, rows, px, py, x, y, (34 * (1 - s / 12.0) + 5) / 2);
                px = x; py = y;
            }
        }
        // two box passes of 3 cells ≈ a 12 px gaussian (3 cells)
        BoxBlur(a, tmp, cols, rows, 3);
        BoxBlur(a, tmp, cols, rows, 3);
        for (int i = 0; i < a.Length; i++) a[i] = Math.Clamp(a[i] * 22 - 9, 0, 1); // the goo filter's sharpening
    }

    static void Segment(float[] a, int cols, int rows, double x1, double y1, double x2, double y2, double r)
    {
        int cx0 = Math.Max(0, (int)((Math.Min(x1, x2) - r) / FieldCell) - 1), cx1 = Math.Min(cols - 1, (int)((Math.Max(x1, x2) + r) / FieldCell) + 1);
        int cy0 = Math.Max(0, (int)((Math.Min(y1, y2) - r) / FieldCell) - 1), cy1 = Math.Min(rows - 1, (int)((Math.Max(y1, y2) + r) / FieldCell) + 1);
        double dx = x2 - x1, dy = y2 - y1, ll = dx * dx + dy * dy;
        for (int cy = cy0; cy <= cy1; cy++)
            for (int cx = cx0; cx <= cx1; cx++)
            {
                double px = cx * FieldCell + FieldCell / 2, py = cy * FieldCell + FieldCell / 2;
                double k = ll == 0 ? 0 : Math.Clamp(((px - x1) * dx + (py - y1) * dy) / ll, 0, 1);
                double ex = px - (x1 + k * dx), ey = py - (y1 + k * dy);
                // soft edge over one cell, so thin tendrils still leave something to blur
                float cover = (float)Math.Clamp((r - Math.Sqrt(ex * ex + ey * ey)) / FieldCell + 0.5, 0, 1);
                int i = cy * cols + cx;
                if (cover > a[i]) a[i] = cover;
            }
    }

    static void BoxBlur(float[] a, float[] t, int w, int h, int r)
    {
        float n = 2 * r + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            float s = 0;
            for (int x = -r; x <= r; x++) s += a[row + Math.Clamp(x, 0, w - 1)];
            for (int x = 0; x < w; x++)
            {
                t[row + x] = s / n;
                s += a[row + Math.Min(w - 1, x + r + 1)] - a[row + Math.Max(0, x - r)];
            }
        }
        for (int x = 0; x < w; x++)
        {
            float s = 0;
            for (int y = -r; y <= r; y++) s += t[Math.Clamp(y, 0, h - 1) * w + x];
            for (int y = 0; y < h; y++)
            {
                a[y * w + x] = s / n;
                s += t[Math.Min(h - 1, y + r + 1) * w + x] - t[Math.Max(0, y - r) * w + x];
            }
        }
    }

    /// <summary>Lays one element over the whole window.</summary>
    sealed class Host : Adorner
    {
        readonly UIElement _child;
        public Host(UIElement adorned, UIElement child) : base(adorned)
        {
            _child = child;
            IsHitTestVisible = false;
            AddVisualChild(child);
        }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _child;
        protected override Size MeasureOverride(Size constraint) { _child.Measure(AdornedElement.RenderSize); return AdornedElement.RenderSize; }
        protected override Size ArrangeOverride(Size finalSize) { _child.Arrange(new Rect(AdornedElement.RenderSize)); return finalSize; }
    }
}

/// <summary>
/// The theme button while the switch plays, in its new colours on a solid disc above the goo:
/// it pops, a ring opens around it, and the ring is gone again by the time the theme lands.
/// </summary>
public sealed class SwitchFace : FrameworkElement
{
    public sealed record Look(Color Back, Color Tile, Color Line, Color RingLine, Color Ink, Color Red);

    readonly Point _c;
    readonly double _r, _ring0, _icon;
    readonly bool _dark;
    readonly Look _look;
    double _ms;

    /// <param name="ring">How open the button's ring already is (it's being pointed at).</param>
    public SwitchFace(Point centre, double radius, double icon, double ring, bool dark, Look look)
    {
        (_c, _r, _icon, _ring0, _dark, _look) = (centre, radius, icon, ring, dark, look);
        IsHitTestVisible = false;
    }

    public void At(double ms) { _ms = ms; InvalidateVisual(); }

    const double SettleAt = 0.48 * GooTransition.SpreadMs;

    static double Ring(double ms, double start)
    {
        double open = start + (1 - start) * Curve.RingOpen(ms / 600);
        return ms < SettleAt ? open : 1 - Curve.RingOpen((ms - SettleAt) / 700);
    }

    static double Pop(double ms)
    {
        double p = Math.Clamp(ms / 600, 0, 1);
        return p < 0.35 ? 1 + 0.18 * Curve.Spring(p / 0.35) : 1.18 - 0.18 * Curve.Spring((p - 0.35) / 0.65);
    }

    static Brush Fill(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double ring = Ring(_ms, _ring0), edge = _ms < SettleAt ? Curve.Ease(_ms / 400) : 1 - Curve.Ease((_ms - SettleAt) / 700);
        Color Mix(Color a, Color b, double k) => Color.FromRgb((byte)(a.R + (b.R - a.R) * k), (byte)(a.G + (b.G - a.G) * k), (byte)(a.B + (b.B - a.B) * k));
        double pop = Pop(_ms);
        dc.PushTransform(new ScaleTransform(pop, pop, _c.X, _c.Y));
        if (ring > 0.001) dc.DrawEllipse(Fill(_look.RingLine), null, _c, _r + 9 * ring, _r + 9 * ring);
        dc.DrawEllipse(Fill(_look.Back), null, _c, _r + 8 * ring, _r + 8 * ring);
        var pen = new Pen(Fill(Mix(_look.Line, _look.Ink, edge)), 1);
        pen.Freeze();
        dc.DrawEllipse(Fill(_look.Tile), pen, _c, _r - 0.5, _r - 0.5);
        dc.PushTransform(new TranslateTransform(_c.X - _icon / 2, _c.Y - _icon / 2));
        DotIcon.Draw(dc, _icon, !_dark, _dark, _ms, -1, _look.Ink, _look.Red);
        dc.Pop();
        dc.Pop();
    }
}
