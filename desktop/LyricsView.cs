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
    readonly TextBlock _titleText, _artistText, _timeNow, _timeLeft, _note, _by;
    readonly Button _prev, _play, _next, _close, _retry;
    readonly LineIcon _playIcon;
    readonly DotBar _bar = new();
    readonly ScrollViewer _scroll;
    readonly StackPanel _lines = new();
    readonly List<LyricLine> _rows = new();
    readonly StackPanel _say;
    readonly bool _small;
    double Middle => _small ? 0.34 : 0.36;
    bool _canPrev, _canNext, _canPause;

    // the full-window looks (see LyricsLooks.cs); the small card is always the list
    internal enum LookKind { List, Stage, Glow, Orbit, Dots, Clock }
    LookKind _look = LookKind.List;
    LyricsLook? _active;
    readonly Dictionary<LookKind, LyricsLook> _made = new();
    readonly Grid _stage = new() { Visibility = Visibility.Collapsed };
    UIElement[] _listLayers = Array.Empty<UIElement>();
    readonly DockPanel? _all;
    readonly Border? _rail;
    readonly List<(LookKind Kind, Button Button)> _lookButtons = new();
    System.Windows.Controls.Primitives.Popup? _options;
    BitmapSource? _coverImg, _softCover;
    Color? _coverAccent;
    string _noteNow = "";
    bool _noteRetry;
    long _restAt, _keyAt = long.MinValue / 2;
    bool _chromeHidden;
    Point _mouseAt = new(double.NaN, double.NaN);
    static readonly ResourceDictionary DarkColours = new() { Source = new Uri("Colors.Dark.xaml", UriKind.Relative) };
    static readonly Color Red = Color.FromRgb(0xEB, 0x2F, 0x37);
    // the looks' options, read from the settings once (the looks ask every frame)
    bool _calm;
    double _glow = 0.3;
    string _colour = "cover";
    Color _custom = Color.FromRgb(0x5B, 0x8C, 0xFF);
    // the whole window and the small card show the same look, with the same options
    static event Action<LookKind>? LookPicked;
    static event Action? LooksTweaked;
    long _popClosedAt = long.MinValue / 2;
    bool _keysMoved; // focus got where it is by Tab or arrows, not a click

    bool _hooked;

    void Away(bool away)
    {
        if (_active != null && IsOpen) _active.Shown(!away);
    }

    void ReadLookPrefs()
    {
        // how strong the edges glow, 0 (off) to 100; "Edge light: off" from before is 0
        string g = AppPrefs.GetText("lyricsGlow", AppPrefs.GetText("lyricsEdge", "on") == "off" ? "0" : "30");
        _glow = int.TryParse(g, out int n) ? Math.Clamp(n, 0, 100) / 100.0 : 0.3;
        _calm = AppPrefs.GetText("lyricsMotion", "full") == "calm";
        _colour = AppPrefs.GetText("lyricsColour", "cover");
        _custom = ParseColour(AppPrefs.GetText("lyricsCustom", "#5B8CFF")) ?? _custom;
    }

    internal static Color? ParseColour(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#' || !int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int v)) return null;
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8 & 0xFF), (byte)(v & 0xFF));
    }

    static void Tweaked() => LooksTweaked?.Invoke();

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
        var dots = new DotVeil { IsHitTestVisible = false };
        Children.Add(dots);

        // whole: room on the right for the bar of looks
        var all = new DockPanel { Margin = small ? new Thickness(20, 18, 20, 18) : new Thickness(36, 26, 96, 30) };
        Children.Add(all);
        _all = all;
        if (!small) _listLayers = new UIElement[] { _page, _wash, veil, dots, all };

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

        // who the words are from, over every look (Unison asks for it)
        _by = new TextBlock
        {
            FontSize = small ? 10.5 : 11.5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = small ? new Thickness(0, 0, 18, 8) : new Thickness(0, 0, 96, 12), TextTrimming = TextTrimming.CharacterEllipsis
        };
        _by.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
        // a minimised or hidden window doesn't need Orbit listening (the card's neither)
        Loaded += (_, _) =>
        {
            if (_hooked || Window.GetWindow(this) is not { } w) return;
            _hooked = true;
            w.StateChanged += (_, _) => Away(w.WindowState == WindowState.Minimized);
            w.IsVisibleChanged += (_, _) => Away(!w.IsVisible);
        };
        if (!small)
        {
            Children.Add(_stage);
            ReadLookPrefs(); // before the options panel is made: it shows them
            _rail = MakeRail(other, out _options);
            Children.Add(_rail);
        }
        else
        {
            // the card shows the same look as the whole window, behind its song and buttons
            _listLayers = new UIElement[] { _page, _wash, veil, dots, _scroll, _say };
            Children.Insert(Children.IndexOf(all), _stage);
            ReadLookPrefs();
            var corner = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            _close.ToolTip = "Close lyrics";
            other.Margin = new Thickness(0, 8, 0, 0);
            corner.Children.Add(_close);
            corner.Children.Add(other);
            // the looks and their options, from the card too
            var gear = IconButton("M4 7h9 M17 7h3 M4 17h3 M11 17h9 M15 4.5v5 M9 14.5v5", "Looks and their options", 30, 12, "BtnIcon");
            gear.Margin = new Thickness(0, 8, 0, 0);
            var pop = new System.Windows.Controls.Primitives.Popup
            {
                PlacementTarget = gear, Placement = System.Windows.Controls.Primitives.PlacementMode.Left, HorizontalOffset = -8,
                StaysOpen = false, AllowsTransparency = true, Child = OptionsPanel()
            };
            gear.Click += (_, _) => { if (Environment.TickCount64 - _popClosedAt > 300) pop.IsOpen = !pop.IsOpen; };
            pop.Closed += (_, _) => _popClosedAt = Environment.TickCount64;
            corner.Children.Add(gear);
            corner.Children.Add(pop);
            _options = pop;
            SetColumn(corner, 1);
            body.Children.Add(corner);
            _cardBar = new CardControls(this) { Margin = new Thickness(18, 0, 0, 26), Visibility = Visibility.Collapsed }; // clear of the card's round corner
            Children.Insert(Children.IndexOf(all), _cardBar);
            // with a look on, the look fills the card (scaled down) with the card's own controls over it; with the list, the card's song column
            _cardLayers = () =>
            {
                // a narrow card: the words alone. (A closed card measures 0 wide: that's not narrow, so go by the width it's given.)
                double width = ActualWidth > 0 ? ActualWidth : double.IsNaN(Width) ? 1000 : Width;
                bool tight = width < 440;
                bool look = _active != null;
                _cardBar.Visibility = look ? Visibility.Visible : Visibility.Collapsed;
                if (_active != null) foreach (var c in _active.Controls) c.Visibility = Visibility.Collapsed;
                songBox.Visibility = tight || look ? Visibility.Collapsed : Visibility.Visible;
                body.ColumnDefinitions[0].Width = new GridLength(tight || look ? 0 : side);
                _scroll.Margin = _say.Margin = new Thickness(tight ? 0 : 28, 0, 34, 0);
            };
            IsVisibleChanged += (_, _) => { if (IsVisible) _cardLayers(); }; // the look may have changed while the card was closed
            SizeChanged += (_, _) =>
            {
                Clip = new RectangleGeometry(new Rect(RenderSize), 19, 19); // the card's corners
                _cardLayers();
            };
        }
        Children.Add(_by);
        // a look is laid out as if on a laptop screen, then scaled to whatever space it has
        _stage.SizeChanged += (_, _) => ScaleLook();
        _look = Enum.TryParse<LookKind>(AppPrefs.GetText("lyricsLook", "List"), out var k) && Enum.IsDefined(k) ? k : LookKind.List;
        UseLook(_look, remember: false);
        LookPicked += picked => { if (picked != _look) UseLook(picked, remember: false); };
        LooksTweaked += () => { ReadLookPrefs(); _active?.OptionsChanged(); ShowLookButtons(); };
    }

    Action? _cardLayers;

    void ScaleLook()
    {
        double w = _stage.ActualWidth, h = _stage.ActualHeight;
        if (_active == null || w <= 0 || h <= 0) return;
        // in the card, never so small that the words turn to specks
        double k = Math.Clamp(Math.Min(w / 1280, h / 780), _small ? 0.62 : 0.3, 3);
        if (Math.Abs(k - LookScale) > 0.001 || _active.LayoutTransform is not ScaleTransform)
        {
            LookScale = k;
            _active.LayoutTransform = new ScaleTransform(k, k);
            _active.Relayout();
        }
    }

    static TextBlock Small()
    {
        var t = new TextBlock { FontSize = 12 };
        t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular);
        return t;
    }

    internal static Button IconButton(string icon, string name, double size, double glyph, string style)
    {
        var b = new Button
        {
            Style = Theme.StyleOf(style), Width = size, Height = size, Padding = new Thickness(0), Tag = (size / 2).ToString(CultureInfo.InvariantCulture), ToolTip = name,
            Content = new LineIcon { Data = Geometry.Parse(icon), Width = glyph, Height = glyph }
        };
        AutomationProperties.SetName(b, name);
        return b;
    }

    // ------------------------------------------------------------------ looks

    /// <summary>The bar on the right: back to the card, the four looks and their options.</summary>
    Border MakeRail(Button other, out System.Windows.Controls.Primitives.Popup options)
    {
        var stack = new StackPanel();
        // one way out (back to the card; Esc closes): a cross beside it would do the same
        other.Style = Theme.StyleOf("BtnQuiet");
        other.Width = other.Height = 40;
        other.Tag = "20";
        other.Padding = new Thickness(0);
        other.Margin = new Thickness(0, 0, 0, 10);
        ((LineIcon)other.Content).Width = ((LineIcon)other.Content).Height = 15;
        stack.Children.Add(other);
        foreach (var (kind, name, icon) in Looks)
        {
            int n = _lookButtons.Count + 1;
            var b = IconButton(icon, name + " (" + n + ")", 40, 16, "BtnQuiet");
            AutomationProperties.SetName(b, name.Split(':')[0] + " look");
            b.Margin = new Thickness(0, 0, 0, 4);
            b.Click += (_, _) => UseLook(kind);
            _lookButtons.Add((kind, b));
            stack.Children.Add(b);
        }
        var gear = IconButton("M4 7h9 M17 7h3 M4 17h3 M11 17h9 M15 4.5v5 M9 14.5v5", "Options for the looks", 40, 16, "BtnQuiet");
        gear.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(gear);
        ShowLookButtons();

        options = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = gear, Placement = System.Windows.Controls.Primitives.PlacementMode.Left, HorizontalOffset = -12,
            StaysOpen = false, AllowsTransparency = true, Child = OptionsPanel()
        };
        var pop = options;
        gear.Click += (_, _) => { if (Environment.TickCount64 - _popClosedAt > 300) pop.IsOpen = !pop.IsOpen; };
        pop.Closed += (_, _) => { _popClosedAt = Environment.TickCount64; Wake(); };
        stack.Children.Add(pop);

        var rail = new Border
        {
            Child = stack, CornerRadius = new CornerRadius(24), Padding = new Thickness(4, 6, 4, 6), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 22, 0)
        };
        rail.SetResourceReference(Border.BackgroundProperty, "Tile");
        rail.SetResourceReference(Border.BorderBrushProperty, "Line");
        AutomationProperties.SetName(rail, "Lyrics looks");
        return rail;
    }

    FrameworkElement OptionsPanel()
    {
        var p = new StackPanel { Width = 284 };
        var head = new DotText { Text = "LOOKS", Dot = 2, Margin = new Thickness(2, 0, 0, 14) };
        p.Children.Add(head);

        // which look (all the ones on the bar), here too so the small card can switch
        Label("Look");
        var looks = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var (kind, name, _) in Looks)
        {
            var r = new RadioButton { Content = name.Split(':')[0], GroupName = "lyrics-look-" + GetHashCode(), Style = Theme.StyleOf("Pill"), IsChecked = kind == _look, Margin = new Thickness(0, 0, 2, 4) };
            r.Checked += (_, _) => { if (_look != kind) UseLook(kind); };
            _lookPills.Add((kind, r));
            looks.Children.Add(r);
        }
        p.Children.Add(looks);

        // colour: the cover's, red, white, or one you pick
        Label("Colour");
        var colours = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        var picker = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        string nowColour = AppPrefs.GetText("lyricsColour", "cover");
        foreach (var (key, name) in new[] { ("cover", "Cover"), ("red", "Red"), ("white", "White"), ("custom", "Custom") })
        {
            var r = new RadioButton { Content = name, GroupName = "lyrics-colour", Style = Theme.StyleOf("Pill"), IsChecked = key == nowColour, Margin = new Thickness(0, 0, 2, 0) };
            r.Checked += (_, _) =>
            {
                AppPrefs.SetText("lyricsColour", key);
                picker.Visibility = key == "custom" ? Visibility.Visible : Visibility.Collapsed;
                Tweaked();
            };
            colours.Children.Add(r);
        }
        p.Children.Add(colours);
        picker.Visibility = nowColour == "custom" ? Visibility.Visible : Visibility.Collapsed;
        var swatches = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        var hue = new HueStrip { Height = 22, Margin = new Thickness(2, 0, 2, 0) };
        void Pick(Color c, bool fromStrip)
        {
            AppPrefs.SetText("lyricsCustom", $"#{c.R:X2}{c.G:X2}{c.B:X2}");
            if (!fromStrip) hue.Show(c);
            Tweaked();
        }
        foreach (var hex in new[] { "#EB2F37", "#FF7A1A", "#FFC83D", "#3DD68C", "#2EC4D6", "#5B8CFF", "#9B6BFF", "#FF5FB4" })
        {
            var c = ParseColour(hex)!.Value;
            var sw = new Button { Width = 26, Height = 26, Margin = new Thickness(0, 0, 8, 8), Tag = "13", Padding = new Thickness(0), Style = Theme.StyleOf("Btn"), Background = new SolidColorBrush(c), BorderThickness = new Thickness(0), ToolTip = hex };
            AutomationProperties.SetName(sw, "Colour " + hex);
            sw.Click += (_, _) => Pick(c, false);
            swatches.Children.Add(sw);
        }
        picker.Children.Add(swatches);
        hue.Show(ParseColour(AppPrefs.GetText("lyricsCustom", "#5B8CFF")) ?? _custom);
        hue.Picked += c => Pick(c, true);
        picker.Children.Add(hue);
        p.Children.Add(picker);

        // the edges' glow: as faint or as strong as you like
        var glowHead = new DockPanel { LastChildFill = false };
        var glowLabel = Label("Edge glow", glowHead);
        var glowValue = new TextBlock { FontSize = 12 };
        glowValue.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
        DockPanel.SetDock(glowValue, Dock.Right);
        glowHead.Children.Add(glowValue);
        p.Children.Add(glowHead);
        var glow = new DotBar { Margin = new Thickness(0, 0, 0, 14) };
        AutomationProperties.SetName(glow, "Edge glow");
        void ShowGlow(double f) { glow.Set(f); glowValue.Text = f < 0.005 ? "Off" : Math.Round(f * 100) + "%"; }
        ShowGlow(_glow);
        glow.Picked += f =>
        {
            f = f < 0.03 ? 0 : f; // the far left: off
            AppPrefs.SetText("lyricsGlow", ((int)Math.Round(f * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture));
            ShowGlow(f);
            Tweaked();
        };
        p.Children.Add(glow);

        Label("Motion");
        var motion = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
        string nowMotion = AppPrefs.GetText("lyricsMotion", "full");
        foreach (var (key, name) in new[] { ("full", "Full"), ("calm", "Calm") })
        {
            var r = new RadioButton { Content = name, GroupName = "lyrics-motion", Style = Theme.StyleOf("Pill"), IsChecked = key == nowMotion, Margin = new Thickness(0, 0, 4, 0) };
            r.Checked += (_, _) => { AppPrefs.SetText("lyricsMotion", key); Tweaked(); };
            motion.Children.Add(r);
        }
        p.Children.Add(motion);

        var note = new TextBlock { Text = "Click any word to play from there. Orbit's rays follow the sound coming out of this laptop; music playing only on the phone's own speaker gets a gentler pulse.", FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 2, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "Ink3");
        p.Children.Add(note);
        var box = new Border { Child = p, CornerRadius = new CornerRadius(18), Padding = new Thickness(16, 16, 16, 14), BorderThickness = new Thickness(1), Margin = new Thickness(12) };
        box.SetResourceReference(Border.BackgroundProperty, "Tile");
        box.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
        box.Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35, Color = Colors.Black };
        return box;

        TextBlock Label(string text, Panel? into = null)
        {
            var t = new TextBlock { Text = text, FontSize = 12, Margin = new Thickness(2, 0, 0, 6) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
            (into ?? p).Children.Add(t);
            return t;
        }
    }

    /// <summary>Every look: its name (first word is what it's called) and its icon on the bar.</summary>
    internal static readonly (LookKind Kind, string Name, string Icon)[] Looks =
    {
        // List: lines of words, each with its dot
        (LookKind.List, "List: every line, scrolling with the song", "M9 6h11 M9 12h11 M9 18h7 M4.5 6h.01 M4.5 12h.01 M4.5 18h.01"),
        // Stage: a small word above, the big one, the next on its tag
        (LookKind.Stage, "Stage: the song a word at a time", "M10 3.5h4 M5 9.5h14 M5 12.5h14 M8.5 17h7a1.5 1.5 0 0 1 0 3h-7a1.5 1.5 0 0 1 0-3z"),
        // Glow: the cover, with light at the screen's corners
        (LookKind.Glow, "Glow: the cover, its light round the edges", "M8.5 8.5h7v7h-7z M3 7.5V5a2 2 0 0 1 2-2h2.5 M16.5 3H19a2 2 0 0 1 2 2v2.5 M21 16.5V19a2 2 0 0 1-2 2h-2.5 M7.5 21H5a2 2 0 0 1-2-2v-2.5"),
        // Orbit: a disc with rays of sound round it
        (LookKind.Orbit, "Orbit: the cover turning in a burst of sound", "M12 8.5a3.5 3.5 0 1 0 0 7 3.5 3.5 0 0 0 0-7z M12 2.5v2.5 M12 19v2.5 M2.5 12H5 M19 12h2.5 M5.3 5.3l1.6 1.6 M17.1 17.1l1.6 1.6 M5.3 18.7l1.6-1.6 M17.1 6.9l1.6-1.6"),
        // Dots: a grid of dots, some lit
        (LookKind.Dots, "Dots: the line on an LED panel", "M5 6h.01 M9.5 6h.01 M14.5 6h.01 M19 6h.01 M5 12h.01 M9.5 12h.01 M14.5 12h.01 M19 12h.01 M5 18h.01 M9.5 18h.01 M14.5 18h.01 M19 18h.01 M7 8.5v7 M12 8.5v7 M17 8.5v7"),
        // Clock: a clock face over a line
        (LookKind.Clock, "Clock: a big clock, the line beneath", "M12 3a7 7 0 1 0 0 14 7 7 0 0 0 0-14z M12 6.5V10l2.5 1.5 M6 21h12")
    };

    /// <summary>Only the looks chosen in Settings get a button.</summary>
    void ShowLookButtons()
    {
        var on = Shown();
        foreach (var (k, b) in _lookButtons) b.Visibility = on.Contains(k) ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (k, r) in _lookPills) r.Visibility = on.Contains(k) ? Visibility.Visible : Visibility.Collapsed;
        // a look taken off the bar while in use: back to the list
        if (!on.Contains(_look) && _all != null) UseLook(LookKind.List, remember: !_small);
    }

    readonly List<(LookKind Kind, RadioButton Pill)> _lookPills = new();

    /// <summary>Which looks are on the bar (chosen in Settings); List always is.</summary>
    internal static HashSet<LookKind> Shown()
    {
        var all = Looks.Select(l => l.Kind).ToHashSet();
        string saved = AppPrefs.GetText("lyricsLooksShown", "");
        if (saved.Length == 0) return all;
        var got = saved.Split(',').Select(x => Enum.TryParse<LookKind>(x, out var k) ? k : (LookKind?)null).Where(k => k != null && all.Contains(k.Value)).Select(k => k!.Value).ToHashSet();
        got.Add(LookKind.List);
        return got;
    }

    internal static void SetShown(IEnumerable<LookKind> kinds)
    {
        AppPrefs.SetText("lyricsLooksShown", string.Join(",", kinds.Append(LookKind.List).Distinct()));
        Tweaked();
    }

    /// <summary>Switches look; remembered for next time.</summary>
    internal void UseLook(LookKind kind, bool remember = true)
    {
        if (_all == null) return;
        if (remember) AppPrefs.SetText("lyricsLook", kind.ToString());
        if (_active != null && kind == _look && _stage.Children.Contains(_active)) return;
        _look = kind;
        _active?.Shown(false);
        _stage.Children.Clear();
        _active = null;
        bool list = kind == LookKind.List;
        // the looks are always dark, like a stage; the list follows the app's light or dark
        if (list) Resources.MergedDictionaries.Remove(DarkColours);
        else if (!Resources.MergedDictionaries.Contains(DarkColours)) Resources.MergedDictionaries.Add(DarkColours);
        foreach (var l in _listLayers) l.Visibility = list ? Visibility.Visible : Visibility.Collapsed;
        _stage.Visibility = list ? Visibility.Collapsed : Visibility.Visible;
        if (list)
        {
            _active = null;
            foreach (var r in _rows) r.Show(-1);
            _now = -2;
            _follow = double.NaN;
            Pad();
        }
        else
        {
            if (!_made.TryGetValue(kind, out var look))
            {
                _made[kind] = look = kind switch
                {
                    LookKind.Stage => new StageLook(this), LookKind.Glow => new GlowLook(this), LookKind.Orbit => new OrbitLook(this),
                    LookKind.Dots => new DotsLook(this), _ => new ClockLook(this)
                };
            }
            _active = look;
            _stage.Children.Add(look);
            LookScale = 0;
            ScaleLook();
            look.Relayout();
            look.SongChanged();
            look.CoverChanged();
            TellLook();
            look.LyricsChanged();
            if (IsOpen) look.Shown(true);
        }
        foreach (var (k, r) in _lookPills) r.IsChecked = k == kind;
        foreach (var (k, b) in _lookButtons)
        {
            b.Style = Theme.StyleOf(k == kind ? "BtnInk" : "BtnQuiet");
            b.Width = b.Height = 40;
            b.Tag = "20";
            b.Padding = new Thickness(0);
        }
        ShowChrome(true);
        Wake();
        _cardLayers?.Invoke();
        if (IsOpen && !_small && !IsKeyboardFocusWithin) Focus(); // the focused button may have gone with the old look
        if (remember) LookPicked?.Invoke(kind);
    }

    void Wake()
    {
        _restAt = Environment.TickCount64 + 2600;
        if (_chromeHidden) ShowChrome(true);
    }

    void ShowChrome(bool on)
    {
        _chromeHidden = !on;
        Cursor = on ? null : Cursors.None;
        var those = new List<UIElement>();
        if (_rail != null) those.Add(_rail);
        if (_active != null) those.AddRange(_active.Hideable);
        foreach (var e in those)
        {
            if (Theme.Motion) e.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(on ? 160 : 600)));
            else { e.BeginAnimation(OpacityProperty, null); e.Opacity = on ? 1 : 0; }
        }
    }

    // what the looks read
    internal string Title => _title;
    internal string Artist => _artist;
    internal bool Playing => _playing;
    internal bool CanSeek => _canSeek;
    internal bool CanPrev => _canPrev;
    internal bool CanNext => _canNext;
    internal bool CanPause => _canPause;
    internal long Length => _length;
    internal double Position => _pos;
    internal Lyrics? Words => _lyrics;
    /// <summary>How much the look is scaled: it's laid out as if on a laptop screen, then shrunk into the card or grown to fill a big one.</summary>
    internal double LookScale { get; private set; } = 1;
    internal bool IsCard => _small;
    // the card's own controls, at a normal size, over whichever look it shows
    CardControls? _cardBar;
    /// <summary>The edge light's corners, in the look's own units (the card's are round).</summary>
    internal double EdgeCorner => _small ? 19 / Math.Max(0.1, LookScale) : 10;
    internal void SeekMs(long ms)
    {
        // a click that closed the options (or landed while they're open) isn't meant for the words underneath
        if (_options?.IsOpen == true || Environment.TickCount64 - _popClosedAt < 450) return;
        if (_canSeek && ms >= 0) GoTo(ms);
    }
    internal BitmapSource? CoverImage => _coverImg;
    internal BitmapSource? SoftCover => _softCover;
    internal bool EdgeLightOn => _glow > 0.005;
    /// <summary>How strong the edges glow, 0 to 1.</summary>
    internal double Glow => _glow;
    internal bool Moves => Theme.Motion && !_calm;
    internal Color Accent => _colour switch
    {
        "red" => Red,
        "white" => Color.FromRgb(0xF2, 0xF2, 0xF2),
        "custom" => _custom,
        _ => _coverAccent ?? Red
    };

    internal void Do(string cmd) { Wake(); Command?.Invoke(cmd); }

    internal System.Windows.Controls.Primitives.Popup? OptionsPopup => _options;

    internal void SeekTo(double fraction)
    {
        if (_canSeek && _length > 0) GoTo((long)(Math.Clamp(fraction, 0, 1) * _length));
    }

    /// <summary>The cover's most telling colour, made bright enough to glow; null for a grey cover.</summary>
    internal static Color? AccentOf(BitmapSource img)
    {
        try
        {
            if (img.PixelWidth < 2 || img.PixelHeight < 2) return null;
            BitmapSource src = img.Format == PixelFormats.Bgra32 || img.Format == PixelFormats.Pbgra32 ? img : new FormatConvertedBitmap(img, PixelFormats.Bgra32, null, 0);
            var small = new TransformedBitmap(src, new ScaleTransform(32.0 / src.PixelWidth, 32.0 / src.PixelHeight));
            int w = small.PixelWidth, h = small.PixelHeight;
            var px = new byte[w * h * 4];
            small.CopyPixels(px, w * 4, 0);
            double x = 0, y = 0, weights = 0, sats = 0;
            for (int i = 0; i + 3 < px.Length; i += 4)
            {
                double b = px[i] / 255.0, g = px[i + 1] / 255.0, r = px[i + 2] / 255.0;
                double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
                if (max < 0.16) continue; // shadows say little about colour
                double s = (max - min) / max;
                if (s < 0.12) continue;
                double hue = max == min ? 0 : max == r ? (g - b) / (max - min) : max == g ? 2 + (b - r) / (max - min) : 4 + (r - g) / (max - min);
                hue *= Math.PI / 3;
                double weight = s * s * max;
                x += Math.Cos(hue) * weight; y += Math.Sin(hue) * weight;
                weights += weight; sats += s * weight;
            }
            if (weights < w * h * 0.012 || Math.Sqrt(x * x + y * y) < weights * 0.25) return null; // grey, or every colour at once
            double hh = Math.Atan2(y, x) / (Math.PI / 3);
            if (hh < 0) hh += 6;
            double sat = Math.Clamp(sats / weights * 1.1, 0.5, 0.9), v = 0.98;
            double c = v * sat, xx = c * (1 - Math.Abs(hh % 2 - 1)), m = v - c;
            var (rr, gg, bb) = (int)hh switch { 0 => (c, xx, 0.0), 1 => (xx, c, 0.0), 2 => (0.0, c, xx), 3 => (0.0, xx, c), 4 => (xx, 0.0, c), _ => (c, 0.0, xx) };
            return Color.FromRgb((byte)((rr + m) * 255), (byte)((gg + m) * 255), (byte)((bb + m) * 255));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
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
        _canPrev = canPrev; _canNext = canNext; _canPause = canPause;
        _prev.IsEnabled = canPrev; _next.IsEnabled = canNext; _play.IsEnabled = canPause;
        _playIcon.Data = Geometry.Parse(playing ? "M7 4h3v16H7z M14 4h3v16h-3z" : "M6 4l14 8-14 8z");
        _play.ToolTip = playing ? "Pause" : "Play";
        AutomationProperties.SetName(_play, playing ? "Pause" : "Play");
        _bar.IsEnabled = _canSeek;
        _bar.Visibility = _timeNow.Visibility = _timeLeft.Visibility = length > 0 && position >= 0 ? Visibility.Visible : Visibility.Collapsed;
        _active?.SongChanged();
        _cardBar?.Update();
        if (IsOpen && _shown != Key) Load();
    }

    public void Cover(BitmapSource? img)
    {
        _cover.Background = img == null ? null : new ImageBrush(img) { Stretch = Stretch.UniformToFill };
        _noCover.Visibility = img == null ? Visibility.Visible : Visibility.Collapsed;
        _wash.Background = img == null ? null : new ImageBrush(Soft(img, 160, 100, 18)) { Stretch = Stretch.UniformToFill };
        _coverImg = img;
        _softCover = img == null ? null : Soft(img, 120, 120, 9);
        _coverAccent = img == null ? null : AccentOf(img);
        _active?.CoverChanged();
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
        _active?.Shown(true);
        Wake();
        if (_small) _close.Focus(); else Focus();
        _keysMoved = false;
        if (_shown != Key || _lyrics == null) Load(); else { foreach (var r in _rows) r.Show(-1); _now = -2; _follow = double.NaN; }
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        CompositionTarget.Rendering -= Frame;
        if (_full != null) FullScreen(false);
        _asking?.Cancel();
        _active?.Shown(false);
        if (_options != null) _options.IsOpen = false;
        ShowChrome(true);
        BeginAnimation(OpacityProperty, null);
        Visibility = Visibility.Collapsed;
        _page.Background = null;
        Closed?.Invoke();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        _keyAt = Environment.TickCount64;
        if (e.Key is System.Windows.Input.Key.Tab or System.Windows.Input.Key.Left or System.Windows.Input.Key.Right or System.Windows.Input.Key.Up or System.Windows.Input.Key.Down) _keysMoved = true;
        Wake();
        if (e.Key == Key_Escape)
        {
            if (_options?.IsOpen == true) _options.IsOpen = false;
            else if (_full != null) FullScreen(false); // Esc leaves full screen before it closes anything
            else Close();
            e.Handled = true;
        }
        else if (!_small && e.Key == System.Windows.Input.Key.F11)
        {
            FullScreen(_full == null);
            e.Handled = true;
        }
        else if (!_small && Keyboard.Modifiers == ModifierKeys.None && LookForKey(e.Key) is { } look && Shown().Contains(look)) { UseLook(look); e.Handled = true; }
        else if (!_small && e.Key == System.Windows.Input.Key.Space && Keyboard.Modifiers == ModifierKeys.None
            && !(_keysMoved && Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase) && _canPause)
        {
            Do("play_pause");
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // full screen (F11): how the window was, to put it back
    (WindowStyle Style, WindowState State, ResizeMode Resize)? _full;

    void FullScreen(bool on)
    {
        if (Window.GetWindow(this) is not { } w) return;
        if (on && _full == null)
        {
            _full = (w.WindowStyle, w.WindowState, w.ResizeMode);
            w.WindowStyle = WindowStyle.None;
            w.ResizeMode = ResizeMode.NoResize;
            if (w.WindowState == WindowState.Maximized) w.WindowState = WindowState.Normal; // maximised again below, over the taskbar this time
            w.WindowState = WindowState.Maximized;
        }
        else if (!on && _full is { } was)
        {
            _full = null;
            w.WindowState = WindowState.Normal;
            w.WindowStyle = was.Style;
            w.ResizeMode = was.Resize;
            w.WindowState = was.State;
        }
    }

    static LookKind? LookForKey(System.Windows.Input.Key k) => k switch
    {
        System.Windows.Input.Key.D1 or System.Windows.Input.Key.NumPad1 => LookKind.List,
        System.Windows.Input.Key.D2 or System.Windows.Input.Key.NumPad2 => LookKind.Stage,
        System.Windows.Input.Key.D3 or System.Windows.Input.Key.NumPad3 => LookKind.Glow,
        System.Windows.Input.Key.D4 or System.Windows.Input.Key.NumPad4 => LookKind.Orbit,
        System.Windows.Input.Key.D5 or System.Windows.Input.Key.NumPad5 => LookKind.Dots,
        System.Windows.Input.Key.D6 or System.Windows.Input.Key.NumPad6 => LookKind.Clock,
        _ => null
    };

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        _keysMoved = false;
        Wake();
        base.OnPreviewMouseDown(e);
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        // WPF also says the mouse moved when only the picture under it did: count real moves only
        var p = e.GetPosition(this);
        if (double.IsNaN(_mouseAt.X) || Math.Abs(p.X - _mouseAt.X) + Math.Abs(p.Y - _mouseAt.Y) > 3) { _mouseAt = p; Wake(); }
        base.OnPreviewMouseMove(e);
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
        _noteNow = s; _noteRetry = retry;
        TellLook();
    }

    void TellLook()
    {
        if (_active == null) return;
        if (_noteRetry) _active.Say(_noteNow, "Try again", Load);
        else _active.Say(_noteNow);
    }

    void Fill()
    {
        _lines.Children.Clear();
        _rows.Clear();
        _now = -2;
        _follow = double.NaN;
        _hands = 0;
        _scroll.ScrollToVerticalOffset(0);
        _active?.LyricsChanged();
        ShowCredit();
        if (_lyrics == null) return;
        bool timed = _lyrics.Timed && _pos >= 0;
        foreach (var l in _lyrics.Lines)
        {
            var row = new LyricLine(l, timed, _small) { Opacity = timed ? 0.34 : 0.85 };
            if (timed && _canSeek)
            {
                row.Cursor = Cursors.Hand;
                row.MouseLeftButtonUp += (_, _) => SeekMs(l.Start);
            }
            _rows.Add(row);
            _lines.Children.Add(row);
        }
        Pad();
    }

    void ShowCredit()
    {
        _by.Inlines.Clear();
        if (_lyrics?.From is not { } c) return;
        _by.Inlines.Add("Lyrics from ");
        _by.Inlines.Add(LinkTo(c.Name, c.Url));
        if (c.Who.Length == 0) return;
        _by.Inlines.Add(" · submitted by ");
        if (c.WhoUrl.Length > 0) _by.Inlines.Add(LinkTo(c.Who, c.WhoUrl));
        else _by.Inlines.Add(c.Who);
    }

    static System.Windows.Documents.Hyperlink LinkTo(string text, string url)
    {
        var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(text)) { ToolTip = url };
        h.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink2");
        h.Click += (_, _) => LinkOpen.Open(url);
        return h;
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
        if (_active != null)
        {
            _active.Tick(now, dt);
            _cardBar?.Tick(now);
            // the controls step aside while the song plays and the mouse rests (and keys aren't moving round them)
            if (_small) return;
            bool keys = Environment.TickCount64 - _keyAt < 10000;
            bool rest = Environment.TickCount64 > _restAt && _playing && _options?.IsOpen != true
                && _rail?.IsMouseOver != true && !(keys && _rail?.IsKeyboardFocusWithin == true)
                && !_active.Hideable.Any(h => h.IsMouseOver || (keys && h.IsKeyboardFocusWithin));
            if (rest != _chromeHidden) ShowChrome(!rest);
            return;
        }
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
    internal sealed class DotVeil : FrameworkElement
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

        /// <summary>How far an arrow key moves it, of the whole.</summary>
        public double KeyStep = 0.05;
        public double At => _at;

        public DotBar()
        {
            Height = 22;
            Cursor = Cursors.Hand;
            Focusable = true;
            FocusVisualStyle = Theme.StyleOf("FocusRing");
            AutomationProperties.SetName(this, "Position in the song");
            IsEnabledChanged += (_, _) => Cursor = IsEnabled ? Cursors.Hand : Cursors.Arrow;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            double to = e.Key switch { System.Windows.Input.Key.Left or System.Windows.Input.Key.Down => _at - KeyStep, System.Windows.Input.Key.Right or System.Windows.Input.Key.Up => _at + KeyStep, System.Windows.Input.Key.Home => 0, System.Windows.Input.Key.End => 1, _ => double.NaN };
            if (double.IsNaN(to)) { base.OnKeyDown(e); return; }
            e.Handled = true;
            Pick(to);
        }

        internal void Pick(double f) { Set(f); Picked?.Invoke(_at); }

        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new BarPeer(this);

        /// <summary>A slider to screen readers, in percent.</summary>
        sealed class BarPeer(DotBar b) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(b), System.Windows.Automation.Provider.IRangeValueProvider
        {
            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Slider;
            public override object? GetPattern(System.Windows.Automation.Peers.PatternInterface p) => p == System.Windows.Automation.Peers.PatternInterface.RangeValue ? this : base.GetPattern(p);
            public double Value => Math.Round(b.At * 100);
            public double Minimum => 0;
            public double Maximum => 100;
            public double SmallChange => b.KeyStep * 100;
            public double LargeChange => b.KeyStep * 200;
            public bool IsReadOnly => !b.IsEnabled;
            public void SetValue(double v) => b.Pick(Math.Clamp(v, 0, 100) / 100);
        }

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
