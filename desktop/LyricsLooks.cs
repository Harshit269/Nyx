using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>
/// The lyrics' full-window looks besides the plain list: Stage (the line being sung, word by
/// word, big, with depth), Glow (the cover lit up in the middle, the screen's edges in its
/// colours) and Orbit (the cover as a spinning disc in a ring that moves with the sound, the
/// line as a poster). Each draws itself from the <see cref="LyricsView"/> it sits in, which keeps
/// the song, the time and the controls. They're always dark, like a stage.
/// </summary>
internal abstract class LyricsLook : Grid
{
    protected readonly LyricsView V;
    /// <summary>Messages ("Looking for the lyrics…") in the look's own place.</summary>
    protected readonly StackPanel Note;
    readonly TextBlock _noteText;
    readonly Button _noteAction;
    Action? _noteDo;

    protected LyricsLook(LyricsView v)
    {
        V = v;
        ClipToBounds = true;
        Note = new StackPanel { Visibility = Visibility.Collapsed };
        _noteText = new TextBlock { FontSize = 22, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(_noteText, AutomationLiveSetting.Polite);
        _noteText.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _noteText.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        Note.Children.Add(_noteText);
        _noteAction = new Button { Style = Theme.StyleOf("Btn"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 16, 0, 0) };
        _noteAction.Click += (_, _) => _noteDo?.Invoke();
        Note.Children.Add(_noteAction);
    }

    /// <summary>The space it has changed (the card's song column came or went).</summary>
    public virtual void Relayout() { }

    /// <summary>Shown or not (switched to, or the lyrics opened or closed).</summary>
    public virtual void Shown(bool on) { }
    public virtual void SongChanged() { }
    public virtual void CoverChanged() { }
    public virtual void LyricsChanged() { }
    public virtual void OptionsChanged() { }
    /// <param name="now">Where the song is, in ms (below zero: unknown).</param>
    /// <param name="dt">Seconds since the last frame.</param>
    public abstract void Tick(double now, double dt);
    /// <summary>What fades away when the mouse rests.</summary>
    public virtual IEnumerable<UIElement> Hideable => Array.Empty<UIElement>();
    /// <summary>The look's own controls and small print: in the small card they'd shrink to a speck, so the card shows its own at a normal size instead.</summary>
    public virtual IEnumerable<UIElement> Controls => Array.Empty<UIElement>();

    /// <summary>Empty to hide. <paramref name="action"/> adds a button.</summary>
    public void Say(string text, string? action = null, Action? doIt = null)
    {
        _noteText.Text = text;
        _noteDo = doIt;
        _noteAction.Content = action;
        _noteAction.Visibility = action != null ? Visibility.Visible : Visibility.Collapsed;
        Note.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Words to sing along to need their times; plain text belongs in the list.</summary>
    protected bool CanFollow => V.Words is { Timed: true } && V.Position >= 0;

    bool? _could;

    /// <summary>Each frame: whether the words can follow the song may change (the phone starts or stops saying where it is).</summary>
    protected void FollowCheck()
    {
        if (V.Words == null) { _could = null; return; }
        bool can = CanFollow;
        if (can == _could) return;
        _could = can;
        if (can) Say(""); else SayCantFollow();
        FollowChanged(can);
    }

    /// <summary>New words: whether they can follow is worked out again on the next frame.</summary>
    protected void Rethink() => _could = null;

    protected virtual void FollowChanged(bool can) { }

    /// <summary>Why the words can't follow the song, with the list a click away.</summary>
    protected void SayCantFollow() => Say(V.Words is { Timed: true }
        ? "Your phone doesn't say where the song is, so the words can't follow it. Update Nyx on the phone."
        : "These lyrics aren't timed, so they can't follow the song. They're all in the list.", "Show the list", () => V.UseLook(LyricsView.LookKind.List));

    protected void CenterNote(double maxWidth)
    {
        Note.MaxWidth = maxWidth;
        Note.HorizontalAlignment = HorizontalAlignment.Center;
        Note.VerticalAlignment = VerticalAlignment.Center;
        _noteText.TextAlignment = TextAlignment.Center;
        _noteAction.HorizontalAlignment = HorizontalAlignment.Center;
    }

    // ------------------------------------------------------------------ shared bits

    internal static double Ease(double t) { t = Math.Clamp(t, 0, 1); return 1 - Math.Pow(1 - t, 3); }

    /// <summary>The cover, softly, behind everything.</summary>
    protected static Image Backdrop(double opacity) => new()
    {
        Stretch = Stretch.UniformToFill, Opacity = opacity, IsHitTestVisible = false,
        RenderTransformOrigin = new Point(0.5, 0.5), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };

    /// <summary>Dark edges, so the middle reads.</summary>
    protected static Border Vignette(double edge) => new()
    {
        IsHitTestVisible = false,
        Background = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb(0, 0, 0, 0), 0), new(Color.FromArgb((byte)(edge * 160), 0, 0, 0), 0.65), new(Color.FromArgb((byte)(edge * 255), 0, 0, 0), 1.05)
        }) { RadiusX = 0.75, RadiusY = 0.8 }
    };

    internal static TextBlock Label(double size, string ink, bool bold = false)
    {
        var t = new TextBlock { FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, ink);
        if (bold) t.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        return t;
    }

    /// <summary>The word being sung lights up as it goes; returns the line's words with when each starts.</summary>
    internal static List<(string Text, int Start)> Timing(Lyrics.Line line)
    {
        var got = new List<(string, int)>();
        if (line.Words.Count > 0)
        {
            foreach (var w in line.Words)
                if (w.Text.Trim().Length > 0) got.Add((w.Text.Trim(), w.Start));
            if (got.Count > 0) return got;
        }
        // only the line is timed: spread its words over most of it, the way it's usually sung
        var parts = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        double span = Math.Clamp(line.End - line.Start, 600, 9000) * 0.72;
        for (int i = 0; i < parts.Length; i++) got.Add((parts[i], line.Start + (int)(span * i / Math.Max(1, parts.Length))));
        return got;
    }

    /// <summary>
    /// The words to lay out, with any too wide for the box even at the smallest size (a line with no
    /// spaces, as Chinese, Japanese or Thai are written) cut into pieces that fit, letter by letter.
    /// </summary>
    internal static List<(string Text, int Start)> Fitting(List<(string Text, int Start)> words, Func<string, double> widthAtSmallest, double max)
    {
        var got = new List<(string, int)>();
        foreach (var (text, start) in words)
        {
            if (widthAtSmallest(text) <= max) { got.Add((text, start)); continue; }
            var piece = new StringBuilder();
            var e = StringInfo.GetTextElementEnumerator(text);
            while (e.MoveNext())
            {
                string el = e.GetTextElement();
                if (piece.Length > 0 && widthAtSmallest(piece + el) > max) { got.Add((piece.ToString(), start)); piece.Clear(); }
                piece.Append(el);
            }
            if (piece.Length > 0) got.Add((piece.ToString(), start));
        }
        return got;
    }

    /// <summary>The line to show at <paramref name="now"/>: the one being sung, or -1 in a long gap (or before the first).</summary>
    internal static int Showing(Lyrics l, double now)
    {
        int at = l.At(now);
        if (at < 0) return -1;
        var line = l.Lines[at];
        bool soon = at + 1 < l.Lines.Count && l.Lines[at + 1].Start - now < 2200;
        return now < line.End + 900 || soon ? at : -1;
    }
}

/// <summary>Play, previous, next and where the song is; for the looks.</summary>
internal sealed class Transport : StackPanel
{
    readonly LyricsView _v;
    readonly Button _prev, _play, _next;
    readonly LineIcon _icon;
    readonly LyricsView.DotBar _bar = new();
    readonly TextBlock _a, _b;
    readonly FrameworkElement _times;

