using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>The song's lyrics: over the whole window (the blurred page behind), or small, in the Now playing card.</summary>
public sealed class LyricsView : Grid
{
    /// <summary>play_pause, next or prev.</summary>
    public event Action<string>? Command;
    /// <summary>Go to this moment, in milliseconds.</summary>
    public event Action<long>? Seek;
    public event Action? Closed;
    /// <summary>The other size, please.</summary>
    public event Action? Switch;

    public bool IsOpen { get; private set; }

    string _title = "", _artist = "", _album = "", _shown = "\n";
    bool _playing, _canSeek;
    double _pos, _speed = 1;
    long _length = -1;
    readonly Stopwatch _since = Stopwatch.StartNew();
    Lyrics? _lyrics;
    CancellationTokenSource? _asking;
    int _now = -2;
    long _hands; // the wheel moved the lines: leave them alone till then
    double _follow = double.NaN;
    TimeSpan _frame;

    readonly Border _page = new(), _wash = new(), _cover, _noCover;
    readonly TextBlock _titleText, _artistText, _timeNow, _timeLeft, _note;
    readonly Button _prev, _play, _next, _close, _retry;
    readonly LineIcon _playIcon;
    readonly DotBar _bar = new();
    readonly ScrollViewer _scroll;
    readonly StackPanel _lines = new();
    readonly List<LyricLine> _rows = new();
    readonly StackPanel _say;
    readonly bool _small;
    double Middle => _small ? 0.34 : 0.36;

    public LyricsView() : this(false) { }

