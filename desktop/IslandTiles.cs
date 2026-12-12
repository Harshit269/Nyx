using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using ShapePath = System.Windows.Shapes.Path;

namespace PhoneBridge;

/// <summary>The island's line icons: the app's own where it has one, the rest in the same style (Feather, MIT).</summary>
public static class IslandIcons
{
    static readonly Dictionary<string, string> Own = new()
    {
        ["timer"] = "M12,22 A8,8 0 1 0 12,6 A8,8 0 1 0 12,22 Z M12,10 V14 L14.5,16 M9.5,2 H14.5",
        ["clip"] = "M16,4 H18 A2,2 0 0 1 20,6 V20 A2,2 0 0 1 18,22 H6 A2,2 0 0 1 4,20 V6 A2,2 0 0 1 6,4 H8 M9,2 H15 V6 H9 Z",
        ["note"] = "M14,2 H6 A2,2 0 0 0 4,4 V20 A2,2 0 0 0 6,22 H18 A2,2 0 0 0 20,20 V8 Z M14,2 V8 H20 M16,13 H8 M16,17 H8 M10,9 H8",
        ["cpu"] = "M6,4 H18 A2,2 0 0 1 20,6 V18 A2,2 0 0 1 18,20 H6 A2,2 0 0 1 4,18 V6 A2,2 0 0 1 6,4 Z M9,9 H15 V15 H9 Z M9,1 V4 M15,1 V4 M9,20 V23 M15,20 V23 M20,9 H23 M20,14 H23 M1,9 H4 M1,14 H4",
        ["calendar"] = "M5,4 H19 A2,2 0 0 1 21,6 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 V6 A2,2 0 0 1 5,4 Z M16,2 V6 M8,2 V6 M3,10 H21",
        ["volume"] = "M11,5 L6,9 H2 V15 H6 L11,19 Z M19.07,4.93 A10,10 0 0 1 19.07,19.07 M15.54,8.46 A5,5 0 0 1 15.54,15.54",
        ["muted"] = "M11,5 L6,9 H2 V15 H6 L11,19 Z M23,9 L17,15 M17,9 L23,15",
        ["crop"] = "M6.13,1 L6,16 A2,2 0 0 0 8,18 H23 M1,6.13 L16,6 A2,2 0 0 1 18,8 V23",
        ["lock"] = "M5,11 H19 A2,2 0 0 1 21,13 V20 A2,2 0 0 1 19,22 H5 A2,2 0 0 1 3,20 V13 A2,2 0 0 1 5,11 Z M7,11 V7 A5,5 0 0 1 17,7 V11",
        ["mic"] = "M12,1 A3,3 0 0 0 9,4 V12 A3,3 0 0 0 15,12 V4 A3,3 0 0 0 12,1 Z M19,10 V12 A7,7 0 0 1 5,12 V10 M12,19 V23 M8,23 H16",
        ["resize"] = "M15,3 H21 V9 M9,21 H3 V15 M21,3 L14,10 M3,21 L10,14",
        ["out"] = "M18,13 V19 A2,2 0 0 1 16,21 H5 A2,2 0 0 1 3,19 V8 A2,2 0 0 1 5,6 H11 M15,3 H21 V9 M10,14 L21,3",
        ["chevl"] = "M15,18 L9,12 L15,6",
        ["chevr"] = "M9,18 L15,12 L9,6",
        ["reset"] = "M1,4 V10 H7 M3.51,15 A9,9 0 1 0 5.64,5.64 L1,10",
        ["minus"] = "M5,12 H19",
        ["eye"] = "M1,12 C1,12 5,4 12,4 C19,4 23,12 23,12 C23,12 19,20 12,20 C5,20 1,12 1,12 Z M12,15 A3,3 0 1 0 12,9 A3,3 0 1 0 12,15 Z",
        ["eyeoff"] = "M17.94,17.94 A10.07,10.07 0 0 1 12,20 C5,20 1,12 1,12 A18.45,18.45 0 0 1 6.06,6.06 M9.9,4.24 A9.12,9.12 0 0 1 12,4 C19,4 23,12 23,12 A18.5,18.5 0 0 1 20.84,15.19 M14.12,14.12 A3,3 0 1 1 9.88,9.88 M1,1 L23,23",
    };

    static readonly Dictionary<string, string> App = new()
    {
        ["music"] = "IconMusic", ["clock"] = "IconClock", ["phone"] = "IconSmartphone", ["moon"] = "IconMoon",
        ["bell"] = "IconBell", ["send"] = "IconSend", ["monitor"] = "IconMonitor", ["grid"] = "IconGrid",
        ["folder"] = "IconFolder", ["pencil"] = "IconPencil", ["settings"] = "IconSettings", ["plus"] = "IconPlus",
        ["back"] = "IconBack", ["close"] = "IconClose", ["trash"] = "IconTrash", ["battery"] = "IconBattery",
        ["check"] = "IconCheck", ["search"] = "IconSearch", ["refresh"] = "IconRefresh",
    };

    static readonly Dictionary<string, Geometry> Made = new();

    public static Geometry Geo(string name)
    {
        if (App.TryGetValue(name, out var key)) return Theme.Geo(key);
        if (Made.TryGetValue(name, out var g)) return g;
        g = Geometry.Parse(Own.TryGetValue(name, out var d) ? d : Own["clip"]);
        g.Freeze();
        return Made[name] = g;
    }

    public static LineIcon Icon(string name, double size = 18) => new() { Data = Geo(name), Width = size, Height = size };