    /// <param name="slim">One row: the buttons, then where the song is beside them (the small card's bar).</param>
    public Transport(LyricsView v, double width, bool compact, bool center, bool slim = false)
    {
        _v = v;
        Width = width;
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        _bar.Picked += f => v.SeekTo(f);
        var times = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 2, 0, 0) };
        _a = Small(); _b = Small();
        DockPanel.SetDock(_b, Dock.Right);
        times.Children.Add(_a);
        times.Children.Add(_b);
        _times = times;
        var where = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        where.Children.Add(_bar);
        where.Children.Add(times);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left, Margin = new Thickness(0, slim ? 0 : compact ? 8 : 12, 0, 0) };
        if (!slim) Children.Add(where);
        double s = slim ? 32 : compact ? 38 : 46, big = slim ? 40 : compact ? 48 : 58;
        _prev = LyricsView.IconButton("M19 20 9 12l10-8v16z M5 19V5", "Previous", s, compact ? 14 : 16, "Btn");
        _play = LyricsView.IconButton("M6 4l14 8-14 8z", "Play", big, compact ? 17 : 20, "BtnInk");
        _next = LyricsView.IconButton("M5 4l10 8-10 8V4z M19 5v14", "Next", s, compact ? 14 : 16, "Btn");
        _play.Margin = new Thickness(slim ? 6 : compact ? 10 : 14, 0, slim ? 6 : compact ? 10 : 14, 0);
        _icon = (LineIcon)_play.Content;
        _prev.Click += (_, _) => v.Do("prev");
        _play.Click += (_, _) => v.Do("play_pause");
        _next.Click += (_, _) => v.Do("next");
        row.Children.Add(_prev);
        row.Children.Add(_play);
        row.Children.Add(_next);
        if (slim)
        {
            Orientation = Orientation.Horizontal;
            row.VerticalAlignment = VerticalAlignment.Center;
            Children.Add(row);
            where.Width = Math.Max(80, width - 3 * s - 40);
            where.Margin = new Thickness(14, 0, 0, 0);
            Children.Add(where);
        }
        else Children.Add(row);
    }

    static TextBlock Small()
    {
        var t = new TextBlock { FontSize = 12 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    public void Update()
    {
        _prev.IsEnabled = _v.CanPrev; _next.IsEnabled = _v.CanNext; _play.IsEnabled = _v.CanPause;
        bool on = _v.Playing;
        _icon.Data = Geometry.Parse(on ? "M7 4h3v16H7z M14 4h3v16h-3z" : "M6 4l14 8-14 8z");
        _play.ToolTip = on ? "Pause" : "Play";
        AutomationProperties.SetName(_play, on ? "Pause" : "Play");
        _bar.IsEnabled = _v.CanSeek;
        _bar.Visibility = _times.Visibility = _v.Length > 0 && _v.Position >= 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public void Tick(double now)
    {
        if (now < 0 || _v.Length <= 0) return;
        _bar.Set(now / _v.Length);
        string a = LyricsView.Clock(now), b = "-" + LyricsView.Clock(_v.Length - now);
        if (_a.Text != a) _a.Text = a;
        if (_b.Text != b) _b.Text = b;
    }
}

/// <summary>The screen's edges lit in the cover's colours, like light spilling from it.</summary>
internal sealed class EdgeLight : FrameworkElement
{
    Color _c = Colors.White;
    double _level = -1;
    /// <summary>The corners' roundness (the small card has round ones).</summary>
    public double Corner = 10;

    public EdgeLight() { IsHitTestVisible = false; }

    /// <param name="strength">How strong you set it, 0 to 1.</param>
    /// <param name="breath">Where it is in its slow swell, 0 to 1.</param>
    public void Set(Color c, double strength, double breath)
    {
        double level = Math.Clamp(strength, 0, 1) * (0.78 + 0.22 * Math.Clamp(breath, 0, 1));
        if (c == _c && Math.Abs(level - _level) < 0.004) return;
        _c = c; _level = level;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, k = Math.Max(0, _level);
        if (w < 40 || h < 40 || k < 0.005) return;
        double band = Math.Clamp(Math.Min(w, h) * 0.08, 24, 100) * (0.45 + 0.8 * k);
        byte a = (byte)(210 * k);
        var on = Color.FromArgb(a, _c.R, _c.G, _c.B);
        var off = Color.FromArgb(0, _c.R, _c.G, _c.B);
        LinearGradientBrush G(Point from, Point to) => new(new GradientStopCollection { new(on, 0), new(Color.FromArgb((byte)(a * 0.22), _c.R, _c.G, _c.B), 0.3), new(off, 1) }, from, to);
        // four soft bands, fading inward
        dc.DrawRectangle(G(new Point(0, 0), new Point(0, 1)), null, new Rect(0, 0, w, band));
        dc.DrawRectangle(G(new Point(0, 1), new Point(0, 0)), null, new Rect(0, h - band, w, band));
        dc.DrawRectangle(G(new Point(0, 0), new Point(1, 0)), null, new Rect(0, 0, band, h));
        dc.DrawRectangle(G(new Point(1, 0), new Point(0, 0)), null, new Rect(w - band, 0, band, h));
        // and a fine rim
        var rim = new Pen(new SolidColorBrush(Color.FromArgb((byte)(230 * k), (byte)Math.Min(255, _c.R + 30), (byte)Math.Min(255, _c.G + 30), (byte)Math.Min(255, _c.B + 30))), 1.5);
        dc.DrawRoundedRectangle(null, rim, new Rect(0.75, 0.75, w - 1.5, h - 1.5), Corner, Corner);
    }
}

// ====================================================================== Stage

/// <summary>
/// The song a word at a time, in the middle of a dark screen: the word being sung, big and warm,
/// with a little depth; the word just sung, small above it; the next one, small below on a tag in
/// the cover's colour. As the song goes they roll upward. The time sits quietly at the top.
/// </summary>
internal sealed class StageLook : LyricsLook
{
    readonly Image _back = Backdrop(0.62);
    readonly EdgeLight _edge = new();
    readonly StageWords _words;
    readonly DotText _time = new() { Dot = 2.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
    readonly Transport _transport;
    readonly Border _bottom;
    readonly ScaleTransform _backScale = new(1.1, 1.1);
    double _clock;

    public StageLook(LyricsView v) : base(v)
    {
        Background = Brushes.Black;
        _back.RenderTransform = _backScale;
        Children.Add(_back);
        // the song's cover, blurred, behind the words (as in Glow and Orbit), darkened so they stand out
        Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x80, 0, 0, 0)), IsHitTestVisible = false });
        Children.Add(Vignette(0.9));
        Children.Add(_edge);
        _time.SetResourceReference(DotText.ForegroundProperty, "Ink2");
        Children.Add(_time);
        _words = new StageWords(v);
        Children.Add(_words);
        CenterNote(640);
        Children.Add(Note);
        _transport = new Transport(v, 360, compact: true, center: true);
        _bottom = new Border { Child = _transport, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 26), Padding = new Thickness(22, 14, 22, 16), CornerRadius = new CornerRadius(26) };
        _bottom.Background = new SolidColorBrush(Color.FromArgb(0xB8, 0x0C, 0x0C, 0x0C));
        _bottom.SetResourceReference(Border.BorderBrushProperty, "Line");
        _bottom.BorderThickness = new Thickness(1);
        Children.Add(_bottom);
        SizeChanged += (_, _) => Relayout();
    }

    public override void Relayout()
    {
        _time.Margin = new Thickness(0, Math.Max(36, ActualHeight * 0.13), 0, 0);
        _edge.Corner = V.EdgeCorner;
    }

    public override IEnumerable<UIElement> Hideable => new UIElement[] { _bottom };
    public override IEnumerable<UIElement> Controls => new UIElement[] { _bottom, _time };

    public override void SongChanged() { _transport.Update(); _words.Cursor = V.CanSeek ? System.Windows.Input.Cursors.Hand : null; }

    public override void CoverChanged() { _back.Source = V.SoftCover; OptionsChanged(); }

    public override void OptionsChanged()
    {
        _edge.Visibility = V.EdgeLightOn ? Visibility.Visible : Visibility.Collapsed;
        _words.Accent = V.Accent; // only the colour: the words stay where they are
        _words.InvalidateVisual();
    }

    public override void LyricsChanged()
    {
        _words.Reset();
        Rethink();
    }

    public override void Tick(double now, double dt)
    {
        _clock += dt;
        FollowCheck();
        _transport.Tick(now);
        var t = DateTime.Now;
        bool h24 = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
        string hm = t.ToString(h24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
        if (_time.Text != hm) _time.Text = hm;
        _edge.Set(V.Accent, V.Glow, V.Moves && V.Playing ? 0.5 + 0.5 * Math.Sin(_clock * 1.7) : 0.5);
        if (V.Moves) _backScale.ScaleX = _backScale.ScaleY = 1.1 + 0.04 * Math.Sin(_clock * 0.09);
        _words.Tick(CanFollow ? now : -1, dt);
    }
}

