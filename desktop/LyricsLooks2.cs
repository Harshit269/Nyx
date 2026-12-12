using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PhoneBridge;

/// <summary>
/// What Dots and Clock share: the song's cover blurred behind, the edges lit, and the
/// controls at the bottom (they step aside while the song plays). Each puts its own words on top.
/// </summary>
internal abstract class SceneLook : LyricsLook
{
    readonly Image _back = Backdrop(0.6);
    readonly ScaleTransform _backScale = new(1.1, 1.1);
    protected readonly EdgeLight Edge = new();
    readonly Transport _transport;
    readonly Border _bottom;
    protected double Clock;

    protected SceneLook(LyricsView v, double cover = 0.6, byte darken = 0x90) : base(v)
    {
        Background = Brushes.Black;
        _back.Opacity = cover;
        _back.RenderTransform = _backScale;
        Children.Add(_back);
        Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(darken, 0, 0, 0)), IsHitTestVisible = false });
        Children.Add(Vignette(0.9));
        Children.Add(Edge);
        _transport = new Transport(v, 360, compact: true, center: true);
        _bottom = new Border { Child = _transport, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 26), Padding = new Thickness(22, 14, 22, 16), CornerRadius = new CornerRadius(26), BorderThickness = new Thickness(1) };
        _bottom.Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x0C, 0x0C, 0x0C));
        _bottom.SetResourceReference(Border.BorderBrushProperty, "Line");
        SizeChanged += (_, _) => Relayout();
    }

    /// <summary>Adds the look's own content, then the note and the controls above it.</summary>
    protected void Finish(UIElement content)
    {
        Children.Add(content);
        CenterNote(640);
        Children.Add(Note);
        Children.Add(_bottom);
    }

    public override IEnumerable<UIElement> Hideable => new UIElement[] { _bottom };
    public override IEnumerable<UIElement> Controls => new UIElement[] { _bottom };
    public override void Relayout() => Edge.Corner = V.EdgeCorner;
    public override void SongChanged() => _transport.Update();
    public override void CoverChanged() { _back.Source = V.SoftCover; OptionsChanged(); }

    public override void LyricsChanged() => Rethink();

    public override void Tick(double now, double dt)
    {
        Clock += dt;
        FollowCheck();
        _transport.Tick(now);
        Edge.Set(V.Accent, V.Glow, V.Moves && V.Playing ? 0.5 + 0.5 * Math.Sin(Clock * 1.7) : 0.5);
        if (V.Moves) _backScale.ScaleX = _backScale.ScaleY = 1.1 + 0.04 * Math.Sin(Clock * 0.09);
        Step(CanFollow ? now : -1, dt);
    }

    /// <param name="now">Where the song is in ms; below zero when the words can't follow it.</param>
    protected abstract void Step(double now, double dt);

    /// <summary>The line to show: the one being sung, or in a pause the one coming; -1 for none.</summary>
    protected int LineToShow(double now)
    {
        var l = V.Words;
        if (l == null || now < 0) return -1;
        int at = Showing(l, now);
        return at >= 0 ? at : l.At(now) + 1 < l.Lines.Count ? l.At(now) + 1 : -1;
    }

    protected static Typeface Bold => new(Theme.Font("DisplayFont"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
}

// ====================================================================== Dots

/// <summary>The line on an LED panel: each letter made of dots, lit as it's sung; the word being sung glows red.</summary>
internal sealed class DotsLook : SceneLook
{
    readonly DotPanel _panel;

    public DotsLook(LyricsView v) : base(v, cover: 0.35, darken: 0xB0)
    {
        _panel = new DotPanel(v);
        Finish(_panel);
    }

    public override void SongChanged() { base.SongChanged(); _panel.Cursor = V.CanSeek ? System.Windows.Input.Cursors.Hand : null; }
    public override void LyricsChanged() { base.LyricsChanged(); _panel.Reset(); }
    public override void OptionsChanged() => _panel.InvalidateVisual();
    protected override void Step(double now, double dt) => _panel.Step(LineToShow(now), now);
}

internal sealed class DotPanel : FrameworkElement
{
    readonly LyricsView _v;
    int _line = -2;
    double _now = -1;
    Size _for;
    // each word: its lit cells (column, row) and where it sits, in cells
    List<(int Start, List<(int X, int Y)> Cells, Int32Rect Box)> _words = new();
    double _cell = 8;
    int _cols, _rows, _top;
    static readonly Brush Off = Frozen(new SolidColorBrush(Color.FromArgb(0x26, 255, 255, 255)));
    static readonly Brush Dim = Frozen(new SolidColorBrush(Color.FromArgb(0x55, 255, 255, 255)));
    static readonly Brush Lit = Frozen(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));

    static Brush Frozen(Brush b) { b.Freeze(); return b; }

    public DotPanel(LyricsView v) { _v = v; AutomationProperties.SetName(this, "Lyrics"); }

    public void Reset() { _line = -2; _words = new(); InvalidateVisual(); }

    public void Step(int line, double now)
    {
        bool moved = line != _line || RenderSize != _for;
        if (moved) { _line = line; _for = RenderSize; Build(); }
        double was = _now;
        _now = now;
        // redraw only while a word is lighting up
        if (moved || _words.Any(w => now - w.Start is > -80 and < 700) || (was < 0) != (now < 0)) InvalidateVisual();
    }

    void Build()
    {
        _words = new();
        double w = ActualWidth, h = ActualHeight;
        if (w < 100 || h < 100) return;
        _cell = Math.Max(5, w / 190);
        _cols = (int)(w / _cell);
        _rows = (int)(h / _cell);
        var l = _v.Words;
        if (l == null || _line < 0 || _line >= l.Lines.Count) return;
        // letters 15 dots tall; wrap the words into up to three rows, smaller if they still don't fit
        var words = LyricsLook.Timing(l.Lines[_line]);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);
        for (int px = 15; px >= 7; px -= 2)
        {
            var glyphs = words.Select(x => (x.Start, Cells: Raster(x.Text, face, px, dip, out int gw, out int gh), W: gw, H: gh)).ToList();
            int maxW = (int)(_cols * 0.86), gap = Math.Max(3, px / 3), lineH = (int)(px * 1.45);
            var placed = new List<(int Start, List<(int, int)> Cells, Int32Rect Box)>();
            int x = 0, y = 0, rowsUsed = 1;
            var rowStarts = new List<int> { 0 };
            foreach (var g in glyphs)
            {
                if (x > 0 && x + gap + g.W > maxW) { x = 0; y += lineH; rowsUsed++; rowStarts.Add(placed.Count); }
                int gx = x + (x > 0 ? gap : 0);
                placed.Add((g.Start, g.Cells, new Int32Rect(gx, y, g.W, g.H)));
                x = gx + g.W;
            }
            if ((rowsUsed > 3 || placed.Any(p => p.Box.X + p.Box.Width > maxW)) && px > 7) continue;
            // centre each row, and the block
            int blockH = (rowsUsed - 1) * lineH + px + 4;
            _top = Math.Max(1, (int)(_rows * 0.46) - blockH / 2);
            rowStarts.Add(placed.Count);
            for (int r = 0; r + 1 < rowStarts.Count; r++)
            {
                int a = rowStarts[r], b = rowStarts[r + 1];
                if (b <= a) continue;
                int rowW = placed[b - 1].Box.X + placed[b - 1].Box.Width;
                int left = (_cols - rowW) / 2;
                for (int i = a; i < b; i++)
                {
                    var p = placed[i];
                    placed[i] = (p.Start, p.Cells, new Int32Rect(left + p.Box.X, _top + p.Box.Y, p.Box.Width, p.Box.Height));
                }
            }
            _words = placed;
            return;
        }
    }

    /// <summary>Which cells a word's letters cover, drawn small and read back.</summary>
    static List<(int, int)> Raster(string text, Typeface face, int px, double dip, out int w, out int h)
    {
        var f = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, px, Brushes.White, 1);
        w = Math.Max(1, (int)Math.Ceiling(f.WidthIncludingTrailingWhitespace) + 1);
        h = Math.Max(1, (int)Math.Ceiling(f.Height));
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen()) dc.DrawText(f, new Point(0.5, 0));
        var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        var pixels = new byte[w * h * 4];
        b.CopyPixels(pixels, w * 4, 0);
        var cells = new List<(int, int)>();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (pixels[(y * w + x) * 4 + 3] > 110) cells.Add((x, y));
        return cells;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double c = _cell, r = c * 0.36;
        if (_cols <= 0) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // clicks land anywhere
        // the panel: every dot, faintly
        var dot = new DrawingBrush(new GeometryDrawing(Off, null, new EllipseGeometry(new Point(c / 2, c / 2), c * 0.26, c * 0.26)))
        { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, c, c), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, c, c), ViewboxUnits = BrushMappingMode.Absolute };
        dot.Freeze();
        dc.DrawRectangle(dot, null, new Rect(0, 0, _cols * c, _rows * c));
        if (_words.Count == 0) return;
        int current = -1;
        for (int i = 0; i < _words.Count; i++) if (_words[i].Start <= _now) current = i;
        var red = new SolidColorBrush(_v.Accent);
        red.Freeze();
        for (int i = 0; i < _words.Count; i++)
        {
            var (start, cells, box) = _words[i];
            double age = _now < 0 ? -1 : _now - start;
            // each word lights left to right as it's sung
            double lit = age < 0 ? 0 : _v.Moves ? Math.Min(1, age / 260) : 1;
            bool hot = i == current && age < 900;
            foreach (var (x, y) in cells)
            {
                bool on = lit >= 1 || (lit > 0 && x / (double)box.Width < lit);
                var brush = on ? hot ? red : Lit : Dim;
                dc.DrawEllipse(brush, null, new Point((box.X + x) * c + c / 2, (box.Y + y) * c + c / 2), r, r);
            }
        }
    }

    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this);
        foreach (var (start, _, box) in _words)
            if (new Rect(box.X * _cell - 6, box.Y * _cell - 4, box.Width * _cell + 12, box.Height * _cell + 8).Contains(p)) { _v.SeekMs(start); e.Handled = true; return; }
        base.OnMouseLeftButtonUp(e);
    }
}