    // filled marks for the music controls
    public static ShapePath Fill(string what, double size)
    {
        string d = what switch
        {
            "play" => "M7,4.5 L19,12 L7,19.5 Z",
            "pause" => "M6,4 H10 V20 H6 Z M14,4 H18 V20 H14 Z",
            "next" => "M5,5 L14,12 L5,19 Z M16,5 H19 V19 H16 Z",
            _ => "M19,5 L10,12 L19,19 Z M5,5 H8 V19 H5 Z", // prev
        };
        var p = new ShapePath { Data = Geometry.Parse(d), Stretch = Stretch.Uniform, Width = size, Height = size, IsHitTestVisible = false };
        p.SetResourceReference(Shape.FillProperty, "Ink");
        return p;
    }

    // ------------------------------------------------------------------ app icons

    static readonly Dictionary<string, BitmapSource?> AppPics = new(StringComparer.OrdinalIgnoreCase);
    static Task? _loading;
    static long _loadedAt;

    /// <summary>Its icon from the Start menu (null until the list has been read once, then cached).</summary>
    public static BitmapSource? AppPic(string target)
    {
        lock (AppPics) if (AppPics.TryGetValue(target, out var p)) return p;
        // an app installed since: read them again (at most every ten minutes)
        if (_loading?.IsCompleted == true && Environment.TickCount64 - _loadedAt > 600_000) _loading = null;
        _loading ??= Task.Run(() =>
        {
            _loadedAt = Environment.TickCount64;
            foreach (var a in LaptopApps.List())
            {
                BitmapSource? pic = null;
                try
                {
                    if (a.Icon.Length > 0)
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.StreamSource = new MemoryStream(Convert.FromBase64String(a.Icon));
                        bmp.EndInit();
                        bmp.Freeze();
                        pic = bmp;
                    }
                }
                catch { }
                lock (AppPics) AppPics[a.Parsing] = pic;
            }
            Application.Current?.Dispatcher.InvokeAsync(() => AppsReady?.Invoke());
        });
        return null;
    }

    /// <summary>The app icons can be shown now.</summary>
    public static event Action? AppsReady;

    public static bool AppsLoaded => _loading?.IsCompleted == true;
}

/// <summary>A tile that shows something live; the board asks it to show the latest.</summary>
public interface IIslandLive { void Refresh(); }

/// <summary>Builds the island's tiles. Sizes come from the board (cell and gap), so the same tile fits the island and Settings.</summary>
public static class IslandTiles
{
    public const double Cell = 72, Gap = 8, Radius = 18;

    public static double Span(int cells) => cells * Cell + (cells - 1) * Gap;

    public static FrameworkElement Make(IslandLayout.Item it, Action<IslandLayout.Item> open)
    {
        double w = Span(it.W), h = Span(it.H);
        FrameworkElement t = it.Kind switch
        {
            "music" => new MusicTile(it.H > 1),
            "timer" => new TimerTile(it.H > 1),
            "clip" => new ClipTile(it.H > 1),
            "system" => new SystemTile(it.H > 1),
            "notes" => new NotesTile(it.H > 1),
            "calendar" => new CalendarTile(it.H > 1),
            "clock" => new ClockTile(it.H > 1),
            "phone" => new PhoneTile(it.H > 1),
            "app" => AppTile(it, open),
            "folder" => FolderTile(it, open),
            _ => ActionTile(it),
        };
        t.Width = w;
        t.Height = h;
        return t;
    }

    // ------------------------------------------------------------------ pieces

    public static Border Face(double pad = 12)
    {
        var b = new Border { CornerRadius = new CornerRadius(Radius), Padding = new Thickness(pad), BorderThickness = new Thickness(1), SnapsToDevicePixels = true, ClipToBounds = true };
        b.SetResourceReference(Border.BackgroundProperty, "Tile2");
        b.SetResourceReference(Border.BorderBrushProperty, "Line");
        return b;
    }

    public static TextBlock Text(string s, double size = 12, string ink = "Ink", FontWeight? weight = null)
    {
        var t = new TextBlock { Text = s, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = weight ?? FontWeights.Normal };
        t.SetResourceReference(TextBlock.ForegroundProperty, ink);
        return t;
    }