/// <summary>Stage's words: every word of the song in one row of time, three of them on screen.</summary>
internal sealed class StageWords : FrameworkElement
{
    readonly LyricsView _v;
    public Color Accent = Colors.White;

    sealed class Word
    {
        public string Text = "";
        public int Start, Line;
        public Geometry? Shape; // made when first shown, at the big size
        public Size Box;
    }

    Lyrics? _for;
    List<Word> _all = new();
    double _at = -1.5, _songNow = -1, _clock, _quiet = 1, _shapedAt = -1, _bigSeen = -1, _bigAt;
    bool _gap = true;
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Brush Dark = Frozen(new SolidColorBrush(Color.FromRgb(0x12, 0x0E, 0x08)));

    static Brush Frozen(Brush b) { b.Freeze(); return b; }

    // where each word on screen was drawn, to play from it when clicked
    readonly List<(Rect At, int Start)> _hits = new();

    public StageWords(LyricsView v)
    {
        _v = v;
        AutomationProperties.SetName(this, "Lyrics");
    }

    /// <summary>The start of the word drawn at <paramref name="p"/>, if any.</summary>
    internal int? StartAt(Point p)
    {
        foreach (var (at, start) in _hits)
            if (at.Contains(p)) return start;
        return null;
    }

    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        if (StartAt(e.GetPosition(this)) is int start) { _v.SeekMs(start); e.Handled = true; return; }
        base.OnMouseLeftButtonUp(e);
    }

    public void Reset() { _for = null; _all = new(); _at = -1.5; InvalidateVisual(); }

    // (in the card there's no clock above or controls below: the words take more of the height)
    double Big => Math.Clamp(Math.Min(ActualHeight * (_v.IsCard ? 0.27 : 0.17), ActualWidth * 0.13), 40, 160);

    /// <summary>All the song's words in order; any too wide for the screen, cut letter by letter into pieces that fit.</summary>
    void Gather(Lyrics l)
    {
        _for = l;
        _all = new();
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip, small = 40, max = Math.Max(200, ActualWidth * 0.82);
        for (int i = 0; i < l.Lines.Count; i++)
            foreach (var (text, start) in LyricsLook.Fitting(LyricsLook.Timing(l.Lines[i]),
                t => new FormattedText(t, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, small, Brushes.White, dip).WidthIncludingTrailingWhitespace * Big / small, max))
                _all.Add(new Word { Text = text, Start = start, Line = i });
    }

    public void Tick(double now, double dt)
    {
        _clock += dt;
        _songNow = now;
        var l = _v.Words;
        // new words, or a new size once the window stops changing: shape the words again
        if (Math.Abs(Big - _bigSeen) > 0.5) { _bigSeen = Big; _bigAt = _clock; }
        bool resized = ActualHeight > 0 && Math.Abs(Big - _shapedAt) > 0.5 && _clock - _bigAt > 0.15;
        if (l != _for || resized)
        {
            double was = _at;
            if (l != null && l.Timed) Gather(l); else { _for = l; _all = new(); }
            _shapedAt = Big;
            _at = resized ? was : -1.5;
        }
        if (_all.Count == 0 || now < 0) { _quiet = 1; InvalidateVisual(); return; }
        // the word being sung: the last that has started
        int lo = 0, hi = _all.Count;
        while (lo < hi) { int mid = (lo + hi) / 2; if (_all[mid].Start <= now) lo = mid + 1; else hi = mid; }
        int k = lo - 1;
        // a long break (or before the first word): the words step back and three dots breathe
        _gap = LyricsLook.Showing(l!, now) < 0;
        double want = k;
        if (_gap && k + 1 < _all.Count) want = k + 0.5; // halfway: the last word leaving, the next waiting
        bool moves = _v.Moves;
        double before = _at;
        _at = moves && Math.Abs(want - _at) < 6 ? _at + (want - _at) * (1 - Math.Exp(-dt * 11)) : want;
        double q = _quiet;
        _quiet += ((_gap ? 1 : 0) - _quiet) * (moves ? 1 - Math.Exp(-dt * 6) : 1);
        if (Math.Abs(_at - before) > 0.0005 || Math.Abs(_quiet - q) > 0.002 || (_gap && _v.Playing))
        {
            AutomationProperties.SetName(this, k >= 0 ? _all[k].Text : "");
            InvalidateVisual();
        }
    }

    // where a word sits, by how far it is from the one being sung (-1 above, 0 in the middle, +1 below)
    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    static (double Y, double Scale, double Alpha) Slot(double d, double big)
    {
        // y in units of the big size from the middle
        double y, s, a;
        if (d <= -1) { double t = Math.Min(1, -d - 1); y = Lerp(-0.86, -1.3, t); s = Lerp(0.36, 0.3, t); a = Lerp(0.82, 0, t); }
        else if (d <= 0) { double t = d + 1; y = Lerp(-0.86, 0, t); s = Lerp(0.36, 1, t); a = Lerp(0.82, 1, t); }
        else if (d <= 1) { y = Lerp(0, 0.8, d); s = Lerp(1, 0.34, d); a = 1; }
        else { double t = Math.Min(1, d - 1); y = Lerp(0.8, 1.2, t); s = Lerp(0.34, 0.3, t); a = Lerp(1, 0, t); }
        return (y * big, s, a);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight, big = Big;
        _hits.Clear();
        if (w < 80 || h < 80) return;
        var mid = new Point(w / 2, h * 0.52);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        int first = Math.Max(0, (int)Math.Floor(_at) - 2), last = Math.Min(_all.Count - 1, (int)Math.Ceiling(_at) + 2);
        double show = 1 - _quiet * 0.85;
        for (int i = first; i <= last; i++)
        {
            var word = _all[i];
            double d = i - _at;
            var (y, scale, alpha) = Slot(d, big);
            alpha *= show;
            if (alpha < 0.02) continue;
            if (word.Shape == null)
            {
                var f = new FormattedText(word.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Face, big, Brushes.White, dip);
                var g = f.BuildGeometry(new Point(0, 0));
                g.Freeze();
                word.Shape = g;
                word.Box = new Size(f.WidthIncludingTrailingWhitespace, f.Height);
            }
            // a word too wide shrinks to fit
            scale *= Math.Min(1, w * 0.84 / Math.Max(1, word.Box.Width));
            var c = new Point(mid.X, mid.Y + y);
            // the whole word can be clicked (not only its letters)
            var hit = new Rect(c.X - word.Box.Width * scale / 2 - 6, c.Y - word.Box.Height * scale / 2, word.Box.Width * scale + 12, word.Box.Height * scale);
            dc.DrawRectangle(Brushes.Transparent, null, hit);
            _hits.Add((hit, word.Start));
            double centre = Math.Max(0, 1 - Math.Abs(d));   // how much it's the word being sung
            double tag = Math.Clamp(1 - Math.Abs(d - 1) * 2.2, 0, 1); // how much it's the next one, on its tag (gone well before it grows)
            if (tag > 0.02)
            {
                // the tag: a slightly tilted label in the cover's colour, dark letters on it
                double tw = word.Box.Width * scale + big * 0.16, th = word.Box.Height * scale * 0.86;
                var rect = new Rect(c.X - tw / 2, c.Y - th / 2, tw, th);
                dc.PushTransform(new RotateTransform(-2.5, c.X, c.Y));
                dc.PushOpacity(alpha * tag);
                dc.DrawRoundedRectangle(new SolidColorBrush(Accent), null, rect, th * 0.16, th * 0.16);
                Put(dc, word, c, scale, Dark);
                dc.Pop(); dc.Pop();
                if (tag > 0.98) continue;
            }
            dc.PushOpacity(alpha * (1 - tag));
            if (centre > 0.02)
            {
                // a little depth under the word being sung, in the cover's colour
                for (int k = 4; k >= 1; k--)
                {
                    var b = new SolidColorBrush(Color.FromArgb((byte)(255 * centre * (0.5 - 0.09 * k)), Accent.R, Accent.G, Accent.B));
                    b.Freeze();
                    Put(dc, word, c + new Vector(0, big * 0.016 * k * centre), scale, b);
                }
            }
            var face = new LinearGradientBrush(Color.FromRgb(0xFA, 0xF7, 0xF0), StageLook_Mix(Accent, Colors.White, 0.35 + 0.65 * (1 - centre)), 90);
            face.Freeze();
            Put(dc, word, c, scale, face);
            dc.Pop();
        }
        if (_quiet > 0.05 && _v.Playing) Breathing(dc, mid, big);
    }

    static Color StageLook_Mix(Color a, Color b, double t) => Mix(a, b, t);

    static void Put(DrawingContext dc, Word word, Point center, double scale, Brush brush)
    {
        var m = new Matrix(scale, 0, 0, scale, center.X - word.Box.Width / 2 * scale, center.Y - word.Box.Height / 2 * scale);
        var t = new MatrixTransform(m);
        t.Freeze();
        dc.PushTransform(t);
        dc.DrawGeometry(brush, null, word.Shape);
        dc.Pop();
    }

    void Breathing(DrawingContext dc, Point mid, double big)
    {
        double r = Math.Clamp(big * 0.06, 4, 9);
        for (int i = 0; i < 3; i++)
        {
            double b = _v.Moves ? 0.25 + 0.55 * (0.5 + 0.5 * Math.Sin(_clock * 3 - i * 0.8)) : 0.5;
            dc.PushOpacity(b * _quiet);
            dc.DrawEllipse(i == 1 ? new SolidColorBrush(Accent) : Brushes.White, null, new Point(mid.X + (i - 1) * r * 3.4, mid.Y), r, r);
            dc.Pop();
        }
    }

    internal static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}

