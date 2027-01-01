using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace PhoneBridge;

/// <summary>
/// Text drawn as a 5x7 dot matrix. When the text changes the dots light up in a
/// quick diagonal sweep. Lit dots use Foreground, unlit dots the theme's DotOff.
/// </summary>
public class DotText : FrameworkElement
{
    static readonly Dictionary<char, string[]> Glyphs = BuildGlyphs();

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(DotText),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure, (d, _) => ((DotText)d).Sweep()));

    public static readonly DependencyProperty DotProperty = DependencyProperty.Register(
        nameof(Dot), typeof(double), typeof(DotText),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(
        nameof(Foreground), typeof(Brush), typeof(DotText),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OffProperty = DependencyProperty.Register(
        nameof(Off), typeof(Brush), typeof(DotText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowOffProperty = DependencyProperty.Register(
        nameof(ShowOff), typeof(bool), typeof(DotText),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RevealProperty = DependencyProperty.Register(
        nameof(Reveal), typeof(double), typeof(DotText),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Dot diameter in DIPs; the gap is half a dot.</summary>
    public double Dot { get => (double)GetValue(DotProperty); set => SetValue(DotProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public Brush? Off { get => (Brush?)GetValue(OffProperty); set => SetValue(OffProperty, value); }
    /// <summary>Draw the unlit dots of each cell too, like a real LED panel.</summary>
    public bool ShowOff { get => (bool)GetValue(ShowOffProperty); set => SetValue(ShowOffProperty, value); }
    public double Reveal { get => (double)GetValue(RevealProperty); set => SetValue(RevealProperty, value); }

    public DotText()
    {
        SnapsToDevicePixels = true;
        SetResourceReference(ForegroundProperty, "Ink");
        SetResourceReference(OffProperty, "DotOff");
    }

    double Pitch => Dot * 1.5;

    string Upper => (Text ?? "").ToUpperInvariant();

    static int CellWidth(char c) => c == ' ' ? 3 : (c == ':' || c == '.') ? 2 : 5;

    protected override Size MeasureOverride(Size available)
    {
        string t = Upper;
        int cols = 0;
        for (int i = 0; i < t.Length; i++) cols += CellWidth(t[i]) + (i < t.Length - 1 ? 1 : 0);
        return new Size(Math.Max(0, cols * Pitch - (Pitch - Dot)), 7 * Pitch - (Pitch - Dot));
    }

    void Sweep()
    {
        if (!IsLoaded || !Theme.Motion) { Reveal = 1; return; }
        var a = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(520)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        BeginAnimation(RevealProperty, a);
    }

    protected override void OnRender(DrawingContext dc)
    {
        string t = Upper;
        double p = Pitch, r = Dot / 2;
        double total = Math.Max(1, DesiredSize.Width + DesiredSize.Height);
        double x0 = 0;
        foreach (char raw in t)
        {
            char c = Glyphs.ContainsKey(raw) ? raw : ' ';
            int w = CellWidth(c);
            var rows = Glyphs[c];
            for (int y = 0; y < 7; y++)
                for (int x = 0; x < w; x++)
                {
                    int src = w == 2 ? x + 1 : x;  // narrow glyphs take the centre columns
                    bool on = src < rows[y].Length && rows[y][src] == '1';
                    double cx = x0 + x * p + r, cy = y * p + r;
                    bool lit = on && (cx + cy) / total <= Reveal * 1.02;
                    if (lit) dc.DrawEllipse(Foreground, null, new Point(cx, cy), r, r);
                    else if (ShowOff && Off != null) dc.DrawEllipse(Off, null, new Point(cx, cy), r, r);
                }
            x0 += (w + 1) * p;
        }
    }

    static Dictionary<char, string[]> BuildGlyphs()
    {
        string data = @"
A 01110 10001 10001 11111 10001 10001 10001
B 11110 10001 10001 11110 10001 10001 11110
C 01110 10001 10000 10000 10000 10001 01110
D 11110 10001 10001 10001 10001 10001 11110
E 11111 10000 10000 11110 10000 10000 11111
F 11111 10000 10000 11110 10000 10000 10000
G 01110 10001 10000 10111 10001 10001 01111
H 10001 10001 10001 11111 10001 10001 10001
I 01110 00100 00100 00100 00100 00100 01110
J 00111 00010 00010 00010 00010 10010 01100
K 10001 10010 10100 11000 10100 10010 10001
L 10000 10000 10000 10000 10000 10000 11111
M 10001 11011 10101 10101 10001 10001 10001
N 10001 10001 11001 10101 10011 10001 10001
O 01110 10001 10001 10001 10001 10001 01110
P 11110 10001 10001 11110 10000 10000 10000
Q 01110 10001 10001 10001 10101 10010 01101
R 11110 10001 10001 11110 10100 10010 10001
S 01111 10000 10000 01110 00001 00001 11110
T 11111 00100 00100 00100 00100 00100 00100
U 10001 10001 10001 10001 10001 10001 01110
V 10001 10001 10001 10001 10001 01010 00100
W 10001 10001 10001 10101 10101 10101 01010
X 10001 10001 01010 00100 01010 10001 10001
Y 10001 10001 01010 00100 00100 00100 00100
Z 11111 00001 00010 00100 01000 10000 11111
0 01110 10001 10011 10101 11001 10001 01110
1 00100 01100 00100 00100 00100 00100 01110
2 01110 10001 00001 00010 00100 01000 11111
3 11111 00010 00100 00010 00001 10001 01110
4 00010 00110 01010 10010 11111 00010 00010
5 11111 10000 11110 00001 00001 10001 01110
6 00110 01000 10000 11110 10001 10001 01110
7 11111 00001 00010 00100 01000 01000 01000
8 01110 10001 10001 01110 10001 10001 01110
9 01110 10001 10001 01111 00001 00010 01100
: 00000 01100 01100 00000 01100 01100 00000
. 00000 00000 00000 00000 00000 01100 01100
- 00000 00000 00000 11111 00000 00000 00000
+ 00000 00100 00100 11111 00100 00100 00000
% 11000 11001 00010 00100 01000 10011 00011
/ 00001 00001 00010 00100 01000 10000 10000
# 01010 01010 11111 01010 11111 01010 01010";
        var map = new Dictionary<char, string[]> { [' '] = Enumerable.Repeat("000", 7).ToArray() };
        foreach (var line in data.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            map[parts[0][0]] = parts.Skip(1).ToArray();
        }
        return map;
    }
}

/// <summary>
/// The theme button's face, as on the website: a 7x7 dot moon or sun with one red dot each, whose
/// dots ripple out from the middle when it changes. While pointed at, a thin ring opens around the
/// button and the dots breathe in a wave.
/// </summary>
public class DotIcon : FrameworkElement
{
    static readonly string[] Moon = { "..mmm..", ".mmm...", "mmm....", "mmm....", "mmm...r", ".mmm.mm", "..mmmm." };
    static readonly string[] Sun = { "...s...", ".s...s.", "..sss..", "s.srs.s", "..sss..", ".s...s.", "...s..." };
    /// <summary>The whole change, in ms: the outermost dots start last (0.19 s in) and take 0.45 s.</summary>
    const double MorphMs = 650;

    static DependencyProperty Value(string name, double start) => DependencyProperty.Register(name, typeof(double), typeof(DotIcon),
        new FrameworkPropertyMetadata(start, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsMoonProperty = DependencyProperty.Register(
        nameof(IsMoon), typeof(bool), typeof(DotIcon),
        new FrameworkPropertyMetadata(false, (d, e) => ((DotIcon)d).Morph((bool)e.OldValue)));
    public static readonly DependencyProperty ProgressProperty = Value(nameof(Progress), MorphMs);
    public static readonly DependencyProperty RingProperty = Value(nameof(Ring), 0);
    public static readonly DependencyProperty WaveProperty = Value("Wave", -1);

    public bool IsMoon { get => (bool)GetValue(IsMoonProperty); set => SetValue(IsMoonProperty, value); }
    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }
    /// <summary>How far open the ring around the button is, 0 to 1.</summary>
    public double Ring { get => (double)GetValue(RingProperty); set => SetValue(RingProperty, value); }

    bool _from;

    public DotIcon()
    {
        Width = 20; Height = 20;
        IsHitTestVisible = false;
        // listen only while on screen: a static event would otherwise keep closed windows alive
        Loaded += (_, _) => { ThemeManager.Changed -= IconChanged; ThemeManager.Changed += IconChanged; };
        Unloaded += (_, _) => ThemeManager.Changed -= IconChanged;
    }

    // only redraw while on screen; drawing happens on the next frame anyway
    void IconChanged() { if (IsVisible && PresentationSource.FromVisual(this) != null) InvalidateVisual(); }

    /// <summary>The icon as it is, with nothing moving: for a picture, or after one.</summary>
    public void Pose(bool moon)
    {
        IsMoon = moon;
        _from = moon;
        BeginAnimation(ProgressProperty, null);
        Progress = MorphMs;
        BeginAnimation(RingProperty, null);
        Ring = 0;
    }

    /// <summary>The pointer came onto the button, or left it.</summary>
    public void Hover(bool on)
    {
        if (!Theme.Motion)
        {
            BeginAnimation(RingProperty, null);
            Ring = on ? 1 : 0;
            return;
        }
        BeginAnimation(RingProperty, new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(600)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } });
        BeginAnimation(WaveProperty, on ? new DoubleAnimation(0, 1.1, TimeSpan.FromMilliseconds(1100)) { RepeatBehavior = RepeatBehavior.Forever } : null);
    }

    void Morph(bool from)
    {
        _from = from;
        if (!IsLoaded || !Theme.Motion) { Progress = MorphMs; return; }
        BeginAnimation(ProgressProperty, new DoubleAnimation(0, MorphMs, TimeSpan.FromMilliseconds(MorphMs)));
    }

    static Color Of(object? b, Color fallback) => b is SolidColorBrush s ? s.Color : fallback;

    protected override void OnRender(DrawingContext dc)
    {
        double ring = Ring, size = Math.Min(ActualWidth, ActualHeight);
        if (ring > 0.01)
        {
            var pen = new Pen(new SolidColorBrush(Of(TryFindResource("LineStrong"), Colors.Gray)), ring);
            pen.Freeze();
            dc.DrawEllipse(null, pen, new Point(size / 2, size / 2), size + 8.5 * ring, size + 8.5 * ring);
        }
        Draw(dc, size, _from, IsMoon, Progress, (double)GetValue(WaveProperty),
            Of(TryFindResource("Ink"), Colors.Black), Of(TryFindResource("Red"), Colors.Red));
    }

    /// <param name="ms">How long ago it began changing from one to the other.</param>
    /// <param name="wave">Seconds into the breathing wave; below zero is none.</param>
    public static void Draw(DrawingContext dc, double size, bool from, bool to, double ms, double wave, Color ink, Color red)
    {
        double pitch = size / 7, r = pitch * 1.15 / 3;
        string[] a = from ? Moon : Sun, b = to ? Moon : Sun;
        void Dot(double x, double y, double radius, Color c, double opacity)
        {
            if (opacity <= 0.004 || radius <= 0) return;
            var f = new SolidColorBrush(Color.FromArgb((byte)(Math.Min(1, opacity) * 255), c.R, c.G, c.B));
            f.Freeze(); // never a live palette brush: redrawing with those crashed WPF's renderer
            dc.DrawEllipse(f, null, new Point((x + 0.5) * pitch, (y + 0.5) * pitch), radius, radius);
        }
        for (int y = 0; y < 7; y++)
            for (int x = 0; x < 7; x++)
            {
                double dist = Math.Sqrt((x - 3) * (x - 3) + (y - 3) * (y - 3)), late = dist * 0.045;
                double screen = dist <= 3.2 ? 0.12 : 0; // the faint unlit dots, round rather than square
                bool was = a[y][x] != '.', now = b[y][x] != '.';
                double since = ms / 1000 - late;
                double fade = Math.Clamp(since / 0.35, 0, 1), grow = Math.Clamp(since / 0.45, 0, 1);
                fade = Curve.Ease(fade);
                grow = Curve.Spring(grow);
                double lit = was == now ? (now ? 1 : 0) : now ? fade : 1 - fade;
                double scale = was == now ? (now ? 1 : 0.55) : now ? 0.55 + 0.45 * grow : 1 - 0.45 * grow;
                if (wave >= 0)
                {
                    double at = ((wave - late) / 1.1 % 1 + 1) % 1;
                    scale *= 1 - 0.2 * Curve.Ease(at < 0.5 ? at * 2 : 2 - at * 2);
                }
                bool redNow = (now ? b : a)[y][x] == 'r';
                Dot(x, y, r * scale, redNow ? red : ink, screen + (1 - screen) * lit);
            }
    }
}

/// <summary>The website's easing curves (CSS cubic-bezier).</summary>
public static class Curve
{
    public static double Ease(double t) => Bezier(t, .25, .1, .25, 1);
    public static double Spring(double t) => Bezier(t, .34, 1.56, .64, 1);
    public static double RingOpen(double t) => Bezier(t, .45, 0, .25, 1);

    public static double Bezier(double t, double x1, double y1, double x2, double y2)
    {
        if (t <= 0) return 0;
        if (t >= 1) return 1;
        static double At(double u, double p, double q) => 3 * u * (1 - u) * (1 - u) * p + 3 * u * u * (1 - u) * q + u * u * u;
        double lo = 0, hi = 1;
        for (int i = 0; i < 24; i++)
        {
            double mid = (lo + hi) / 2;
            if (At(mid, x1, x2) < t) lo = mid; else hi = mid;
        }
        return At((lo + hi) / 2, y1, y2);
    }
}

/// <summary>
/// Stand-in for the phone's wallpaper when the phone can only share its main colour:
/// a plain fill in that colour.
/// </summary>
public class DotField : FrameworkElement
{
    public static readonly DependencyProperty DotBrushProperty = DependencyProperty.Register(
        nameof(DotBrush), typeof(Brush), typeof(DotField),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? DotBrush { get => (Brush?)GetValue(DotBrushProperty); set => SetValue(DotBrushProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        // no pattern: a plain screen in the wallpaper's colour until the wallpaper itself arrives
        var brush = DotBrush ?? TryFindResource("Tile2") as Brush ?? Brushes.Gray;
        dc.DrawRectangle(brush, null, new Rect(RenderSize));
    }
}

/// <summary>
/// A bar chart made of dots: one column per value, the newest column in red.
/// Columns grow upward in a staggered rise when the values change.
/// </summary>
public class DotBars : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(
        nameof(Values), typeof(int[]), typeof(DotBars),
        new FrameworkPropertyMetadata(Array.Empty<int>(), FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((DotBars)d).Rise()));

    public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(
        nameof(Rows), typeof(int), typeof(DotBars), new FrameworkPropertyMetadata(8, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GrowProperty = DependencyProperty.Register(
        nameof(Grow), typeof(double), typeof(DotBars), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public int[] Values { get => (int[])GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public int Rows { get => (int)GetValue(RowsProperty); set => SetValue(RowsProperty, value); }
    public double Grow { get => (double)GetValue(GrowProperty); set => SetValue(GrowProperty, value); }

    Brush _on = Brushes.Black, _off = Brushes.Gray, _hot = Brushes.Red;

    public DotBars()
    {
        Loaded += (_, _) =>
        {
            Pick(); InvalidateVisual(); Rise();
            ThemeManager.Changed -= Repaint;
            ThemeManager.Changed += Repaint;
        };
        Unloaded += (_, _) => ThemeManager.Changed -= Repaint; // no leaks through the static event
    }

    void Repaint() { Pick(); InvalidateVisual(); }

    void Pick()
    {
        _on = TryFindResource("Ink") as Brush ?? _on;
        _off = TryFindResource("DotOff") as Brush ?? _off;
        _hot = TryFindResource("Red") as Brush ?? _hot;
    }

    void Rise()
    {
        if (!IsLoaded || !Theme.Motion) { Grow = 1; return; }
        BeginAnimation(GrowProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(700))
        {
            EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    protected override void OnRender(DrawingContext dc)
    {
        var v = Values ?? Array.Empty<int>();
        if (v.Length == 0 || ActualWidth <= 0) return;
        int max = Math.Max(1, v.Max());
        double cellW = ActualWidth / v.Length;
        double pitch = Math.Min(cellW, ActualHeight / Rows);
        double r = pitch * 0.32;
        for (int i = 0; i < v.Length; i++)
        {
            // each column starts a little after the one before it
            double local = Math.Clamp(Grow * 1.6 - i * 0.6 / v.Length, 0, 1);
            int lit = v[i] == 0 ? 0 : Math.Max(1, (int)Math.Round(v[i] / (double)max * Rows * local));
            double cx = i * cellW + cellW / 2;
            for (int row = 0; row < Rows; row++)
            {
                double cy = ActualHeight - row * pitch - pitch / 2;
                Brush b = row < lit ? (i == v.Length - 1 ? _hot : _on) : _off;
                dc.DrawEllipse(b, null, new Point(cx, cy), r, r);
            }
        }
    }
}