    /// <summary>A small label over a tile: icon and name, quiet.</summary>
    public static StackPanel Label(string icon, string name)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal };
        var i = IslandIcons.Icon(icon, 13);
        i.SetResourceReference(TextElement.ForegroundProperty, "Ink3");
        s.Children.Add(i);
        var t = Text(name, 11, "Ink3", FontWeights.SemiBold);
        t.Margin = new Thickness(6, 0, 0, 0);
        t.VerticalAlignment = VerticalAlignment.Center;
        s.Children.Add(t);
        return s;
    }

    /// <summary>A round button inside a tile.</summary>
    public static Button Round(UIElement content, Action click, string tip, double size = 30, bool ink = false)
    {
        var b = new Button { Width = size, Height = size, Padding = new Thickness(0), Tag = size / 2, Content = content, ToolTip = tip, Focusable = true };
        AutomationName(b, tip);
        if (ink)
        {
            b.SetResourceReference(Control.BackgroundProperty, "Ink");
            b.SetResourceReference(Control.BorderBrushProperty, "Ink");
        }
        else
        {
            b.SetResourceReference(Control.BackgroundProperty, "Clear");
            b.SetResourceReference(Control.BorderBrushProperty, "Clear");
        }
        b.Click += (_, _) => click();
        return b;
    }

    public static Button RoundIcon(string icon, Action click, string tip, double size = 30, double glyph = 15)
    {
        var i = IslandIcons.Icon(icon, glyph);
        i.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        return Round(i, click, tip, size);
    }

    static void AutomationName(DependencyObject d, string name) => System.Windows.Automation.AutomationProperties.SetName(d, name);

    /// <summary>A thin bar, filled from the left.</summary>
    public static Grid Bar(double height = 4)
    {
        var g = new Grid { Height = height };
        var track = new Border { CornerRadius = new CornerRadius(height / 2) };
        track.SetResourceReference(Border.BackgroundProperty, "DotOff");
        var fill = new Border { CornerRadius = new CornerRadius(height / 2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        fill.SetResourceReference(Border.BackgroundProperty, "Ink");
        g.Children.Add(track);
        g.Children.Add(fill);
        return g;
    }

    public static void SetBar(Grid bar, double fraction, string ink = "Ink")
    {
        if (bar.Children[1] is not Border fill) return;
        fill.SetResourceReference(Border.BackgroundProperty, ink);
        void Size() => fill.Width = Math.Max(0, bar.ActualWidth * Math.Clamp(fraction, 0, 1));
        if (bar.ActualWidth > 0) Size(); // otherwise it's sized when it's laid out (OnBarSize)
        bar.SizeChanged -= OnBarSize;
        bar.SizeChanged += OnBarSize;
        bar.Tag = fraction;
    }

    static void OnBarSize(object s, SizeChangedEventArgs e)
    {
        if (s is Grid g && g.Children[1] is Border fill && g.Tag is double f) fill.Width = Math.Max(0, g.ActualWidth * Math.Clamp(f, 0, 1));
    }

    // ------------------------------------------------------------------ one-tap tiles

    static Button Tap(string icon, string name, string tip, Action click, ImageSource? pic = null)
    {
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (pic != null) stack.Children.Add(new Image { Source = pic, Width = 30, Height = 30, HorizontalAlignment = HorizontalAlignment.Center });
        else
        {
            var i = IslandIcons.Icon(icon, 22);
            i.HorizontalAlignment = HorizontalAlignment.Center;
            i.SetResourceReference(TextElement.ForegroundProperty, "Ink");
            stack.Children.Add(i);
        }
        var t = Text(name, 10.5, "Ink2");
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.MaxWidth = Cell - 10;
        t.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(t);
        var b = new Button { Content = stack, Tag = Radius, Padding = new Thickness(0), ToolTip = tip, Height = double.NaN };
        AutomationName(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    static FrameworkElement ActionTile(IslandLayout.Item it)
    {
        var k = IslandLayout.Of(it.Kind)!;
        var b = new ActionButton(it.Kind, k);
        return b;
    }

    /// <summary>An action with a state it shows (mute, focus).</summary>
    sealed class ActionButton : ContentControl, IIslandLive
    {
        readonly string _kind;
        readonly IslandLayout.Kind _k;
        Button? _btn;

        public ActionButton(string kind, IslandLayout.Kind k)
        {
            _kind = kind;
            _k = k;
            Refresh();
        }

        public void Refresh()
        {
            bool on = _kind switch
            {
                "mute" => IslandData.Muted,
                "focus" => IslandData.FocusOn?.Invoke() == true,
                _ => false,
            };
            string icon = _kind == "mute" && on ? "muted" : _k.Icon;
            string name = _kind switch { "mute" => on ? "Muted" : "Sound", "focus" => on ? "Focus on" : "Focus", _ => _k.Name };
            string key = icon + "|" + name + "|" + on;
            if (_btn != null && (string?)_btn.DataContext == key) return;
            _btn = Tap(icon, name, _k.About, () => Run(_kind));
            _btn.DataContext = key;
            if (on)
            {
                _btn.SetResourceReference(Control.BackgroundProperty, "RedSoft");
                _btn.SetResourceReference(Control.BorderBrushProperty, "Red");
            }
            Content = _btn;
        }
    }

    public static void Run(string kind)
    {
        switch (kind)
        {
            case "mute":
                IslandData.ToggleMute();
                break;
            case "shot":
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-screenclip:") { UseShellExecute = true })?.Dispose(); }
                catch { IslandData.Peek("crop", "Couldn't open the snipping tool", red: true); }
                break;
            case "lock":
                LockWorkStation();
                break;
            default:
                IslandData.Act?.Invoke(kind);
                break;
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool LockWorkStation();

    static FrameworkElement AppTile(IslandLayout.Item it, Action<IslandLayout.Item> open)
    {
        var app = new IslandLayout.App(it.Name, it.Target);
        return new AppButton(app, () => IslandData.Open(app));
    }

    /// <summary>An app: its icon once the Start menu has been read.</summary>
    public sealed class AppButton : ContentControl
    {
        readonly IslandLayout.App _app;
        readonly Action _click;

        public AppButton(IslandLayout.App app, Action click)
        {
            _app = app;
            _click = click;
            Show();
            if (IslandIcons.AppPic(app.Target) == null && !IslandIcons.AppsLoaded)
            {
                void Ready() { IslandIcons.AppsReady -= Ready; Show(); }
                IslandIcons.AppsReady += Ready;
                Unloaded += (_, _) => IslandIcons.AppsReady -= Ready;
            }
        }

        void Show() => Content = Tap("grid", _app.Name, _app.Name, _click, IslandIcons.AppPic(_app.Target));
    }

    static FrameworkElement FolderTile(IslandLayout.Item it, Action<IslandLayout.Item> open) => new FolderButton(it, open);

    sealed class FolderButton : ContentControl
    {
        readonly IslandLayout.Item _it;
        readonly Action<IslandLayout.Item> _open;

        public FolderButton(IslandLayout.Item it, Action<IslandLayout.Item> open)
        {
            _it = it;
            _open = open;
            Show();
            if (!IslandIcons.AppsLoaded && it.Inside.Count > 0)
            {
                _ = IslandIcons.AppPic(it.Inside[0].Target);
                void Ready() { IslandIcons.AppsReady -= Ready; Show(); }
                IslandIcons.AppsReady += Ready;
                Unloaded += (_, _) => IslandIcons.AppsReady -= Ready;
            }
        }

        void Show()
        {
            var grid = new UniformGrid2(2, 14, 3);
            foreach (var a in _it.Inside.Take(4))
            {
                var pic = IslandIcons.AppPic(a.Target);
                if (pic != null) grid.Add(new Image { Source = pic, Width = 14, Height = 14 });
                else
                {
                    var dot = new Border { Width = 14, Height = 14, CornerRadius = new CornerRadius(4) };
                    dot.SetResourceReference(Border.BackgroundProperty, "LineStrong");
                    grid.Add(dot);
                }
            }
            var box = new Border { Width = 38, Height = 38, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Center, Child = grid.Panel };
            box.SetResourceReference(Border.BackgroundProperty, "Hover");
            if (_it.Inside.Count == 0)
            {
                var i = IslandIcons.Icon("folder", 18);
                i.SetResourceReference(TextElement.ForegroundProperty, "Ink2");
                box.Child = i;
                box.Padding = new Thickness(0);
            }
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(box);
            var t = Text(_it.Name, 10.5, "Ink2");
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.MaxWidth = Cell - 10;
            t.Margin = new Thickness(0, 5, 0, 0);
            stack.Children.Add(t);
            var b = new Button { Content = stack, Tag = Radius, Padding = new Thickness(0), Height = double.NaN, ToolTip = _it.Name + " · " + Count(_it.Inside.Count) };
            AutomationName(b, _it.Name + " folder");
            b.Click += (_, _) => _open(_it);
            Content = b;
        }

        static string Count(int n) => n == 0 ? "empty" : n == 1 ? "1 app" : n + " apps";
    }

    /// <summary>Up to four small pictures, two by two (a fixed grid: a wrapping one can drop to one column at some scalings).</summary>
    sealed class UniformGrid2
    {
        public readonly Grid Panel;
        public UniformGrid2(int cols, double size, double gap)
        {
            Panel = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (int i = 0; i < cols; i++)
            {
                Panel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(size + (i < cols - 1 ? gap : 0)) });
                Panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(size + (i < cols - 1 ? gap : 0)) });
            }
        }
        public void Add(FrameworkElement e)
        {
            int i = Panel.Children.Count;
            e.HorizontalAlignment = HorizontalAlignment.Left;
            e.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(e, i % 2);
            Grid.SetRow(e, i / 2);
            Panel.Children.Add(e);
        }
    }

    // ------------------------------------------------------------------ live tiles

    /// <summary>Base for the widgets: a face, rebuilt or updated when the data changes.</summary>
    public abstract class Live : Border, IIslandLive
    {
        protected readonly bool Big;

        protected Live(bool big, double pad = 12)
        {
            Big = big;
            CornerRadius = new CornerRadius(Radius);
            Padding = new Thickness(pad);
            BorderThickness = new Thickness(1);
            SnapsToDevicePixels = true;
            ClipToBounds = true;
            SetResourceReference(BackgroundProperty, "Tile2");
            SetResourceReference(BorderBrushProperty, "Line");
        }

        public abstract void Refresh();
    }

    // ---------------------------------------------------- music

    public sealed class MusicTile : Live
    {
        readonly Border _art = new() { CornerRadius = new CornerRadius(10), ClipToBounds = true };
        readonly TextBlock _title = Text("", 13, "Ink", FontWeights.SemiBold), _artist = Text("", 11.5, "Ink2"), _app = Text("", 10.5, "Ink3");
        readonly Grid _bar = Bar(3);
        readonly Button _play;
        readonly ContentControl _playIcon = new();
        readonly Button? _prev, _next;
        readonly TextBlock _none = Text("Nothing playing", 12, "Ink3");
        string _artKey = "-";

        public MusicTile(bool big) : base(big, big ? 12 : 10)
        {
            _play = Round(_playIcon, () => IslandData.MusicCommand("play_pause"), "Play or pause", big ? 34 : 30, ink: true);
            var root = new Grid();
            if (big)
            {
                _prev = Round(IslandIcons.Fill("prev", 12), () => IslandData.MusicCommand("prev"), "Previous", 30);
                _next = Round(IslandIcons.Fill("next", 12), () => IslandData.MusicCommand("next"), "Next", 30);
                foreach (var h in new[] { 40.0, 6, double.NaN, double.NaN, 8, 3, double.NaN })
                    root.RowDefinitions.Add(new RowDefinition { Height = double.IsNaN(h) ? GridLength.Auto : new GridLength(h) });
                root.RowDefinitions[6].Height = new GridLength(1, GridUnitType.Star);
                _art.Width = _art.Height = 40;
                _art.HorizontalAlignment = HorizontalAlignment.Left;
                root.Children.Add(_art);
                _app.HorizontalAlignment = HorizontalAlignment.Right;
                _app.VerticalAlignment = VerticalAlignment.Top;
                _app.MaxWidth = 70;
                root.Children.Add(_app);
                Grid.SetRow(_title, 2); root.Children.Add(_title);
                Grid.SetRow(_artist, 3); root.Children.Add(_artist);
                Grid.SetRow(_bar, 5); root.Children.Add(_bar);
                var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
                _play.Margin = new Thickness(8, 0, 8, 0);
                controls.Children.Add(_prev);
                controls.Children.Add(_play);
                controls.Children.Add(_next);
                Grid.SetRow(controls, 6); root.Children.Add(controls);
                _none.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetRow(_none, 2); Grid.SetRowSpan(_none, 2);
            }
            else
            {
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
                root.ColumnDefinitions.Add(new ColumnDefinition());
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                _art.Width = _art.Height = 40;
                _art.VerticalAlignment = VerticalAlignment.Center;
                root.Children.Add(_art);
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
                text.Children.Add(_title);
                text.Children.Add(_artist);
                Grid.SetColumn(text, 1); root.Children.Add(text);
                _play.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(_play, 2); root.Children.Add(_play);
                _none.VerticalAlignment = VerticalAlignment.Center;
                _none.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(_none, 1);
            }
            root.Children.Add(_none);
            Child = root;
            Refresh();
        }

        public override void Refresh()
        {
            var m = IslandData.Music;
            bool has = m != null && m.Title.Length > 0;
            _none.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            foreach (var e in new UIElement[] { _title, _artist, _app, _bar, _play })
                e.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (_prev != null) _prev.Visibility = _next!.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            string artKey = has ? m!.Title + "|" + (IslandData.Art?.GetHashCode() ?? 0) : "";
            if (artKey != _artKey)
            {
                _artKey = artKey;
                if (IslandData.Art is { } art && has) { _art.Background = new ImageBrush(art) { Stretch = Stretch.UniformToFill }; _art.Child = null; }
                else
                {
                    _art.SetResourceReference(Border.BackgroundProperty, "Hover");
                    var i = IslandIcons.Icon("music", 18);
                    i.SetResourceReference(TextElement.ForegroundProperty, "Ink3");
                    _art.Child = i;
                }
            }
            if (!has) return;
            _title.Text = m!.Title;
            _artist.Text = m.Artist;
            _app.Text = m.App;
            var mark = IslandIcons.Fill(m.Playing ? "pause" : "play", Big ? 13 : 11);
            mark.SetResourceReference(Shape.FillProperty, "OnInk");
            _playIcon.Content = mark;
            if (_prev != null) { _prev.IsEnabled = m.CanPrev; _next!.IsEnabled = m.CanNext; }
            SetBar(_bar, m.Length > 0 ? (double)m.Now / m.Length : 0, "Red");
            _bar.ToolTip = m.Length > 0 ? Time(m.Now) + " / " + Time(m.Length) : null;
        }

        static string Time(long ms)
        {
            int s = (int)(ms / 1000);
            return s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        }
    }

    // ---------------------------------------------------- timer

    public sealed class TimerTile : Live
    {
        readonly TextBlock _time = new() { FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        readonly ShapePath _arc = new() { StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        readonly ContentControl _playIcon = new();
        readonly Button _reset;
        const double Ring = 78;

        public TimerTile(bool big) : base(big, big ? 12 : 10)
        {
            _time.FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont");
            _time.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            Typography.SetNumeralAlignment(_time, FontNumeralAlignment.Tabular);
            _arc.SetResourceReference(Shape.StrokeProperty, "Red");
            var play = Round(_playIcon, IslandData.TimerToggle, "Start or pause", 30, ink: true);
            _reset = RoundIcon("reset", IslandData.TimerReset, "Reset", 26, 13);
            var minus = RoundIcon("minus", () => IslandData.TimerAdd(-300), "5 minutes less", 28, 14);
            var plus = RoundIcon("plus", () => IslandData.TimerAdd(300), "5 minutes more", 28, 14);
            var root = new Grid();
            if (big)
            {
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.RowDefinitions.Add(new RowDefinition());
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.Children.Add(Label("timer", "Timer"));
                _reset.HorizontalAlignment = HorizontalAlignment.Right;
                _reset.Margin = new Thickness(0, -6, -6, 0);
                root.Children.Add(_reset);
                var ring = new Grid { Width = Ring, Height = Ring, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var track = new Ellipse { StrokeThickness = 4 };
                track.SetResourceReference(Shape.StrokeProperty, "DotOff");
                ring.Children.Add(track);
                ring.Children.Add(_arc);
                _time.FontSize = 18;
                ring.Children.Add(_time);
                Grid.SetRow(ring, 1); root.Children.Add(ring);
                var row = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
                minus.HorizontalAlignment = HorizontalAlignment.Left;
                plus.HorizontalAlignment = HorizontalAlignment.Right;
                play.HorizontalAlignment = HorizontalAlignment.Center;
                row.Children.Add(minus); row.Children.Add(play); row.Children.Add(plus);
                Grid.SetRow(row, 2); root.Children.Add(row);
            }
            else
            {
                root.ColumnDefinitions.Add(new ColumnDefinition());
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(Label("timer", "Timer"));
                _time.FontSize = 20;
                _time.HorizontalAlignment = HorizontalAlignment.Left;
                left.Children.Add(_time);
                root.Children.Add(left);
                _reset.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(_reset, 1); root.Children.Add(_reset);
                play.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(play, 2); root.Children.Add(play);
            }
            Child = root;
            Refresh();
        }

        public override void Refresh()
        {
            int left = IslandData.TimerLeft, set = IslandData.TimerSet;
            _time.Text = IslandData.Clock(left);
            var icon = IslandIcons.Fill(IslandData.TimerRunning ? "pause" : "play", 11);
            icon.SetResourceReference(Shape.FillProperty, "OnInk");
            _playIcon.Content = icon;
            _reset.Visibility = IslandData.TimerActive ? Visibility.Visible : Visibility.Hidden;
            if (Big) _arc.Data = Arc(Ring, 4, set <= 0 ? 0 : (double)left / set);
            _arc.SetResourceReference(Shape.StrokeProperty, IslandData.TimerRunning ? "Red" : "Ink");
        }

        /// <summary>The part of a ring still to go, from the top, clockwise.</summary>
        public static Geometry Arc(double size, double stroke, double fraction)
        {
            fraction = Math.Clamp(fraction, 0, 1);
            double r = (size - stroke) / 2, c = size / 2;
            if (fraction >= 0.9999) return new EllipseGeometry(new Point(c, c), r, r);
            if (fraction <= 0.0001) return Geometry.Empty;
            double a = fraction * 2 * Math.PI;
            var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = new Point(c, c - r), IsClosed = false };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
            return new PathGeometry(new[] { fig });
        }
    }

    // ---------------------------------------------------- clipboard

    public sealed class ClipTile : Live
    {
        readonly StackPanel _list = new();
        string _shown = "-";

        public ClipTile(bool big) : base(big, 10)
        {
            var root = new DockPanel { LastChildFill = true };
            var head = new DockPanel { Margin = new Thickness(2, 0, 0, 4) };
            DockPanel.SetDock(head, Dock.Top);
            if (big)
            {
                var forget = RoundIcon("trash", IslandData.ForgetClips, "Forget these", 22, 11);
                DockPanel.SetDock(forget, Dock.Right);
                forget.Margin = new Thickness(0, -4, -4, 0);
                head.Children.Add(forget);
            }
            head.Children.Add(Label("clip", "Clipboard"));
            root.Children.Add(head);
            root.Children.Add(_list);
            Child = root;
            Refresh();
        }

        public override void Refresh()
        {
            var clips = IslandData.Clips.Take(Big ? 3 : 1).ToList();
            string key = string.Join("\u0001", clips);
            if (key == _shown) return;
            _shown = key;
            _list.Children.Clear();
            if (clips.Count == 0)
            {
                var t = Text(Big ? "Copy something and it shows up here" : "Nothing copied yet", 11.5, "Ink3");
                t.TextWrapping = TextWrapping.Wrap;
                t.Margin = new Thickness(2, 0, 0, 0);
                _list.Children.Add(t);
                return;
            }
            foreach (var c in clips)
            {
                var one = c.ReplaceLineEndings(" ").Trim();
                var t = Text(one.Length > 160 ? one[..160] : one, 11.5);
                t.TextWrapping = TextWrapping.Wrap;
                t.MaxHeight = Big ? 32 : 30;
                var b = new Button
                {
                    Content = t, Tag = 10.0, Height = double.NaN, Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 0, 4),
                    HorizontalContentAlignment = HorizontalAlignment.Left, ToolTip = "Copy again", FontWeight = FontWeights.Normal,
                };
                b.SetResourceReference(Control.BackgroundProperty, "Hover");
                b.SetResourceReference(Control.BorderBrushProperty, "Clear");
                AutomationName(b, "Copy again: " + (one.Length > 60 ? one[..60] : one));
                var text = c;
                b.Click += (_, _) => IslandData.CopyAgain(text);
                _list.Children.Add(b);
            }
        }
    }

    // ---------------------------------------------------- system

    public sealed class SystemTile : Live
    {
        readonly Grid _cpu = Bar(4), _mem = Bar(4);
        readonly TextBlock _cpuT = Text("", 11, "Ink2"), _memT = Text("", 11, "Ink2"), _bat = Text("", 11, "Ink2");
        readonly StackPanel _top = new();
        readonly LineIcon _batIcon = IslandIcons.Icon("battery", 13);
        IDisposable? _watch;

        public SystemTile(bool big) : base(big, 10)
        {
            var root = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = new DockPanel { Margin = new Thickness(2, 0, 0, big ? 8 : 4) };
            var bat = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "This laptop's battery" };
            _batIcon.SetResourceReference(TextElement.ForegroundProperty, "Ink3");
            _batIcon.Margin = new Thickness(0, 0, 4, 0);
            bat.Children.Add(_batIcon);
            bat.Children.Add(_bat);
            DockPanel.SetDock(bat, Dock.Right);
            head.Children.Add(bat);
            head.Children.Add(Label("cpu", "System"));
            root.Children.Add(head);
            root.Children.Add(Row("CPU", _cpuT, _cpu));
            root.Children.Add(Row("RAM", _memT, _mem));
            if (big)
            {
                var t = Text("Busiest", 10.5, "Ink3", FontWeights.SemiBold);
                t.Margin = new Thickness(2, 10, 0, 2);
                root.Children.Add(t);
                root.Children.Add(_top);
            }
            Child = root;
            // read only while it's on screen (the closed island's tiles are loaded but not shown)
            IsVisibleChanged += (_, _) =>
            {
                if (IsVisible) _watch ??= IslandData.WatchStats();
                else { _watch?.Dispose(); _watch = null; }
            };
            Unloaded += (_, _) => { _watch?.Dispose(); _watch = null; };
            Refresh();
        }

        Grid Row(string name, TextBlock value, Grid bar)
        {
            var g = new Grid { Margin = new Thickness(2, 0, 2, Big ? 8 : 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            var n = Text(name, 10, "Ink3", FontWeights.SemiBold);
            n.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(n);
            bar.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(bar, 1); g.Children.Add(bar);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            Typography.SetNumeralAlignment(value, FontNumeralAlignment.Tabular);
            Grid.SetColumn(value, 2); g.Children.Add(value);
            return g;
        }

        public override void Refresh()
        {
            var s = IslandData.Laptop;
            int cpu = s?.Cpu ?? -1, mem = s?.Mem ?? -1;
            _cpuT.Text = cpu >= 0 ? cpu + "%" : "…";
            _memT.Text = mem >= 0 ? mem + "%" : "…";
            SetBar(_cpu, Math.Max(0, cpu) / 100.0, cpu >= 85 ? "Red" : "Ink");
            SetBar(_mem, Math.Max(0, mem) / 100.0, mem >= 85 ? "Red" : "Ink");
            _mem.ToolTip = s is { MemTotal: > 0 } ? $"{s.MemUsed:0.#} of {s.MemTotal:0.#} GB in use" : null;
            _bat.Text = s is { Battery: >= 0 } ? s.Battery + "%" : "";
            _batIcon.Visibility = _bat.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            _bat.SetResourceReference(TextBlock.ForegroundProperty, s is { Charging: true } ? "Charge" : s is { Battery: >= 0 and <= 15 } ? "Red" : "Ink2");
            if (!Big) return;
            _top.Children.Clear();
            foreach (var (name, c) in (s?.Top ?? Array.Empty<(string, int)>()).Take(2))
            {
                var d = new DockPanel { Margin = new Thickness(2, 1, 2, 0) };
                var v = Text(c + "%", 11, "Ink2");
                DockPanel.SetDock(v, Dock.Right);
                d.Children.Add(v);
                d.Children.Add(Text(name, 11));
                _top.Children.Add(d);
            }
            if (_top.Children.Count == 0) _top.Children.Add(Text("Quiet", 11, "Ink3"));
        }
    }

    // ---------------------------------------------------- notes

    public sealed class NotesTile : Live
    {
        readonly TextBox _box;
        readonly DispatcherTimer _save;

        public NotesTile(bool big) : base(big, 8)
        {
            _box = new TextBox
            {
                Text = IslandData.Note, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Tag = "",
                VerticalContentAlignment = VerticalAlignment.Top, FontSize = 12.5, Padding = new Thickness(6, 4, 6, 4), MinHeight = 0,
                BorderThickness = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxLength = 4000,
            };
            _box.SetResourceReference(Control.BackgroundProperty, "Clear");
            AutomationName(_box, "Note");
            _save = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _save.Tick += (_, _) => { _save.Stop(); IslandData.Note = _box.Text; };
            _box.TextChanged += (_, _) => { _save.Stop(); _save.Start(); };
            _box.LostKeyboardFocus += (_, _) => { if (_save.IsEnabled) { _save.Stop(); IslandData.Note = _box.Text; } };
            var root = new DockPanel();
            var head = Label("note", "Notes");
            head.Margin = new Thickness(4, 2, 0, 2);
            DockPanel.SetDock(head, Dock.Top);
            if (big) root.Children.Add(head);
            var hint = Text("Jot something down", 12.5, "Ink3");
            hint.Margin = new Thickness(9, 4, 6, 0);
            hint.IsHitTestVisible = false;
            hint.VerticalAlignment = VerticalAlignment.Top;
            void Hint() => hint.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _box.TextChanged += (_, _) => Hint();
            Hint();
            var area = new Grid();
            area.Children.Add(hint);
            area.Children.Add(_box);
            root.Children.Add(area);
            Child = root;
        }

        /// <summary>Typed here, or in the other copy of the island.</summary>
        public override void Refresh()
        {
            if (!_box.IsKeyboardFocusWithin && !_save.IsEnabled && _box.Text != IslandData.Note) _box.Text = IslandData.Note;
        }
    }

    // ---------------------------------------------------- calendar

    public sealed class CalendarTile : Live
    {
        int _month; // months from this one
        DateTime _drawn;

        public CalendarTile(bool big) : base(big, big ? 10 : 12) => Refresh();

        public override void Refresh()
        {
            var today = DateTime.Today;
            if (Child != null && _drawn == today) return;
            _drawn = today;
            Draw();
        }

        void Draw()
        {
            var today = DateTime.Today;
            var culture = CultureInfo.CurrentCulture;
            if (!Big)
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                var day = new DotText { Text = today.Day.ToString(culture), Dot = 3.2, VerticalAlignment = VerticalAlignment.Center };
                day.SetResourceReference(DotText.ForegroundProperty, "Red");
                g.Children.Add(day);
                var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
                words.Children.Add(Text(today.ToString("dddd", culture), 12.5, "Ink", FontWeights.SemiBold));
                words.Children.Add(Text(today.ToString("MMMM", culture), 11.5, "Ink2"));
                Grid.SetColumn(words, 1);
                g.Children.Add(words);
                Child = g;
                return;
            }
            var first = new DateTime(today.Year, today.Month, 1).AddMonths(_month);
            var root = new DockPanel();
            var head = new DockPanel { Margin = new Thickness(2, 0, 0, 2) };
            DockPanel.SetDock(head, Dock.Top);
            var next = RoundIcon("chevr", () => { _month = Math.Min(_month + 1, 24); Draw(); }, "Next month", 20, 11);
            var prev = RoundIcon("chevl", () => { _month = Math.Max(_month - 1, -24); Draw(); }, "Previous month", 20, 11);
            DockPanel.SetDock(next, Dock.Right);
            DockPanel.SetDock(prev, Dock.Right);
            head.Children.Add(next);
            head.Children.Add(prev);
            var title = Text(first.ToString(first.Year == today.Year ? "MMMM" : "MMM yyyy", culture), 12, "Ink", FontWeights.SemiBold);
            title.VerticalAlignment = VerticalAlignment.Center;
            if (_month != 0)
            {
                title.Cursor = Cursors.Hand;
                title.ToolTip = "Back to this month";
                title.MouseLeftButtonUp += (_, _) => { _month = 0; Draw(); };
            }
            head.Children.Add(title);
            root.Children.Add(head);
            var grid = new Grid();
            for (int c = 0; c < 7; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            int startDay = (int)culture.DateTimeFormat.FirstDayOfWeek;
            int rows = 1 + (int)Math.Ceiling(((((int)first.DayOfWeek - startDay + 7) % 7) + DateTime.DaysInMonth(first.Year, first.Month)) / 7.0);
            for (int r = 0; r < rows; r++) grid.RowDefinitions.Add(new RowDefinition());
            for (int c = 0; c < 7; c++)
            {
                var name = culture.DateTimeFormat.GetShortestDayName((DayOfWeek)((startDay + c) % 7));
                var t = Text(name.Length > 2 ? name[..2] : name, 9, "Ink3", FontWeights.SemiBold);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(t, c);
                grid.Children.Add(t);
            }
            int offset = ((int)first.DayOfWeek - startDay + 7) % 7;
            for (int d = 1; d <= DateTime.DaysInMonth(first.Year, first.Month); d++)
            {
                int i = offset + d - 1;
                var date = new DateTime(first.Year, first.Month, d);
                bool isToday = date == today;
                var t = Text(d.ToString(culture), 9.5, isToday ? "OnRed" : date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? "Ink2" : "Ink", isToday ? FontWeights.Bold : FontWeights.Normal);
                t.HorizontalAlignment = HorizontalAlignment.Center;
                t.VerticalAlignment = VerticalAlignment.Center;
                FrameworkElement cell = t;
                if (isToday)
                {
                    var dot = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Child = t };
                    dot.SetResourceReference(Border.BackgroundProperty, "Red");
                    cell = dot;
                }
                Grid.SetColumn(cell, i % 7);
                Grid.SetRow(cell, 1 + i / 7);
                grid.Children.Add(cell);
            }
            root.Children.Add(grid);
            Child = root;
        }
    }

    // ---------------------------------------------------- clock

    public sealed class ClockTile : Live
    {
        readonly DotText _time = new() { HorizontalAlignment = HorizontalAlignment.Left };
        readonly TextBlock _date = Text("", 11.5, "Ink2");

        public ClockTile(bool big) : base(big, big ? 14 : 10)
        {
            _time.Dot = big ? 3.4 : 2.3;
            _time.SetResourceReference(DotText.ForegroundProperty, "Ink");
            var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            s.Children.Add(_time);
            _date.Margin = new Thickness(0, big ? 10 : 4, 0, 0);
            if (!big) _date.FontSize = 11;
            s.Children.Add(_date);
            Child = s;
            Refresh();
        }

        public override void Refresh()
        {
            var now = DateTime.Now;
            string t = now.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
            if (_time.Text != t) _time.Text = t;
            _date.Text = now.ToString(Big ? "dddd, d MMMM" : "ddd d MMM", CultureInfo.CurrentCulture);
        }
    }

    // ---------------------------------------------------- phone

    public sealed class PhoneTile : Live
    {
        readonly TextBlock _name = Text("", 13, "Ink", FontWeights.SemiBold), _state = Text("", 11.5, "Ink2");
        readonly DotText _battery = new() { Dot = 2.6, VerticalAlignment = VerticalAlignment.Center };
        readonly Ellipse _dot = new() { Width = 7, Height = 7, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };

        public PhoneTile(bool big) : base(big, 12)
        {
            Cursor = Cursors.Hand;
            ToolTip = "Open Nyx";
            MouseLeftButtonUp += (_, _) => IslandData.Act?.Invoke("nyx");
            Focusable = true;
            AutomationName(this, "Your phone. Open Nyx");
            KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; IslandData.Act?.Invoke("nyx"); } };
            _battery.SetResourceReference(DotText.ForegroundProperty, "Ink");
            if (!big)
            {
                // the name gets the whole width; the battery sits under it, beside the state
                var under = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                under.ColumnDefinitions.Add(new ColumnDefinition());
                under.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var state = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                state.Children.Add(_dot);
                state.Children.Add(_state);
                under.Children.Add(state);
                _battery.Dot = 1.6;
                Grid.SetColumn(_battery, 1);
                under.Children.Add(_battery);
                var rows = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                rows.Children.Add(_name);
                rows.Children.Add(under);
                Child = rows;
                Refresh();
                return;
            }
            var root = new Grid();
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            words.Children.Add(Label("phone", "Phone"));
            _name.Margin = new Thickness(0, 10, 0, 0);
            words.Children.Add(_name);
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(_dot);
            line.Children.Add(_state);
            words.Children.Add(line);
            root.Children.Add(words);
            _battery.HorizontalAlignment = HorizontalAlignment.Left;
            _battery.VerticalAlignment = VerticalAlignment.Bottom;
            _battery.Dot = 3.4;
            root.Children.Add(_battery);
            Child = root;
            Refresh();
        }

        public override void Refresh()
        {
            var p = IslandData.Phone;
            _name.Text = p.Name;
            _name.ToolTip = p.Name;
            _state.Text = p.On ? (p.Charging ? "Charging" : "Linked") : "Not linked";
            _dot.SetResourceReference(Shape.FillProperty, p.On ? "Online" : "LineStrong");
            _battery.Text = p.On && p.Battery >= 0 ? p.Battery + "%" : "";
            _battery.SetResourceReference(DotText.ForegroundProperty, p.On && p.Battery is >= 0 and <= 15 && !p.Charging ? "Red" : "Ink");
        }
    }
}