// ====================================================================== Glow

/// <summary>The cover in the middle with its light around it, the screen washed and edged in its colours, the line under it.</summary>
internal sealed class GlowLook : LyricsLook
{
    readonly Image _back = Backdrop(0.62);
    readonly EdgeLight _edge = new();
    readonly Border _cover, _noCover, _halo;
    readonly Grid _art;
    readonly TextBlock _title, _artist, _next;
    readonly SungLine _line;
    readonly Transport _transport;
    readonly StackPanel _middle;
    double _clock;
    int _shown = -3, _nextAt = -1;
    readonly Grid _grid = new() { Margin = new Thickness(40, 34, 96, 26) };
    public override IEnumerable<UIElement> Controls => new UIElement[] { _transport };

    public GlowLook(LyricsView v) : base(v)
    {
        Background = Brushes.Black;
        Children.Add(_back);
        Children.Add(Vignette(0.92));
        Children.Add(new Border { IsHitTestVisible = false, Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xCC, 0, 0, 0), 90) { StartPoint = new Point(0, 0.55), EndPoint = new Point(0, 1) } });
        Children.Add(_edge);

        var grid = _grid;
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Children.Add(grid);

        _middle = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        _art = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        // the cover's own light, spilling round it
        _halo = new Border { CornerRadius = new CornerRadius(60), Opacity = 0.85, IsHitTestVisible = false, Effect = new BlurEffect { Radius = 60, RenderingBias = RenderingBias.Performance }, RenderTransformOrigin = new Point(0.5, 0.5) };
        _art.Children.Add(_halo);
        _noCover = new Border { CornerRadius = new CornerRadius(24), BorderThickness = new Thickness(1) };
        _noCover.SetResourceReference(Border.BackgroundProperty, "Tile2");
        _noCover.SetResourceReference(Border.BorderBrushProperty, "Line");
        _noCover.Child = new LineIcon { Data = Theme.Geo("IconMusic"), Width = 56, Height = 56, Opacity = 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        _art.Children.Add(_noCover);
        _cover = new Border { CornerRadius = new CornerRadius(24) };
        RenderOptions.SetBitmapScalingMode(_cover, BitmapScalingMode.HighQuality);
        _art.Children.Add(_cover);
        _middle.Children.Add(_art);
        _title = Label(26, "Ink", bold: true);
        _title.HorizontalAlignment = HorizontalAlignment.Center;
        _title.Margin = new Thickness(0, 26, 0, 0);
        _middle.Children.Add(_title);
        _artist = Label(15, "Ink2");
        _artist.HorizontalAlignment = HorizontalAlignment.Center;
        _artist.Margin = new Thickness(0, 4, 0, 0);
        _middle.Children.Add(_artist);
        _line = new SungLine(28, FontWeights.SemiBold, center: true) { Margin = new Thickness(0, 26, 0, 0), MaxWidth = 820, Picked = ms => V.SeekMs(ms) };
        _middle.Children.Add(_line);
        _next = Label(16, "Ink3");
        _next.HorizontalAlignment = HorizontalAlignment.Center;
        _next.TextAlignment = TextAlignment.Center;
        _next.TextWrapping = TextWrapping.Wrap;
        _next.TextTrimming = TextTrimming.None;
        _next.MaxWidth = 720;
        _next.MaxHeight = 46;
        _next.Margin = new Thickness(0, 8, 0, 0);
        _next.MouseLeftButtonUp += (_, e) => { if (_nextAt >= 0) { V.SeekMs(_nextAt); e.Handled = true; } };
        _middle.Children.Add(_next);
        CenterNote(620);
        Note.Margin = new Thickness(0, 26, 0, 0);
        _middle.Children.Add(Note);
        grid.Children.Add(_middle);

        _transport = new Transport(v, 420, compact: false, center: true);
        SetRow(_transport, 1);
        grid.Children.Add(_transport);
        SizeChanged += (_, _) => Relayout();
    }

    public override void Relayout()
    {
        double h = ActualHeight, w = ActualWidth;
        if (h <= 0) return;
        _edge.Corner = V.EdgeCorner;
        // the cover takes what the words and controls leave
        // (in the card its controls are the card's own: the cover gets that room)
        double s = Math.Clamp(Math.Min(h - (V.IsCard ? 250 : 400), w * 0.36), 80, 380);
        _art.Width = _art.Height = s;
        _halo.Margin = new Thickness(-s * 0.12);
        bool roomy = h > 560;
        _next.Visibility = roomy ? Visibility.Visible : Visibility.Collapsed;
        _line.MaxWidth = Math.Max(200, Math.Min(820, w - 200));
    }

    public override void SongChanged()
    {
        _title.Text = V.Title.Length > 0 ? V.Title : "Nothing playing";
        _artist.Text = V.Artist;
        _transport.Update();
        _line.Cursor = _next.Cursor = V.CanSeek ? System.Windows.Input.Cursors.Hand : null;
    }

    public override void CoverChanged()
    {
        var img = V.CoverImage;
        _cover.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        _noCover.Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;
        _back.Source = V.SoftCover;
        _halo.Background = V.SoftCover == null ? null : new ImageBrush(V.SoftCover) { Stretch = Stretch.UniformToFill };
        OptionsChanged();
    }

    public override void OptionsChanged()
    {
        _edge.Visibility = V.EdgeLightOn ? Visibility.Visible : Visibility.Collapsed;
        if (V.SoftCover == null) _halo.Background = new SolidColorBrush(Color.FromArgb(0x55, V.Accent.R, V.Accent.G, V.Accent.B));
        if (!V.Moves) { _backScale.ScaleX = _backScale.ScaleY = 1.14; _backMove.X = _backMove.Y = 0; }
    }

    public override void LyricsChanged()
    {
        _shown = -3;
        _line.Set(null);
        _next.Text = "";
        _line.Visibility = Visibility.Visible;
        Rethink();
    }

    protected override void FollowChanged(bool can)
    {
        _shown = -3;
        _line.Set(null);
        _next.Text = "";
        // can't follow: the song alone, with the list a click away
        _line.Visibility = can ? Visibility.Visible : Visibility.Collapsed;
    }

    readonly ScaleTransform _backScale = new(1.14, 1.14);
    readonly TranslateTransform _backMove = new();

    public override void Tick(double now, double dt)
    {
        _clock += dt;
        FollowCheck();
        _transport.Tick(now);
        // the screen's edges breathe; the backdrop drifts very slowly (the cover's light holds still: it's blurred, and costly to redraw)
        double beat = V.Playing ? 0.5 + 0.5 * Math.Sin(_clock * 1.6) : 0.3;
        _edge.Set(V.Accent, V.Glow, V.Moves ? beat : 0.5);
        if (_back.RenderTransform is not TransformGroup)
        {
            var g = new TransformGroup();
            g.Children.Add(_backScale);
            g.Children.Add(_backMove);
            _back.RenderTransform = g;
        }
        if (V.Moves)
        {
            _backScale.ScaleX = _backScale.ScaleY = 1.14 + 0.05 * Math.Sin(_clock * 0.07);
            _backMove.X = ActualWidth * 0.025 * Math.Sin(_clock * 0.05);
            _backMove.Y = ActualHeight * 0.02 * Math.Cos(_clock * 0.043);
        }
        var l = V.Words;
        if (l == null || !CanFollow) return;
        int at = Showing(l, now);
        if (at != _shown)
        {
            _shown = at;
            _line.Set(at >= 0 ? l.Lines[at] : null);
            int n = at >= 0 ? at + 1 : l.At(now) + 1;
            _next.Text = n >= 0 && n < l.Lines.Count ? l.Lines[n].Text : "";
            _nextAt = n >= 0 && n < l.Lines.Count ? l.Lines[n].Start : -1;
            if (V.Moves) _line.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(260)));
        }
        _line.Show(now);
    }
}

