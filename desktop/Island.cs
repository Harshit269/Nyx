using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using ShapePath = System.Windows.Shapes.Path;

namespace PhoneBridge;

/// <summary>
/// The dynamic island: a small black pill at the top of the screen showing the time, what's
/// playing, a running timer or a moment's news. Point at it (or click it) and it opens into your
/// tiles. It never takes the keyboard unless you click into something to type in, and it gets
/// out of the way of games and full-screen video.
/// </summary>
public sealed partial class Island : Window
{
    const double PillH = 34, PillMinW = 132, Top0 = 6, Shadow = 18, BarW = 96, BarH = 6;

    readonly Border _body = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, ClipToBounds = true, BorderThickness = new Thickness(1), SnapsToDevicePixels = true };
    // the shadow is drawn by a plain shape of its own behind the body: as an effect on the body
    // itself, every move of the sound bars made Windows blur the shadow again, 30 times a second
    readonly Border _shade = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, SnapsToDevicePixels = true };
    readonly Grid _pill = new() { Height = PillH, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    readonly StackPanel _pillRow = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly Grid _hover = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
    readonly IslandPanel _panel;
    readonly System.Windows.Shapes.Rectangle _strip = new() { Height = Top0 + 1, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Center };
    string _mode = "bar"; // closed: a thin bar, the pill, or tucked out of sight
    readonly ScaleTransform _scale = new(1, 1);
    readonly TranslateTransform _tuck = new();
    bool _tuckOn, _tucked;
    double _k = 1;
    public const int SizeMin = 70, SizeMax = 150;
    readonly DispatcherTimer _openLater, _closeLater, _second, _peekEnd, _guard, _bars, _tuckLater, _lineTick;
    IDisposable? _using;
    bool _open, _hoverOpens = true, _peeks = true, _hideFull = true;
    (string Icon, string Text, bool Red)? _peek;
    DateTime _leftAt = DateTime.MaxValue;

    public Island()
    {
        Title = "Nyx island";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SetResourceReference(FontFamilyProperty, "UiFont");
        UseLayoutRounding = true;

        Width = IslandPanel.Wide + 2 * Shadow;
        Height = 600;

        _body.SetResourceReference(Border.BorderBrushProperty, "Line");
        _body.Margin = new Thickness(0, Top0, 0, 0);
        _shade.Margin = _body.Margin;
        _shade.Background = Brushes.Black;
        _shade.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = 0.35, Color = Colors.Black };
        _body.SizeChanged += (_, _) =>
        {
            _body.CornerRadius = new CornerRadius(Math.Min(26, _body.ActualHeight / 2));
            _shade.Width = _body.ActualWidth;
            _shade.Height = _body.ActualHeight;
            _shade.CornerRadius = _body.CornerRadius;
        };
        _body.Width = PillMinW;
        _body.Height = PillH;

        _panel = new IslandPanel(IslandData.Layout, inSettings: false) { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Opacity = 0, Visibility = Visibility.Collapsed };
        _panel.SettingsWanted += () => { Fold(now: true); IslandData.Act?.Invoke("island"); };
        _panel.HideWanted += () => { Fold(now: true); IslandData.Act?.Invoke("hide"); };
        _panel.SizeStep = step =>
        {
            int now = SizeOf(AppPrefs.GetText("islandSize", "100"));
            if (step == 0) return now;
            int next = Math.Clamp((int)Math.Round((now + step) / 10.0) * 10, SizeMin, SizeMax);
            if (next != now)
            {
                AppPrefs.SetText("islandSize", next.ToString(System.Globalization.CultureInfo.InvariantCulture));
                ReadPrefs();
                IslandData.Act?.Invoke("size"); // Settings' slider follows
            }
            return next;
        };
        _panel.Resized += () => { if (_open) Dispatcher.InvokeAsync(SizeToPanel, DispatcherPriority.Loaded); };
        _panel.EditingChanged += on => { if (!on && !IsMouseOver) _closeLater?.Start(); };

        _pill.Children.Add(_pillRow);
        var inside = new Grid();
        inside.Children.Add(_panel);
        inside.Children.Add(_pill);
        inside.Children.Add(_fill);
        _body.Child = inside;
        // the strip above the pill counts too: a pointer pushed to the top of the screen opens it
        _strip.Fill = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)); // alpha 1: unseen, but it takes the pointer
        _hover.Children.Add(_strip);
        _hover.Children.Add(_shade);
        _hover.Children.Add(_body);
        var root = new Grid();
        root.Children.Add(_hover);
        root.LayoutTransform = _scale;
        Content = root;
        _body.RenderTransform = _tuck;
        _shade.RenderTransform = _tuck; // tucks away with it

        _openLater = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _openLater.Tick += (_, _) => { _openLater.Stop(); if (_hover.IsMouseOver) Open(); };
        _closeLater = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _closeLater.Tick += (_, _) => { _closeLater.Stop(); if (!KeepOpen()) Fold(now: false); };
        _second = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _second.Tick += (_, _) => Second();
        _peekEnd = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _peekEnd.Tick += (_, _) => { _peekEnd.Stop(); _peek = null; Pill(); Tuck(); };
        _guard = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _guard.Tick += (_, _) => Guard();
        _lineTick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _lineTick.Tick += (_, _) => { if (!_open) Pill(); };
        _tuckLater = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _tuckLater.Tick += (_, _) => { _tuckLater.Stop(); Tuck(); };
        // 20 a second: smooth enough for a level meter, and a third less drawing than 30
        _bars = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _bars.Tick += (_, _) => Bars();

        _hover.MouseEnter += (_, _) => { _closeLater.Stop(); _leftAt = DateTime.MaxValue; Tuck(); Pill(); if (_hoverOpens && !_open) _openLater.Start(); };
        _hover.MouseLeave += (_, _) => { _openLater.Stop(); _leftAt = DateTime.UtcNow; if (_open) _closeLater.Start(); else { _tuckLater.Start(); Pill(); } };
        _hover.MouseLeftButtonUp += (_, e) => { if (!_open) { Open(); e.Handled = true; } };
        PreviewMouseLeftButtonDown += OnPress;
        Deactivated += (_, _) => { NoActivate(true); if (_open && !_hover.IsMouseOver && !_panel.Editing) Fold(now: false); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { if (_panel.Editing) _panel.Editing = false; Fold(now: false); } };

        IslandData.Changed += OnData;
        IslandData.Peeked += OnPeek;
        SystemEvents_Display(true);
        SourceInitialized += (_, _) => { NoActivate(true); Place(); _using ??= IslandData.Use(this); };
        Loaded += (_, _) => { Place(); Pill(); };
        Closing += (_, _) => _panel.Detach();
        Closed += (_, _) =>
        {
            IslandData.Changed -= OnData;
            IslandData.Peeked -= OnPeek;
            SystemEvents_Display(false);
            foreach (var t in new[] { _openLater, _closeLater, _second, _peekEnd, _guard, _bars, _tuckLater, _lineTick, _hold }) t.Stop();
            _bands?.Dispose();
            _using?.Dispose();
            _waves?.Close();
        };
        SetUpMove();
        ReadPrefs();
        _second.Start();
        _guard.Start();
    }

    /// <summary>The settings changed in Nyx: how it opens, its news, games.</summary>
    public void ReadPrefs()
    {
        _hoverOpens = AppPrefs.GetText("islandOpen", "click") == "hover";
        _peeks = AppPrefs.Get("islandPeek", true);
        _hideFull = AppPrefs.Get("islandHideFull", true);
        _mode = ModeOf(AppPrefs.GetText("islandClosed", ""), AppPrefs.Get("islandTuck", false));
        _tuckOn = _mode == "tuck";
        _lyricsHere = IslandData.LyricsOn;
        _lyricsBar = AppPrefs.Get("islandLyricsBar", true);
        _wavesOn = AppPrefs.Get("islandWaves", true);
        // its colours (black and red to start; a light one gets dark text)
        _body.Background = IslandColours.Apply(this);
        _panel.SetBody(IslandColours.Body);
        _at = PlaceOf(AppPrefs.GetText("islandAt", ""));
        bool bar = _mode == "bar";
        _strip.Width = bar ? 220 : double.NaN;
        _strip.Height = bar ? Top0 + BarH + 14 : Top0 + 1;
        _pillKey = "";
        _k = SizeOf(AppPrefs.GetText("islandSize", "100")) / 100.0;
        _scale.ScaleX = _scale.ScaleY = _k;
        Width = Math.Ceiling((IslandPanel.Wide + 2 * Shadow) * _k);
        FitClosed();
        if (IsLoaded) Place();
        if (_open) SizeToPanel(); // a new size while it's open
        Pill();
        Tuck(animate: IsLoaded);
        Lines();
    }

    /// <summary>bar (the start), pill or tuck; an older "tuck it away" setting still counts.</summary>
    public static string ModeOf(string saved, bool oldTuck) => saved is "bar" or "pill" or "tuck" ? saved : oldTuck ? "tuck" : "bar";

    /// <summary>The island's size in percent, from the settings (100 when it can't be read).</summary>
    public static int SizeOf(string saved) => int.TryParse(saved, out int p) ? Math.Clamp(p, SizeMin, SizeMax) : 100;

    /// <summary>
    /// Tucked away: with that on, the pill slides up out of sight while it isn't needed, and a
    /// pointer at the top middle of the screen brings it back. News still shows for a moment.
    /// </summary>
    void Tuck(bool animate = true)
    {
        bool hide = _tuckOn && !_open && !_carrying && !_hover.IsMouseOver && _peek == null;
        if (hide == _tucked && animate) return;
        _tucked = hide;
        double to = hide ? -(PillH + Top0 + 24) : 0;
        if (!animate || !SystemParameters.ClientAreaAnimation) { _tuck.BeginAnimation(TranslateTransform.YProperty, null); _tuck.Y = to; }
        else _tuck.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(hide ? 240 : 300))
            { EasingFunction = hide ? new CubicEase { EasingMode = EasingMode.EaseIn } : new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut } });
        Pill();
    }

    // ------------------------------------------------------------------ where it sits

    void SystemEvents_Display(bool on)
    {
        if (on) Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplays;
        else Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplays;
    }

    void OnDisplays(object? s, EventArgs e) => Dispatcher.InvokeAsync(async () =>
    {
        Place();
        await Task.Delay(900); // the new size can take a moment to be known
        Place();
    });

    /// <summary>Hidden while a game or full-screen video is in front (if that's on).</summary>
    void Guard()
    {
        bool hide = _hideFull && !_open && !_carrying && Quiet.FullScreenAppInFront(mainOnly: true);
        var want = hide ? Visibility.Hidden : Visibility.Visible;
        if (Visibility != want) { Visibility = want; Pill(); }
        if (!hide && !_open && new WindowInteropHelper(this).Handle is var h && h != IntPtr.Zero)
            SetWindowPos(h, new IntPtr(-1) /* HWND_TOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // something else may have put itself above
    }

    // ------------------------------------------------------------------ opening and closing

    bool KeepOpen() =>
        _hover.IsMouseOver || (_panel.Editing && DateTime.UtcNow - _leftAt < TimeSpan.FromSeconds(12)) ||
        (IsActive && Keyboard.FocusedElement is TextBox);

    public void Open()
    {
        if (_open || _carrying) return;
        _open = true;
        _openLater.Stop();
        _panel.Home();
        _panel.Visibility = Visibility.Visible;
        _pill.IsHitTestVisible = false;
        _lineTick.Stop();
        StopBars();
        _panel.Tick();
        Dispatcher.InvokeAsync(() =>
        {
            if (!_open) return; // folded again meanwhile
            SizeToPanel();
            Fade(_pill, 0, 90);
            Fade(_panel, 1, 220, delay: 90);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Closed, the window is only as tall as the pill. A see-through window is redrawn whole on
    /// every frame of the sound bars, so a 600-pixel one that's mostly empty cost real time and
    /// made the island stutter while other apps started. Opening makes it tall again.
    /// </summary>
    void FitClosed()
    {
        if (_open) return;
        double h = Math.Ceiling((Top0 + Math.Max(PillH, _strip.Height) + 4 + Shadow * 2) * _k);
        if (Math.Abs(Height - h) > 0.5) Height = h;
    }

    void SizeToPanel()
    {
        if (!_open) return;
        _panel.Measure(new Size(IslandPanel.Wide, double.PositiveInfinity));
        double h = Math.Ceiling(_panel.DesiredSize.Height);
        Morph(IslandPanel.Wide, h, springy: true);
        // the window must be tall enough for the panel and its shadow
        if (Height < (h + Top0 + Shadow * 2) * _k) Height = Math.Ceiling((h + Top0 + Shadow * 2) * _k);
    }

    /// <summary>Back to the pill.</summary>
    public void Fold(bool now)
    {
        _closeLater.Stop();
        if (!_open) return;
        if (_panel.Editing) _panel.Editing = false;
        _open = false;
        if (Keyboard.FocusedElement is TextBox) Keyboard.ClearFocus();
        NoActivate(true);
        Fade(_panel, 0, now ? 0 : 110, then: () => { if (!_open) { _panel.Visibility = Visibility.Collapsed; _panel.Home(); } });
        Fade(_pill, 1, 200, delay: now ? 0 : 120);
        _pill.IsHitTestVisible = true;
        _pillKey = ""; // size it again
        Pill(animate: !now, springy: false);
        Lines();
        _tuckLater.Start();
        // shrink the window once the panel has faded and the pill has its size back
        _ = Task.Delay(now ? 50 : 450).ContinueWith(_ => Dispatcher.InvokeAsync(FitClosed), TaskScheduler.Default);
    }

    void Morph(double w, double h, bool springy, bool animate = true)
    {
        var ease = springy ? (IEasingFunction)new BackEase { Amplitude = 0.22, EasingMode = EasingMode.EaseOut } : new CubicEase { EasingMode = EasingMode.EaseInOut };
        var ms = TimeSpan.FromMilliseconds(springy ? 380 : 260);
        if (!animate || !SystemParameters.ClientAreaAnimation) ms = TimeSpan.Zero;
        _body.BeginAnimation(WidthProperty, new DoubleAnimation(_body.ActualWidth > 0 ? _body.ActualWidth : w, w, ms) { EasingFunction = ease });
        _body.BeginAnimation(HeightProperty, new DoubleAnimation(_body.ActualHeight > 0 ? _body.ActualHeight : h, h, ms) { EasingFunction = ease });
    }

    static void Fade(UIElement e, double to, int ms, int delay = 0, Action? then = null)
    {
        if (!SystemParameters.ClientAreaAnimation) { ms = 0; delay = 0; }
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { BeginTime = TimeSpan.FromMilliseconds(delay) };
        if (then != null) a.Completed += (_, _) => then();
        e.BeginAnimation(OpacityProperty, a);
    }

    /// <summary>A click into a box to type in lets the island take the keyboard (only then).</summary>
    void OnPress(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            if (d is TextBox)
            {
                NoActivate(false);
                Activate();
                return;
            }
    }

    void NoActivate(bool on)
    {
        var h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero) return;
        long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64() | WS_EX_TOOLWINDOW;
        ex = on ? ex | WS_EX_NOACTIVATE : ex & ~WS_EX_NOACTIVATE;
        SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex));
    }

    // ------------------------------------------------------------------ the pill

    void OnData()
    {
        if (!_open) Pill();
        Lines();
    }

    bool _lyricsHere = true, _lyricsBar = true;

    /// <summary>While a song with timed lyrics plays, the pill looks for the next line often.</summary>
    void Lines()
    {
        bool want = _lyricsHere && !_open && _mode != "tuck" && IslandData.SongLyrics != null && IslandData.Music != null;
        if (want && !_lineTick.IsEnabled) _lineTick.Start();
        else if (!want && _lineTick.IsEnabled) _lineTick.Stop();
    }

    void OnPeek(string icon, string text, bool red)
    {
        if (!_peeks || _open) return;
        _peek = (icon, text, red);
        _peekEnd.Stop();
        _peekEnd.Start();
        Pill();
        Tuck();
    }

    void Second()
    {
        if (_open) _panel.Tick();
        else Pill();
    }

    string _pillKey = "";
    readonly Border[] _barRects = new Border[5];
    IDisposable? _bands;
    readonly SoundLevels _pillLevels = new(5);
    IslandWaves? _waves;
    bool _wavesOn = true;

    /// <summary>What the closed island shows, most urgent first: news, a timer, music, then the time.</summary>
    void Pill(bool animate = true, bool springy = true)
    {
        if (_open) return;
        var m = IslandData.Music;
        bool playing = m is { Playing: true, Title.Length: > 0 };
        string key;
        // the line being sung: with the pill, and with the thin bar too if that's on (never while it's tucked away)
        var line = _lyricsHere && (_mode == "pill" || _mode == "bar" && _lyricsBar) && _peek == null ? IslandData.LyricShown() : null;
        bool barNow = _mode == "bar" && _peek == null && line == null;
        if (_peek is { } p) key = "peek|" + p.Icon + "|" + p.Text + "|" + p.Red;
        else if (barNow) key = "bar|" + _hover.IsMouseOver;
        else if (IslandData.TimerActive && _mode == "pill") key = "timer|" + IslandData.TimerLeft + "|" + IslandData.TimerRunning;
        else if (line is { } ln) key = "lyric|" + ln.At + "|" + ln.Text + "|" + ln.Sung;
        else if (playing) key = "music|" + m!.Title + "|" + (IslandData.Art?.GetHashCode() ?? 0);
        else key = "time|" + Now() + "|" + IslandData.Phone.On + "|" + IslandData.Phone.Battery;
        bool music = key.StartsWith("music|") || key.StartsWith("lyric|");
        if (key != _pillKey)
        {
            _pillKey = key;
            _pillRow.Children.Clear();
            if (barNow)
            {
                // a thin black bar, just there: it grows a little under the pointer, and a press opens it
                bool over = _hover.IsMouseOver;
                _pillRow.ToolTip = null;
                Morph(over ? BarW + 28 : BarW, over ? BarH + 3 : BarH, springy, animate && _body.ActualWidth > 0);
                StopBars();
                return;
            }
            if (_peek is { } pk) PeekRow(pk.Icon, pk.Text, pk.Red);
            else if (key.StartsWith("timer|")) TimerRow();
            else if (line is { } l2) LyricRow(m!, l2.Text, l2.Sung);
            else if (music) MusicRow(m!);
            else TimeRow();
            _pillRow.Measure(new Size(double.PositiveInfinity, PillH));
            double w = Math.Max(PillMinW, Math.Ceiling(_pillRow.DesiredSize.Width) + 30);
            Morph(w, PillH, springy, animate && _body.ActualWidth > 0);
        }
        // the sound bars run only while music shows in the pill
        if (music && !_open && IsVisible && !_tucked)
        {
            _bands ??= SoundBands.Watch();
            if (!_bars.IsEnabled) _bars.Start();
            if (_wavesOn) _waves ??= new IslandWaves();
            else { _waves?.Close(); _waves = null; }
        }
        else StopBars();
    }

    void StopBars()
    {
        _waves?.Stop();
        _bars.Stop();
        _bands?.Dispose();
        _bands = null;
    }

    static string Now() => DateTime.Now.ToString(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h:mm", System.Globalization.CultureInfo.InvariantCulture);

    static DotText Dots(string text, string ink = "Ink", double dot = 2.1)
    {
        var d = new DotText { Text = text, Dot = dot, VerticalAlignment = VerticalAlignment.Center };
        d.SetResourceReference(DotText.ForegroundProperty, ink);
        return d;
    }

    void TimeRow()
    {
        _pillRow.Children.Add(Dots(Now()));
        // and the day, as in the island this is modelled on ("Mon 23")
        var day = IslandTiles.Text(DateTime.Now.ToString("ddd d", System.Globalization.CultureInfo.CurrentCulture), 12, "Ink2", FontWeights.SemiBold);
        day.Margin = new Thickness(12, 0, 0, 0);
        day.VerticalAlignment = VerticalAlignment.Center;
        _pillRow.Children.Add(day);
        var p = IslandData.Phone;
        if (!p.On) return;
        var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(12, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.SetResourceReference(Shape.FillProperty, "Online");
        _pillRow.Children.Add(dot);
        if (p.Battery >= 0) _pillRow.Children.Add(Dots(p.Battery + "%", p.Battery <= 15 && !p.Charging ? "Red" : "Ink2", 1.8));
        _pillRow.ToolTip = p.Name + " is linked";
    }

    void TimerRow()
    {
        _pillRow.ToolTip = IslandData.TimerRunning ? "Timer running" : "Timer paused";
        var ring = new Grid { Width = 16, Height = 16, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        var track = new Ellipse { StrokeThickness = 2.2 };
        track.SetResourceReference(Shape.StrokeProperty, "DotOff");
        ring.Children.Add(track);
        var arc = new ShapePath { StrokeThickness = 2.2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Data = IslandTiles.TimerTile.Arc(16, 2.2, IslandData.TimerSet <= 0 ? 0 : (double)IslandData.TimerLeft / IslandData.TimerSet) };
        arc.SetResourceReference(Shape.StrokeProperty, "Red");
        ring.Children.Add(arc);
        _pillRow.Children.Add(ring);
        _pillRow.Children.Add(Dots(IslandData.Clock(IslandData.TimerLeft), IslandData.TimerRunning ? "Ink" : "Ink2"));
    }

    void MusicRow(IslandData.Song m)
    {
        _pillRow.ToolTip = m.Title + (m.Artist.Length > 0 ? " · " + m.Artist : "");
        var art = new Border { Width = 20, Height = 20, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        if (IslandData.Art is { } pic) art.Background = new ImageBrush(pic) { Stretch = Stretch.UniformToFill };
        else
        {
            art.SetResourceReference(Border.BackgroundProperty, "Tile2");
            var i = IslandIcons.Icon("music", 12);
            i.SetResourceReference(TextElement.ForegroundProperty, "Ink2");
            art.Child = i;
        }
        _pillRow.Children.Add(art);
        var title = IslandTiles.Text(m.Title, 12, "Ink", FontWeights.SemiBold);
        title.MaxWidth = 150;
        title.VerticalAlignment = VerticalAlignment.Center;
        _pillRow.Children.Add(title);
        var bars = new StackPanel { Orientation = Orientation.Horizontal, Height = 16, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < _barRects.Length; i++)
        {
            // full height, scaled down: moving them costs no layout
            var b = new Border { Width = 2.6, Height = 16, CornerRadius = new CornerRadius(1.3), Margin = new Thickness(i == 0 ? 0 : 2, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 3 / 16.0) };
            b.SetResourceReference(Border.BackgroundProperty, "Red");
            _barRects[i] = b;
            bars.Children.Add(b);
        }
        _pillRow.Children.Add(bars);
    }

    /// <summary>The line being sung, between the cover and the bars; each new line fades in.</summary>
    void LyricRow(IslandData.Song m, string text, bool sung)
    {
        MusicRow(m);
        _pillRow.ToolTip = m.Title + (m.Artist.Length > 0 ? " · " + m.Artist : "");
        if (_pillRow.Children[1] is not TextBlock t) return;
        t.Text = text;
        t.MaxWidth = 396; // with its cover and bars, inside the window
        t.FontWeight = FontWeights.SemiBold;
        t.FontSize = 12.5;
        t.SetResourceReference(TextBlock.ForegroundProperty, sung ? "Ink" : "Ink2"); // between lines, the last one rests
        if (SystemParameters.ClientAreaAnimation)
        {
            t.RenderTransform = new TranslateTransform(0, 6);
            t.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(80) });
            t.RenderTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(320)) { BeginTime = TimeSpan.FromMilliseconds(80), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
    }

    void PeekRow(string icon, string text, bool red)
    {
        _pillRow.ToolTip = null;
        var i = IslandIcons.Icon(icon, 15);
        i.SetResourceReference(TextElement.ForegroundProperty, red ? "Red" : "Ink");
        i.Margin = new Thickness(0, 0, 10, 0);
        i.VerticalAlignment = VerticalAlignment.Center;
        _pillRow.Children.Add(i);
        var t = IslandTiles.Text(text, 12.5, red ? "Red" : "Ink", FontWeights.SemiBold);
        t.MaxWidth = 280;
        t.VerticalAlignment = VerticalAlignment.Center;
        _pillRow.Children.Add(t);
    }


    /// <summary>The little bars move with the sound; with no sound to hear, a slow sway.</summary>
    void Bars()
    {
        if (_open || !(_pillKey.StartsWith("music|") || _pillKey.StartsWith("lyric|")) || _barRects[0] == null) return;
        _pillLevels.Step();
        for (int i = 0; i < _barRects.Length; i++)
            if (_barRects[i]?.RenderTransform is ScaleTransform st)
            {
                double to = (3 + 13 * _pillLevels[i]) / 16;
                if (Math.Abs(to - st.ScaleY) > 0.004) st.ScaleY = to;
            }
        // the lines beside it follow its width as it changes
        if (_waves != null && _wavesOn) _waves.Follow(Middle(), _body.ActualWidth * _k / 2, IslandColours.Waves, _k);
    }

    // ------------------------------------------------------------------ Windows

    const int GWL_EXSTYLE = -20;
    const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