    public LyricsView(bool small)
    {
        _small = small;
        string ground = small ? "Tile" : "Canvas";
        Visibility = Visibility.Collapsed;
        Focusable = true;
        FocusVisualStyle = null;
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        AutomationProperties.SetName(this, "Lyrics");
        SetResourceReference(BackgroundProperty, ground);

        // behind: the page as it was, blurred, washed with the cover's colours
        Children.Add(_page);
        _wash.Opacity = 0.72;
        Children.Add(_wash);
        var veil = new Border { Opacity = 0.6 };
        veil.SetResourceReference(Border.BackgroundProperty, ground);
        Children.Add(veil);
        Children.Add(new DotVeil { IsHitTestVisible = false });

        var all = new DockPanel { Margin = small ? new Thickness(20, 18, 20, 18) : new Thickness(36, 26, 36, 30) };
        Children.Add(all);

        var top = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(top, Dock.Top);
        var name = new DotText { Text = "LYRICS", Dot = 2.6, VerticalAlignment = VerticalAlignment.Center };
        _close = IconButton("M18 6L6 18 M6 6l12 12", "Close lyrics", small ? 30 : 40, small ? 11 : 14, "BtnIcon");
        var other = IconButton(small ? "M15 3h6v6 M9 21H3v-6 M21 3l-7 7 M3 21l7-7" : "M4 14h6v6 M20 10h-6V4 M14 10l7-7 M3 21l7-7",
            small ? "Lyrics over the whole window" : "Lyrics in the card", small ? 30 : 40, small ? 12 : 15, "BtnIcon");
        other.Click += (_, _) => Switch?.Invoke();
        other.Margin = new Thickness(0, 0, 8, 0);
        _close.Click += (_, _) => Close();
        DockPanel.SetDock(_close, Dock.Right);
        DockPanel.SetDock(other, Dock.Right);
        if (!small)
        {
            top.Children.Add(name);
            top.Children.Add(_close);
            top.Children.Add(other);
            all.Children.Add(top);
        }

        var body = new Grid { Margin = new Thickness(0, small ? 0 : 12, 0, 0) };
        double side = small ? 172 : 300;
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        all.Children.Add(body);

        // the song
        var song = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        double cover = small ? 92 : 300;
        var round = new CornerRadius(small ? 14 : 24);
        var art = new Grid { Width = cover, Height = cover, HorizontalAlignment = HorizontalAlignment.Left };
        _noCover = new Border { CornerRadius = round, BorderThickness = new Thickness(1) };
        _noCover.SetResourceReference(Border.BackgroundProperty, "Tile2");
        _noCover.SetResourceReference(Border.BorderBrushProperty, "Line");
        _noCover.Child = new LineIcon
        {
            Data = Geometry.Parse("M9 18V5l12-2v13 M6 21a3 3 0 1 0 0-6 3 3 0 0 0 0 6z M18 19a3 3 0 1 0 0-6 3 3 0 0 0 0 6z"),
            Width = small ? 26 : 56, Height = small ? 26 : 56, Opacity = 0.45, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        _cover = new Border { CornerRadius = round };
        RenderOptions.SetBitmapScalingMode(_cover, BitmapScalingMode.HighQuality);
        art.Children.Add(_noCover);
        art.Children.Add(_cover);
        song.Children.Add(art);
        _titleText = new TextBlock { FontSize = small ? 18 : 24, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, small ? 12 : 20, 0, 0) };
        _titleText.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        song.Children.Add(_titleText);
        _artistText = new TextBlock { FontSize = small ? 12.5 : 14, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, small ? 2 : 4, 0, 0) };
        _artistText.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        song.Children.Add(_artistText);
        _bar.Margin = new Thickness(0, small ? 8 : 18, 0, 0);
        _bar.Picked += f => { if (_canSeek && _length > 0) GoTo((long)(f * _length)); };
        song.Children.Add(_bar);
        var times = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 4, 0, 0) };
        _timeNow = Small();
        _timeLeft = Small();
        DockPanel.SetDock(_timeLeft, Dock.Right);
        times.Children.Add(_timeNow);
        times.Children.Add(_timeLeft);
        if (!small) song.Children.Add(times);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, small ? 8 : 14, 0, 0) };
        _prev = IconButton("M19 20 9 12l10-8v16z M5 19V5", "Previous", small ? 36 : 46, small ? 13 : 16, "Btn");
        _play = IconButton("M6 4l14 8-14 8z", "Play", small ? 44 : 58, small ? 16 : 20, "BtnInk");
        _play.Margin = new Thickness(small ? 10 : 14, 0, small ? 10 : 14, 0);
        _next = IconButton("M5 4l10 8-10 8V4z M19 5v14", "Next", small ? 36 : 46, small ? 13 : 16, "Btn");
        _playIcon = (LineIcon)_play.Content;
        _prev.Click += (_, _) => Command?.Invoke("prev");
        _play.Click += (_, _) => Command?.Invoke("play_pause");
        _next.Click += (_, _) => Command?.Invoke("next");
        buttons.Children.Add(_prev);
        buttons.Children.Add(_play);
        buttons.Children.Add(_next);
        song.Children.Add(buttons);
        var songBox = new Viewbox { Child = song, StretchDirection = StretchDirection.DownOnly, VerticalAlignment = VerticalAlignment.Center }; // a short window
        song.Width = side;
        body.Children.Add(songBox);

        // the words
        _scroll = new ScrollViewer
        {
            Margin = new Thickness(small ? 28 : 56, 0, small ? 34 : 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _lines,
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new(Color.FromArgb(0, 0, 0, 0), 0), new(Colors.Black, 0.18), new(Colors.Black, 0.8), new(Color.FromArgb(0, 0, 0, 0), 1)
            }, 90)
        };
        _scroll.PreviewMouseWheel += (_, _) => { _hands = Environment.TickCount64 + 3500; _follow = double.NaN; };
        _scroll.SizeChanged += (_, _) => Pad();
        SetColumn(_scroll, 1);
        body.Children.Add(_scroll);

        _say = new StackPanel { Margin = new Thickness(small ? 28 : 56, 0, small ? 34 : 0, 0), VerticalAlignment = VerticalAlignment.Center };
        _note = new TextBlock { FontSize = small ? 18 : 26, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        _note.SetResourceReference(TextBlock.FontFamilyProperty, "DisplayFont");
        _note.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        _say.Children.Add(_note);
        _retry = new Button { Content = "Try again", Style = Theme.StyleOf("Btn"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 18, 0, 0) };
        _retry.Click += (_, _) => Load();
        _say.Children.Add(_retry);
        SetColumn(_say, 1);
        body.Children.Add(_say);

        var by = new TextBlock { Text = "Lyrics from LRCLIB", FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
        by.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
        SetColumn(by, 1);
        if (!small) body.Children.Add(by);
        else
        {
            var corner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            _close.ToolTip = "Close lyrics";
            other.Margin = new Thickness(0, 8, 0, 0);
            corner.Children.Add(_close);
            corner.Children.Add(other);
            SetColumn(corner, 1);
            body.Children.Add(corner);
            SizeChanged += (_, _) =>
            {
                Clip = new RectangleGeometry(new Rect(RenderSize), 19, 19); // the card's corners
                bool tight = ActualWidth < 440; // a narrow card: the words alone
                songBox.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
                body.ColumnDefinitions[0].Width = new GridLength(tight ? 0 : side);
                _scroll.Margin = _say.Margin = new Thickness(tight ? 0 : 28, 0, 34, 0);
            };
        }
    }

    static TextBlock Small()
    {
        var t = new TextBlock { FontSize = 12 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    static Button IconButton(string icon, string name, double size, double glyph, string style)
    {
        var b = new Button
        {
            Style = Theme.StyleOf(style), Width = size, Height = size, Padding = new Thickness(0), Tag = (size / 2).ToString(CultureInfo.InvariantCulture), ToolTip = name,
            Content = new LineIcon { Data = Geometry.Parse(icon), Width = glyph, Height = glyph }
        };
        AutomationProperties.SetName(b, name);
        return b;
    }

    // ------------------------------------------------------------------ what's playing

    /// <summary>What the phone says. A position below zero means it doesn't (an older Nyx on the phone).</summary>
    public void Song(string title, string artist, string album, bool playing, bool canPause, bool canPrev, bool canNext, bool canSeek, long position, long length, double speed)
    {
        _title = title; _artist = artist; _album = album;
        _playing = playing; _canSeek = canSeek && length > 0;
        _pos = position; _length = length; _speed = speed > 0 && speed < 4 ? speed : 1;
        _since.Restart();
        _titleText.Text = title.Length > 0 ? title : "Nothing playing";
        _artistText.Text = artist;
        _prev.IsEnabled = canPrev; _next.IsEnabled = canNext; _play.IsEnabled = canPause;
        _playIcon.Data = Geometry.Parse(playing ? "M7 4h3v16H7z M14 4h3v16h-3z" : "M6 4l14 8-14 8z");
        _play.ToolTip = playing ? "Pause" : "Play";
        AutomationProperties.SetName(_play, playing ? "Pause" : "Play");
        _bar.IsEnabled = _canSeek;
        _bar.Visibility = _timeNow.Visibility = _timeLeft.Visibility = length > 0 && position >= 0 ? Visibility.Visible : Visibility.Collapsed;
        if (IsOpen && _shown != Key) Load();
    }

    public void Cover(BitmapSource? img)
    {
        _cover.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        _noCover.Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;
        _wash.Background = img == null ? null : new ImageBrush(Soft(img, 160, 100, 18)) { Stretch = Stretch.UniformToFill };
    }

    string Key => _title + "\n" + _artist;

    /// <summary>Where the song is now, in milliseconds; below zero when the phone doesn't say.</summary>
    double Now()
    {
        if (_pos < 0) return -1;
        double t = _pos + (_playing ? _since.Elapsed.TotalMilliseconds * _speed : 0);
        return _length > 0 ? Math.Min(t, _length) : t;
    }

    void GoTo(long ms)
    {
        _pos = ms;
        _since.Restart();
        _hands = 0;
        _follow = double.NaN;
        Seek?.Invoke(ms);
    }

    // ------------------------------------------------------------------ open and close

    /// <param name="behind">The page to blur behind the lyrics.</param>
    public void Open(FrameworkElement behind)
    {
        if (IsOpen) return;
        IsOpen = true;
        _page.Background = !_small && behind.ActualWidth > 0 ? new ImageBrush(Soft(behind)) { Stretch = Stretch.Fill } : null;
        Visibility = Visibility.Visible;
        if (Theme.Motion) BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
        CompositionTarget.Rendering += Frame;
        _close.Focus();
        if (_shown != Key || _lyrics == null) Load(); else { foreach (var r in _rows) r.Show(-1); _now = -2; _follow = double.NaN; }
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        CompositionTarget.Rendering -= Frame;
        _asking?.Cancel();
        BeginAnimation(OpacityProperty, null);
        Visibility = Visibility.Collapsed;
        _page.Background = null;
        Closed?.Invoke();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key_Escape) { Close(); e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }

    const System.Windows.Input.Key Key_Escape = System.Windows.Input.Key.Escape;

    async void Load()
    {
        _asking?.Cancel();
        var stop = _asking = new CancellationTokenSource();
        string key = _shown = Key;
        _lyrics = null;
        Fill();
        if (_title.Length == 0) { Say("Play a song on your phone to see its lyrics."); return; }
        Say("Looking for the lyrics…");
        Lyrics? got;
        try
        {
            await Task.Delay(250, stop.Token); // skipping through songs
            got = Sample ?? await Lyrics.GetAsync(_title, _artist, _album, (int)Math.Round(Math.Max(0, _length) / 1000.0), stop.Token);
        }
        catch (Exception ex)
        {
            if (stop.IsCancellationRequested || key != _shown) return;
            Diag.Log("lyrics: " + ex.GetType().Name);
            _shown = "\n"; // asked again next time
            Say("Couldn't reach the lyrics. Check the internet.", retry: true);
            return;
        }
        if (stop.IsCancellationRequested || key != _shown) return;
        if (got == null) { Say("No lyrics for this one."); return; }
        if (got.Instrumental) { Say("Instrumental. Nothing to sing."); return; }
        _lyrics = got;
        Say("");
        Fill();
    }

    /// <summary>For --demo.</summary>
    internal Lyrics? Sample;

    void Say(string s, bool retry = false)
    {
        _note.Text = s;
        _say.Visibility = s.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }

    void Fill()
    {
        _lines.Children.Clear();
        _rows.Clear();
        _now = -2;
        _follow = double.NaN;
        _hands = 0;
        _scroll.ScrollToVerticalOffset(0);
        if (_lyrics == null) return;
        bool timed = _lyrics.Timed && _pos >= 0;
        foreach (var l in _lyrics.Lines)
        {
            var row = new LyricLine(l, timed, _small) { Opacity = timed ? 0.34 : 0.85 };
            if (timed && _canSeek)
            {
                row.Cursor = Cursors.Hand;
                row.MouseLeftButtonUp += (_, _) => GoTo(l.Start);
            }
            _rows.Add(row);
            _lines.Children.Add(row);
        }
        Pad();
    }

    // the first and last line can come to the middle
    void Pad()
    {
        double h = _scroll.ActualHeight;
        _lines.Margin = new Thickness(0, h * Middle, _small ? 4 : 24, h * 0.5);
        _follow = double.NaN;
    }

    // ------------------------------------------------------------------ in time

    void Frame(object? sender, EventArgs e)
    {
        var t = ((RenderingEventArgs)e).RenderingTime;
        if (t == _frame || !IsVisible) return;
        double dt = Math.Clamp((t - _frame).TotalSeconds, 0, 0.1);
        _frame = t;
        double now = Now();
        if (now >= 0 && _length > 0)
        {
            _bar.Set(now / _length);
            Put(_timeNow, Clock(now));
            Put(_timeLeft, "-" + Clock(_length - now));
        }
        if (_lyrics is not { Timed: true } || now < 0 || _rows.Count == 0) return;

        int at = _lyrics.At(now + 60); // a touch early reads as on time
        if (at != _now)
        {
            if (_now >= 0 && _now < _rows.Count) _rows[_now].Show(-1);
            _now = at;
            _follow = double.NaN;
        }
        double ease = Theme.Motion ? 1 - Math.Exp(-dt * 9) : 1;
        for (int i = 0; i < _rows.Count; i++)
        {
            int away = Math.Abs(i - Math.Max(at, 0));
            double want = i == at ? 1 : _hands > Environment.TickCount64 ? 0.5 : away switch { 1 => 0.46, 2 => 0.34, 3 => 0.26, _ => 0.18 };
            double o = _rows[i].Opacity;
            if (Math.Abs(o - want) > 0.004) _rows[i].Opacity = o + (want - o) * ease;
        }
        if (at >= 0) _rows[at].Show(now);

        if (_hands > Environment.TickCount64) return;
        if (_scroll.ExtentHeight <= 0 || !_rows[Math.Max(at, 0)].IsMeasureValid) return;
        if (double.IsNaN(_follow))
        {
            var row = _rows[Math.Max(at, 0)];
            _follow = Math.Clamp(row.TranslatePoint(new Point(0, 0), _lines).Y + _lines.Margin.Top - _scroll.ViewportHeight * Middle, 0, _scroll.ScrollableHeight);
        }
        double off = _scroll.VerticalOffset;
        if (Math.Abs(off - _follow) > 0.5) _scroll.ScrollToVerticalOffset(off + (_follow - off) * (Theme.Motion ? 1 - Math.Exp(-dt * 6) : 1));
    }

    static void Put(TextBlock t, string s) { if (t.Text != s) t.Text = s; }

    internal static string Clock(double ms)
    {
        long s = (long)Math.Max(0, ms / 1000);
        return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
    }

    // ------------------------------------------------------------------ soft pictures

    static BitmapSource Soft(FrameworkElement page)
    {
        var v = new DrawingVisual();
        using (var dc = v.RenderOpen())
        {
            var all = new Rect(0, 0, 320, 200);
            dc.DrawRectangle(Theme.Paint("Canvas"), null, all);
            dc.DrawRectangle(new VisualBrush(page) { Stretch = Stretch.Fill }, null, all);
        }
        return Soft(Shot(v, 320, 200), 320, 200, 14);
    }

    static BitmapSource Soft(BitmapSource img, int w, int h, double radius)
    {
        var v = new DrawingVisual { Effect = new BlurEffect { Radius = radius, RenderingBias = RenderingBias.Quality } };
        using (var dc = v.RenderOpen())
        {
            // past the edges, so they don't fade; the cover fills, its middle kept
            double k = Math.Max((w + 4 * radius) / img.Width, (h + 4 * radius) / img.Height);
            double iw = img.Width * k, ih = img.Height * k;
            dc.DrawImage(img, new Rect((w - iw) / 2, (h - ih) / 2, iw, ih));
        }
        return Shot(v, w, h);
    }

    static BitmapSource Shot(Visual v, int w, int h)
    {
        var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        b.Freeze();
        return b;
    }

    // ------------------------------------------------------------------ pieces

    /// <summary>A fine grid of dots over the whole view.</summary>
    sealed class DotVeil : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            var dot = new GeometryDrawing(TryFindResource("Ink") as Brush, null, new EllipseGeometry(new Point(9, 9), 0.7, 0.7));
            var b = new DrawingBrush(dot) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 18, 18), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 18, 18), ViewboxUnits = BrushMappingMode.Absolute, Opacity = 0.07 };
            dc.DrawRectangle(b, null, new Rect(RenderSize));
        }
    }

    /// <summary>One line; its words light up as they're sung.</summary>
    sealed class LyricLine : FrameworkElement
    {
        readonly Lyrics.Line _line;
        readonly int[] _from; // where each word begins in the text
        FormattedText? _text;
        double _now = -1;
        readonly bool _small;

        public LyricLine(Lyrics.Line line, bool timed, bool small)
        {
            _small = small;
            _line = line;
            _from = new int[line.Words.Count];
            int at = 0, lead = line.Words.Count > 0 ? line.Words[0].Text.Length - line.Words[0].Text.TrimStart().Length : 0;
            for (int i = 0; i < _from.Length; i++) { _from[i] = Math.Max(0, at - lead); at += line.Words[i].Text.Length; }
            Margin = new Thickness(0, 0, 0, timed ? small ? 14 : 26 : small ? 4 : 8);
            MinHeight = line.Text.Length == 0 ? 18 : 0;
            AutomationProperties.SetName(this, line.Text);
        }

        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new System.Windows.Automation.Peers.FrameworkElementAutomationPeer(this);

        FormattedText Make(double width)
        {
            var f = new FormattedText(_line.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(Theme.Font("DisplayFont"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), _small ? 20 : 31,
                TryFindResource("Ink") as Brush ?? Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(60, width), LineHeight = _small ? 27 : 40 };
            return f;
        }

        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsInfinity(available.Width) ? 600 : available.Width;
            _text = Make(w);
            return new Size(w, _text.Height);
        }

        /// <summary>The song's at this moment; below zero: it's another line's turn.</summary>
        public void Show(double ms)
        {
            if (_line.Words.Count == 0 || ms == _now) { _now = ms; return; }
            _now = ms;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize)); // all of it can be clicked
            if (_text == null) return;
            if (_line.Words.Count == 0 || _now < 0) { dc.DrawText(_text, default); return; }
            dc.PushOpacity(0.4);
            dc.DrawText(_text, default);
            dc.Pop();
            int w = _from.Length - 1;
            while (w >= 0 && _line.Words[w].Start > _now) w--;
            if (w < 0) return;
            if (_from[w] > 0 && _text.BuildHighlightGeometry(default, 0, _from[w]) is { } sung) Bright(dc, sung);
            int end = w + 1 < _from.Length ? _from[w + 1] : _line.Text.Length;
            if (end <= _from[w]) return;
            var part = _text.BuildHighlightGeometry(default, _from[w], end - _from[w]);
            if (part == null || part.Bounds.IsEmpty) return;
            int stop = w + 1 < _from.Length ? _line.Words[w + 1].Start : _line.End;
            double done = Math.Clamp((_now - _line.Words[w].Start) / Math.Max(60, Math.Min(stop - _line.Words[w].Start, 1400)), 0, 1);
            if (done >= 1) { Bright(dc, part); return; }
            var r = part.Bounds;
            double edge = Math.Max(10, r.Width * 0.35), x = r.Left - edge + (r.Width + edge) * done;
            dc.PushOpacityMask(new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), new Point(x, 0), new Point(x + edge, 0)) { MappingMode = BrushMappingMode.Absolute });
            Bright(dc, part);
            dc.Pop();
        }

        void Bright(DrawingContext dc, Geometry where)
        {
            dc.PushClip(where);
            dc.DrawText(_text!, default);
            dc.Pop();
        }
    }

    /// <summary>The song as a row of dots: sung ones lit, the one now red. Click or drag to go there.</summary>
    internal sealed class DotBar : FrameworkElement
    {
        public event Action<double>? Picked;
        double _at, _drag = -1;
        int _drawn = -1;

        public DotBar() { Height = 22; Cursor = Cursors.Hand; AutomationProperties.SetName(this, "Position in the song"); IsEnabledChanged += (_, _) => Cursor = IsEnabled ? Cursors.Hand : Cursors.Arrow; }

        int Count => Math.Max(2, (int)(ActualWidth / 7.5));

        public void Set(double f)
        {
            _at = Math.Clamp(f, 0, 1);
            int d = (int)Math.Round((_drag >= 0 ? _drag : _at) * (Count - 1));
            if (d != _drawn) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            int n = Count;
            _drawn = (int)Math.Round((_drag >= 0 ? _drag : _at) * (n - 1));
            Brush ink = TryFindResource("Ink") as Brush ?? Brushes.White, off = TryFindResource("Ink3") as Brush ?? Brushes.Gray, red = TryFindResource("Red") as Brush ?? Brushes.Red;
            double step = (ActualWidth - 10) / (n - 1), y = ActualHeight / 2;
            for (int i = 0; i < n; i++)
            {
                var p = new Point(5 + i * step, y);
                if (i == _drawn) { dc.DrawEllipse(red, null, p, 4.5, 4.5); continue; }
                if (i > _drawn) dc.PushOpacity(0.5);
                dc.DrawEllipse(i < _drawn ? ink : off, null, p, 1.7, 1.7);
                if (i > _drawn) dc.Pop();
            }
        }

        double Where(MouseEventArgs e) => Math.Clamp((e.GetPosition(this).X - 5) / Math.Max(1, ActualWidth - 10), 0, 1);

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { _drag = Where(e); CaptureMouse(); InvalidateVisual(); e.Handled = true; }
        protected override void OnMouseMove(MouseEventArgs e) { if (_drag >= 0) { _drag = Where(e); InvalidateVisual(); } }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (_drag < 0) return;
            double f = _drag;
            _drag = -1;
            ReleaseMouseCapture();
            _at = f;
            InvalidateVisual();
            Picked?.Invoke(f);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { _drag = -1; InvalidateVisual(); }
    }
}