// ====================================================================== Orbit

/// <summary>The cover as a spinning disc inside a ring of bars that moves with the sound, the line as a poster beside it.</summary>
internal sealed class OrbitLook : LyricsLook
{
    readonly Image _back = Backdrop(0.6);
    readonly OrbitDisc _disc;
    readonly OrbitLines _lines;
    readonly DotText _time;
    readonly TextBlock _ampm, _date, _title, _artist;
    readonly StackPanel _clockBox, _songBox;
    public override IEnumerable<UIElement> Controls => new UIElement[] { _clockBox, _songBox };
    readonly Transport _transport;
    IDisposable? _listening;
    double _clock;

    public OrbitLook(LyricsView v) : base(v)
    {
        Background = Brushes.Black;
        Children.Add(_back);
        // the cover, blurred, behind everything (as in Glow), darkened so the words read
        _back.RenderTransform = new ScaleTransform(1.12, 1.12);
        Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)), IsHitTestVisible = false });
        Children.Add(Vignette(0.85));
        _disc = new OrbitDisc(v);
        Children.Add(_disc);
        _lines = new OrbitLines(v) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Children.Add(_lines);
        Note.HorizontalAlignment = HorizontalAlignment.Left;
        Note.VerticalAlignment = VerticalAlignment.Center;
        Children.Add(Note);

        // top right: the time, in dots
        _clockBox = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 34, 104, 0) };
        var t = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        _time = new DotText { Dot = 3.4 };
        _ampm = Label(12, "Ink2");
        _ampm.VerticalAlignment = VerticalAlignment.Bottom;
        _ampm.Margin = new Thickness(6, 0, 0, 0);
        t.Children.Add(_time);
        t.Children.Add(_ampm);
        _clockBox.Children.Add(t);
        _date = Label(12, "Ink2");
        _date.HorizontalAlignment = HorizontalAlignment.Right;
        _date.Margin = new Thickness(0, 8, 0, 0);
        _clockBox.Children.Add(_date);
        Children.Add(_clockBox);

        // bottom left: the song and its controls
        _songBox = new StackPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(44, 0, 0, 30), Width = 300 };
        _songBox.Children.Add(new DotText { Text = "NOW PLAYING", Dot = 1.6, Margin = new Thickness(0, 0, 0, 10) }.Also(d => d.SetResourceReference(DotText.ForegroundProperty, "Ink3")));
        _title = Label(18, "Ink", bold: true);
        _artist = Label(13, "Ink2");
        _artist.Margin = new Thickness(0, 2, 0, 10);
        _songBox.Children.Add(_title);
        _songBox.Children.Add(_artist);
        _transport = new Transport(v, 300, compact: true, center: false);
        _songBox.Children.Add(_transport);
        Children.Add(_songBox);
        SizeChanged += (_, _) => Relayout();
    }

    public override void Relayout()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0) return;
        bool wide = w >= 900;
        _disc.Center = wide ? new Point(w * 0.7, h * 0.46) : new Point(w / 2, h * 0.28);
        _disc.Radius = wide ? Math.Min(h * 0.18, w * 0.11) : Math.Min(h * 0.12, w * 0.18);
        // the words take the left, or the middle under the disc
        // level with the disc, clear of the song's panel at the bottom
        double bh = V.IsCard ? h * 0.8 : Math.Max(120, Math.Min(h * 0.46, 2 * (h - 290 - _disc.Center.Y) + h * 0.1));
        var box = wide ? new Rect(w * 0.06, Math.Max(h * 0.1, _disc.Center.Y - bh / 2), Math.Max(200, _disc.Center.X - _disc.Radius * 1.8 - w * 0.06 - 24), bh)
                       : new Rect(w * 0.08, _disc.Center.Y + _disc.Radius * 1.7, w * 0.84, Math.Max(80, h - (_disc.Center.Y + _disc.Radius * 1.7) - 220));
        _lines.Margin = new Thickness(box.X, box.Y, 0, 0);
        _lines.Height = Math.Max(0, box.Height);
        _lines.Fit(box.Width, box.Height);
        Note.Margin = new Thickness(box.X, box.Y, 0, 0);
        Note.VerticalAlignment = VerticalAlignment.Top;
        Note.MaxWidth = box.Width;
        _songBox.Width = Math.Max(0, Math.Min(300, w - 88));
        _clockBox.Visibility = h > 420 && w > 600 && !V.IsCard ? Visibility.Visible : Visibility.Collapsed;
    }

    public override void Shown(bool on)
    {
        if (on && _listening == null) _listening = SoundBands.Watch();
        if (!on) { _listening?.Dispose(); _listening = null; }
    }

    public override void SongChanged()
    {
        _title.Text = V.Title.Length > 0 ? V.Title : "Nothing playing";
        _artist.Text = V.Artist;
        _transport.Update();
    }

    public override void CoverChanged() { _back.Source = V.SoftCover; _disc.Cover(V.CoverImage); OptionsChanged(); }
    public override void OptionsChanged() { _disc.Accent = V.Accent; _disc.InvalidateVisual(); }

    public override void LyricsChanged()
    {
        _lines.Reset();
        Rethink();
    }

    public override void Tick(double now, double dt)
    {
        _clock += dt;
        FollowCheck();
        _transport.Tick(now);
        var t = DateTime.Now;
        bool h24 = CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
        string hm = t.ToString(h24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
        if (_time.Text != hm)
        {
            _time.Text = hm;
            _ampm.Text = h24 ? "" : t.ToString("tt", CultureInfo.CurrentCulture);
            _date.Text = t.ToString("dddd d MMMM", CultureInfo.CurrentCulture);
        }
        _disc.Tick(CanFollow ? now : -1, dt);
        _lines.Tick(CanFollow ? now : -1);
    }
}