// ====================================================================== Clock

/// <summary>For music in the background: a big dot clock, the song beneath it, the line drifting in below.</summary>
internal sealed class ClockLook : SceneLook
{
    readonly DotText _time = new() { HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _song = Label(16, "Ink2");
    readonly SungLine _line = new(34, FontWeights.SemiBold, center: true) { MaxWidth = 900 };
    readonly Ellipse _dot = new() { Width = 8, Height = 8, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 26, 0, 0) };
    readonly StackPanel _stack = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 90) };
    int _shown = -3;

    public ClockLook(LyricsView v) : base(v, cover: 0.45, darken: 0xA8)
    {
        _time.SetResourceReference(DotText.ForegroundProperty, "Ink");
        _song.HorizontalAlignment = HorizontalAlignment.Center;
        _song.Margin = new Thickness(0, 30, 0, 0);
        _line.Margin = new Thickness(0, 46, 0, 0);
        _line.Picked = ms => V.SeekMs(ms);
        _stack.Children.Add(_time);
        _stack.Children.Add(_song);
        _stack.Children.Add(_line);
        _stack.Children.Add(_dot);
        Finish(_stack);
    }

    public override void Relayout()
    {
        base.Relayout();
        _time.Dot = Math.Clamp(ActualHeight / (V.IsCard ? 64 : 52), 6, 22);
        _stack.Margin = new Thickness(0, 0, 0, V.IsCard ? 0 : 90); // room for the controls, which the card keeps below
    }

    public override void SongChanged()
    {
        base.SongChanged();
        _song.Text = V.Title.Length == 0 ? "" : V.Artist.Length > 0 ? V.Title + "  ·  " + V.Artist : V.Title;
        _line.Cursor = V.CanSeek ? System.Windows.Input.Cursors.Hand : null;
    }

    public override void OptionsChanged() => _dot.Fill = new SolidColorBrush(V.Accent);
    public override void LyricsChanged() { base.LyricsChanged(); _shown = -3; _line.Set(null); }

    protected override void Step(double now, double dt)
    {
        var t = DateTime.Now;
        bool h24 = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
        string hm = t.ToString(h24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
        if (_time.Text != hm) _time.Text = hm;
        if (_dot.Fill == null) OptionsChanged();
        _dot.Opacity = V.Moves && V.Playing ? 0.4 + 0.6 * (0.5 + 0.5 * Math.Sin(Clock * 2.4)) : 0.8;
        int show = LineToShow(now);
        var l = V.Words;
        if (show != _shown)
        {
            _shown = show;
            _line.Set(l != null && show >= 0 ? l.Lines[show] : null);
            if (V.Moves) _line.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(700)));
        }
        _line.Show(now);
    }
}