/// <summary>The disc and its ring of bars.</summary>
internal sealed class OrbitDisc : FrameworkElement
{
    const int Bars = 180;
    readonly LyricsView _v;
    readonly float[] _bands = new float[SoundBands.Count];
    readonly double[] _shown = new double[Bars];
    ImageBrush? _cover;
    double _angle, _clock, _pulse, _lastWordAt = double.NaN, _pensThick;
    Size _drawnFor;
    Pen[] _pens = Array.Empty<Pen>();
    static readonly Pen Rim = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)), 1.5));

    static Pen Frozen(Pen p) { p.Freeze(); return p; }
    public Point Center;
    public double Radius = 120;
    public Color Accent = Colors.White;

    public OrbitDisc(LyricsView v) { _v = v; IsHitTestVisible = false; }

    public void Cover(BitmapSource? img)
    {
        _cover = img == null ? null : new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        _cover?.Freeze();
        InvalidateVisual();
    }

    public void Tick(double now, double dt)
    {
        _clock += dt;
        bool moves = _v.Moves, playing = _v.Playing;
        if (moves && playing) _angle = (_angle + dt * 360 / 24) % 360; // a slow record: once round every 24 s
        bool live = SoundBands.Live && playing;
        if (live) SoundBands.Read(_bands);
        else
        {
            // no sound here (it plays on the phone's own speaker): the ring breathes, and kicks as each word is sung
            var l = _v.Words;
            if (l is { Timed: true } && now >= 0)
            {
                int at = l.At(now);
                if (at >= 0)
                {
                    double last = double.NaN;
                    foreach (var (_, start) in LyricsLook.Timing(l.Lines[at])) if (start <= now) last = start;
                    if (!double.IsNaN(last) && last != _lastWordAt) { _lastWordAt = last; if (now - last < 300) _pulse = 1; }
                }
            }
            _pulse *= Math.Exp(-dt * 5);
        }
        bool settled = true;
        for (int i = 0; i < Bars; i++)
        {
            // low notes at the bottom, high at the top, the same on both sides
            int half = i < Bars / 2 ? i : Bars - 1 - i;
            double want;
            if (live) want = _bands[Math.Min(SoundBands.Count - 1, half * SoundBands.Count / (Bars / 2))];
            else
            {
                // slow, uneven waves round the ring, so it never looks like a cog
                double n = 0.5 + 0.5 * Math.Sin(_clock * 1.1 + half * 0.31) * Math.Cos(_clock * 0.63 - half * 0.17);
                double m = 0.5 + 0.5 * Math.Sin(_clock * 2.3 + half * 0.9);
                want = playing ? 0.04 + 0.2 * n * n + 0.06 * m + _pulse * (0.25 + 0.4 * n) * (1 - half / (double)Bars) : 0.03;
            }
            if (!moves) want = Math.Min(want, 0.25);
            double step = (want - _shown[i]) * (want > _shown[i] ? 0.55 : 0.18);
            _shown[i] += step;
            settled &= Math.Abs(step) < 0.001;
        }
        if (!settled || (moves && playing) || _drawnFor != RenderSize) { _drawnFor = RenderSize; InvalidateVisual(); }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double r = Radius;
        if (r < 10) return;
        var c = Center;
        double thick = Math.Clamp(r * 0.012, 1.1, 2.6);
        double level = 0;
        foreach (var v in _shown) level += v;
        level /= Bars;
        // light round the disc: white close in, the cover's colour further out, both swelling with the sound
        var glow = new RadialGradientBrush(new GradientStopCollection
        {
            new(Color.FromArgb((byte)(90 + 120 * level), 255, 255, 255), 0.5), new(Color.FromArgb((byte)(30 + 60 * level), Accent.R, Accent.G, Accent.B), 0.68), new(Color.FromArgb(0, Accent.R, Accent.G, Accent.B), 1)
        });
        glow.Freeze();
        dc.DrawEllipse(glow, null, c, r * 2.05, r * 2.05);
        if (_pens.Length == 0 || _pensThick != thick)
        {
            // sixteen shades of the rays, made once (not a new pen per ray per frame)
            _pensThick = thick;
            _pens = new Pen[16];
            for (int b = 0; b < 16; b++)
            {
                var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(70 + 160 * b / 15), 255, 255, 255)), thick) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                _pens[b] = pen;
            }
        }
        // the burst: fine rays of uneven length, like light splashing off the disc
        for (int i = 0; i < Bars; i++)
        {
            double a = Math.PI / 2 + i * 2 * Math.PI / Bars;
            double len = r * (0.04 + _shown[i] * 0.75) * Jag[i];
            var d = new Vector(Math.Cos(a), Math.Sin(a));
            dc.DrawLine(_pens[(int)Math.Round(Math.Min(1, _shown[i] * 1.5 * Jag[i]) * 15)], c + d * r * 0.98, c + d * (r * 0.98 + len));
        }
        // the disc: the cover, turning, with a fine bright edge
        dc.PushTransform(new RotateTransform(_angle, c.X, c.Y));
        if (_cover != null) dc.DrawEllipse(_cover, null, c, r, r);
        else
        {
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0x19, 0x19, 0x19)), null, c, r, r);
            dc.DrawEllipse(new SolidColorBrush(Accent), null, c + new Vector(0, -r * 0.7), r * 0.05, r * 0.05);
        }
        dc.Pop();
        dc.DrawEllipse(null, Rim, c, r, r);
    }

    // each ray's own reach, fixed, so the burst is jagged but doesn't flicker
    static readonly double[] Jag = Enumerable.Range(0, Bars).Select(i => 0.45 + 0.55 * Math.Abs(Math.Sin(i * 12.9898) * 43758.5453 % 1)).ToArray();
}

/// <summary>
/// Orbit's words: only the line being sung, in a tight block of bold capitals, each word lighting
/// up as it's sung. A new line rises into place.
/// </summary>
internal sealed class OrbitLines : Grid
{
    readonly LyricsView _v;
    readonly SungLine _line = new(42, FontWeights.Bold, center: true) { Leading = 1.08, VerticalAlignment = VerticalAlignment.Center };
    readonly TranslateTransform _slide = new();
    int _shown = -3;

    public OrbitLines(LyricsView v)
    {
        _v = v;
        _line.Picked = ms => _v.SeekMs(ms);
        _line.RenderTransform = _slide;
        Children.Add(_line);
    }

    public void Reset() { _shown = -3; _line.Set(null); }

    /// <summary>How big the words may be, from the room they have.</summary>
    public void Fit(double width, double height, bool compact = false)
    {
        Width = Math.Max(0, width);
        // a narrow block, so lines stack like a poster
        _line.MaxWidth = Math.Max(60, Math.Min(width, 520));
        _size = compact ? 28 : 50 * Math.Clamp(height / 400, 0.7, 1.2);
        Shrink();
    }

    double _size = 50;

    /// <summary>A long line gets smaller until it fits the room, instead of being cut off.</summary>
    void Shrink()
    {
        _line.Size = _size;
        if (double.IsNaN(Height) || Height <= 0) return;
        for (int i = 0; i < 12; i++)
        {
            _line.Measure(new Size(_line.MaxWidth, double.PositiveInfinity));
            if (_line.DesiredSize.Height <= Height * 0.96 || _line.Size < 18) break;
            _line.Size *= 0.9;
        }
    }

    static Lyrics.Line Capitals(Lyrics.Line l)
    {
        var c = CultureInfo.CurrentCulture;
        return new Lyrics.Line(l.Text.ToUpper(c), l.Start, l.End, l.Words.Select(w => new Lyrics.Word(w.Text.ToUpper(c), w.Start)).ToArray());
    }

    public void Tick(double now)
    {
        var l = _v.Words;
        if (l == null || now < 0) { if (_shown != -3) Reset(); return; }
        int at = LyricsLook.Showing(l, now);
        // in a pause (or before the first line) the next line waits, unlit
        int show = at >= 0 ? at : l.At(now) + 1 < l.Lines.Count ? l.At(now) + 1 : -1;
        if (show != _shown)
        {
            _shown = show;
            _line.Set(show >= 0 ? Capitals(l.Lines[show]) : null);
            _line.Cursor = _v.CanSeek ? System.Windows.Input.Cursors.Hand : null;
            Shrink();
            AutomationProperties.SetName(this, show >= 0 ? l.Lines[show].Text : "");
            if (_v.Moves)
            {
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                _slide.BeginAnimation(TranslateTransform.YProperty, new System.Windows.Media.Animation.DoubleAnimation(28, 0, TimeSpan.FromMilliseconds(420)) { EasingFunction = ease });
                _line.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
            }
        }
        _line.Show(now);
    }
}

/// <summary>One line, centred or not, its words lighting up as they're sung.</summary>
internal sealed class SungLine : FrameworkElement
{
    double _size;
    readonly FontWeight _weight;
    readonly bool _center;
    Lyrics.Line? _line;
    List<(string Text, int Start)> _words = new();
    int[] _from = Array.Empty<int>();
    FormattedText? _text;
    double _now = -1;

    /// <summary>A word was clicked: play from its start (ms). Clicking between words plays from the line's start.</summary>
    public Action<int>? Picked;

    public SungLine(double size, FontWeight weight, bool center)
    {
        _size = size; _weight = weight; _center = center;
        HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left;
    }

    /// <summary>The start of the word at <paramref name="p"/>; between words, the line's start; no line, null.</summary>
    internal int? StartAt(Point p)
    {
        if (_line == null || _text == null) return null;
        for (int i = 0; i < _words.Count; i++)
        {
            int end = i + 1 < _from.Length ? _from[i + 1] : _line.Text.Length;
            var g = _text.BuildHighlightGeometry(default, _from[i], Math.Max(1, end - _from[i]));
            if (g != null && g.Bounds.Contains(p)) return _words[i].Start;
        }
        return _line.Start;
    }

    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        if (Picked == null || StartAt(e.GetPosition(this)) is not int start) { base.OnMouseLeftButtonUp(e); return; }
        Picked(start);
        e.Handled = true;
    }

    public void Set(Lyrics.Line? line)
    {
        _line = line;
        _words = line == null ? new() : LyricsLook.Timing(line);
        // where each word begins in the line's text
        _from = new int[_words.Count];
        if (line != null)
        {
            int at = 0;
            for (int i = 0; i < _words.Count; i++)
            {
                int k = line.Text.IndexOf(_words[i].Text, at, StringComparison.Ordinal);
                _from[i] = k >= 0 ? k : at;
                at = Math.Min(line.Text.Length, _from[i] + _words[i].Text.Length);
            }
        }
        _now = -1;
        AutomationProperties.SetName(this, line?.Text ?? "");
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Line spacing, as a share of the size.</summary>
    public double Leading { get; set; } = 1.28;

    public double Size
    {
        get => _size;
        set { if (Math.Abs(_size - value) < 0.1) return; _size = value; InvalidateMeasure(); InvalidateVisual(); }
    }

    public void Show(double ms)
    {
        if (ms == _now) return;
        _now = ms;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available)
    {
        if (_line == null || _line.Text.Length == 0) { _text = null; return new Size(0, _size * 1.3); }
        double w = double.IsInfinity(available.Width) ? 900 : available.Width;
        if (!double.IsInfinity(MaxWidth)) w = Math.Min(w, MaxWidth);
        _text = new FormattedText(_line.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(Theme.Font("DisplayFont"), FontStyles.Normal, _weight, FontStretches.Normal), _size,
            TryFindResource("Ink") as Brush ?? Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        { MaxTextWidth = Math.Max(60, w), TextAlignment = _center ? TextAlignment.Center : TextAlignment.Left, LineHeight = _size * Leading };
        return new Size(_center ? w : Math.Min(w, _text.WidthIncludingTrailingWhitespace + 1), _text.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_text == null) return;
        if (Picked != null) dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // the whole line can be clicked
        var origin = new Point(0, 0);
        if (_center) _text.MaxTextWidth = Math.Max(60, ActualWidth);
        if (_words.Count == 0 || _now < 0) { dc.PushOpacity(0.4); dc.DrawText(_text, origin); dc.Pop(); return; }
        dc.PushOpacity(0.36);
        dc.DrawText(_text, origin);
        dc.Pop();
        int w = _from.Length - 1;
        while (w >= 0 && _words[w].Start > _now) w--;
        if (w < 0) return;
        int end = w + 1 < _from.Length ? _from[w + 1] : _line!.Text.Length;
        if (_from[w] > 0 && _text.BuildHighlightGeometry(origin, 0, _from[w]) is { } sung) Lit(dc, sung, origin);
        if (end <= _from[w]) return;
        var part = _text.BuildHighlightGeometry(origin, _from[w], end - _from[w]);
        if (part == null || part.Bounds.IsEmpty) return;
        int stop = w + 1 < _words.Count ? _words[w + 1].Start : _line!.End;
        double done = Math.Clamp((_now - _words[w].Start) / Math.Max(60, Math.Min(stop - _words[w].Start, 1400)), 0, 1);
        if (done >= 1) { Lit(dc, part, origin); return; }
        var r = part.Bounds;
        double edge = Math.Max(10, r.Width * 0.35), x = r.Left - edge + (r.Width + edge) * done;
        dc.PushOpacityMask(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(x, 0), new Point(x + edge, 0)) { MappingMode = BrushMappingMode.Absolute });
        Lit(dc, part, origin);
        dc.Pop();
    }

    void Lit(DrawingContext dc, Geometry where, Point origin)
    {
        dc.PushClip(where);
        dc.DrawText(_text!, origin);
        dc.Pop();
    }
}

internal static class LookExtensions
{
    public static T Also<T>(this T t, Action<T> a) { a(t); return t; }
}

/// <summary>A strip of every colour: click or drag along it to pick one.</summary>
internal sealed class HueStrip : FrameworkElement
{
    public event Action<Color>? Picked;
    double _hue = 220;
    bool _dragging;

    public HueStrip()
    {
        Cursor = System.Windows.Input.Cursors.Hand;
        Focusable = true;
        AutomationProperties.SetName(this, "Pick a colour");
    }

    /// <summary>A bright, glowing colour for a hue (0 to 360).</summary>
    internal static Color FromHue(double hue)
    {
        double h = (hue % 360 + 360) % 360 / 60, s = 0.78, v = 1, c = v * s, x = c * (1 - Math.Abs(h % 2 - 1)), m = v - c;
        var (r, g, b) = (int)h switch { 0 => (c, x, 0.0), 1 => (x, c, 0.0), 2 => (0.0, c, x), 3 => (0.0, x, c), 4 => (x, 0.0, c), _ => (c, 0.0, x) };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public void Show(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        if (max - min < 0.02) return; // a grey has no hue: leave the marker where it was
        double h = max == r ? (g - b) / (max - min) : max == g ? 2 + (b - r) / (max - min) : 4 + (r - g) / (max - min);
        _hue = (h * 60 + 360) % 360;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 10) return;
        var stops = new GradientStopCollection();
        for (int i = 0; i <= 12; i++) stops.Add(new GradientStop(FromHue(i * 30), i / 12.0));
        dc.DrawRoundedRectangle(new LinearGradientBrush(stops, 0), null, new Rect(0, h * 0.2, w, h * 0.6), h * 0.3, h * 0.3);
        double x = Math.Clamp(_hue / 360 * w, h / 2, w - h / 2);
        dc.DrawEllipse(new SolidColorBrush(FromHue(_hue)), new Pen(Brushes.White, 2.5), new Point(x, h / 2), h / 2 - 1.5, h / 2 - 1.5);
    }

    void At(double x)
    {
        _hue = Math.Clamp(x / Math.Max(1, ActualWidth), 0, 0.999) * 360;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonDown(System.Windows.Input.MouseButtonEventArgs e) { _dragging = true; CaptureMouse(); At(e.GetPosition(this).X); e.Handled = true; }
    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs e) { if (_dragging) At(e.GetPosition(this).X); }

    protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        Picked?.Invoke(FromHue(_hue));
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        // arrows move along the strip, for the keyboard
        int step = e.Key switch { System.Windows.Input.Key.Left => -10, System.Windows.Input.Key.Right => 10, _ => 0 };
        if (step == 0) { base.OnKeyDown(e); return; }
        _hue = (_hue + step + 360) % 360;
        InvalidateVisual();
        Picked?.Invoke(FromHue(_hue));
        e.Handled = true;
    }
}

/// <summary>
/// The small card's controls: a little circle in the corner (play or pause, ringed by how far the
/// song has got) that opens into previous, next and the song's dots when the mouse comes near,
/// and closes again when it leaves. Click the circle itself to play or pause.
/// </summary>
internal sealed class CardControls : Border
{
    // the circle, plus 4 of padding and 1 of border on each side: the whole of it shows
    const double Knob = 44, Open = 420, Closed = Knob + 2 * 4 + 2 * 1;
    readonly LyricsView _v;
    readonly KnobFace _face = new();
    readonly Button _knob, _prev, _next;
    readonly StackPanel _more;
    readonly LyricsView.DotBar _bar = new();
    readonly TextBlock _a, _b;
    bool _opened;

    public CardControls(LyricsView v)
    {
        _v = v;
        Width = Closed;
        Height = Closed;
        CornerRadius = new CornerRadius(Closed / 2);
        Padding = new Thickness(4);
        BorderThickness = new Thickness(1);
        Background = new SolidColorBrush(Color.FromArgb(0xD8, 0x0C, 0x0C, 0x0C));
        SetResourceReference(BorderBrushProperty, "Line");
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Bottom;
        ClipToBounds = true;

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _knob = new Button { Style = Theme.StyleOf("BtnInk"), Width = Knob, Height = Knob, Padding = new Thickness(0), Tag = (Knob / 2).ToString(CultureInfo.InvariantCulture), Content = _face, ToolTip = "Play or pause" };
        AutomationProperties.SetName(_knob, "Play or pause");
        _knob.Click += (_, _) => v.Do("play_pause");
        row.Children.Add(_knob);
        _more = new StackPanel { Orientation = Orientation.Horizontal, Opacity = 0, Margin = new Thickness(8, 0, 0, 0) };
        _prev = LyricsView.IconButton("M19 20 9 12l10-8v16z M5 19V5", "Previous", 34, 13, "Btn");
        _next = LyricsView.IconButton("M5 4l10 8-10 8V4z M19 5v14", "Next", 34, 13, "Btn");
        _next.Margin = new Thickness(6, 0, 0, 0);
        _prev.Click += (_, _) => v.Do("prev");
        _next.Click += (_, _) => v.Do("next");
        _prev.VerticalAlignment = _next.VerticalAlignment = VerticalAlignment.Center;
        _more.Children.Add(_prev);
        _more.Children.Add(_next);
        var where = new StackPanel { Width = Open - Knob - 8 - 34 * 2 - 6 - 40, Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _bar.Picked += f => v.SeekTo(f);
        where.Children.Add(_bar);
        var times = new DockPanel { LastChildFill = false };
        _a = Small(); _b = Small();
        DockPanel.SetDock(_b, Dock.Right);
        times.Children.Add(_a);
        times.Children.Add(_b);
        where.Children.Add(times);
        _more.Children.Add(where);
        row.Children.Add(_more);
        Child = row;

        // open when the mouse comes near (or the keyboard reaches it); close a moment after it leaves
        MouseEnter += (_, _) => Show(true);
        MouseLeave += (_, _) => { if (!IsKeyboardFocusWithin) Show(false); };
        IsKeyboardFocusWithinChanged += (_, _) => { if (IsKeyboardFocusWithin) Show(true); else if (!IsMouseOver) Show(false); };
    }

    static TextBlock Small()
    {
        var t = new TextBlock { FontSize = 11.5 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    void Show(bool open)
    {
        if (open == _opened) return;
        _opened = open;
        double to = open ? Open : Closed;
        if (Theme.Motion)
        {
            var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
            BeginAnimation(WidthProperty, new System.Windows.Media.Animation.DoubleAnimation(to, TimeSpan.FromMilliseconds(open ? 260 : 220)) { EasingFunction = ease, BeginTime = open ? TimeSpan.Zero : TimeSpan.FromMilliseconds(450) });
            _more.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(open ? 1 : 0, TimeSpan.FromMilliseconds(open ? 220 : 140)) { BeginTime = open ? TimeSpan.FromMilliseconds(80) : TimeSpan.FromMilliseconds(400) });
        }
        else
        {
            BeginAnimation(WidthProperty, null);
            _more.BeginAnimation(OpacityProperty, null);
            Width = to;
            _more.Opacity = open ? 1 : 0;
        }
    }

    public void Update()
    {
        _knob.IsEnabled = _v.CanPause;
        _prev.IsEnabled = _v.CanPrev;
        _next.IsEnabled = _v.CanNext;
        _face.Playing = _v.Playing;
        _bar.IsEnabled = _v.CanSeek;
        string name = _v.Playing ? "Pause" : "Play";
        _knob.ToolTip = name;
        AutomationProperties.SetName(_knob, name);
    }

    public void Tick(double now)
    {
        double f = now >= 0 && _v.Length > 0 ? Math.Clamp(now / _v.Length, 0, 1) : -1;
        _face.Progress = f;
        if (f < 0) return;
        _bar.Set(f);
        string a = LyricsView.Clock(now), b = "-" + LyricsView.Clock(_v.Length - now);
        if (_a.Text != a) _a.Text = a;
        if (_b.Text != b) _b.Text = b;
    }

    /// <summary>Play or pause, ringed in red by how far the song has got.</summary>
    sealed class KnobFace : FrameworkElement
    {
        bool _playing;
        double _progress = -1;

        public KnobFace() { Width = Height = Knob; IsHitTestVisible = false; }

        public bool Playing { set { if (_playing != value) { _playing = value; InvalidateVisual(); } } }

        public double Progress
        {
            set { if (Math.Abs(_progress - value) > 0.002) { _progress = value; InvalidateVisual(); } }
        }

        protected override void OnRender(DrawingContext dc)
        {
            var c = new Point(Knob / 2, Knob / 2);
            var ink = TryFindResource("OnInk") as Brush ?? Brushes.Black;
            // the glyph
            var g = Geometry.Parse(_playing ? "M17.5 15h3v14h-3z M23.5 15h3v14h-3z" : "M18 14.5l11 7.5-11 7.5z");
            dc.DrawGeometry(ink, null, g);
            if (_progress < 0) return;
            // the ring: a faint full circle, and the part played in red
            double r = Knob / 2 - 2.5;
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)), 2.5), c, r, r);
            if (_progress <= 0.001) return;
            var red = TryFindResource("Red") as Brush ?? Brushes.Red;
            var pen = new Pen(red, 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            if (_progress >= 0.999) { dc.DrawEllipse(null, pen, c, r, r); return; }
            double a = _progress * 2 * Math.PI;
            var end = new Point(c.X + r * Math.Sin(a), c.Y - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = new Point(c.X, c.Y - r), IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, _progress > 0.5, SweepDirection.Clockwise, true));
            dc.DrawGeometry(null, pen, new PathGeometry(new[] { fig }));
        }
    }
}
