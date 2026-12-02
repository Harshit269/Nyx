using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// Puts the Overview's widgets where HomeLayout says, and while editing lets them be dragged, resized and
/// taken away. As a small map (no widgets in it, only their names) it's the one in Settings.
/// </summary>
public sealed class HomeGrid : Panel
{
    public static readonly DependencyProperty IdProperty = DependencyProperty.RegisterAttached("Id", typeof(string), typeof(HomeGrid), new PropertyMetadata(""));
    public static string GetId(DependencyObject d) => (string)d.GetValue(IdProperty);
    public static void SetId(DependencyObject d, string v) => d.SetValue(IdProperty, v);

    /// <summary>Takes the height it needs, when that's more than it was given (pairing needs room).</summary>
    public static readonly DependencyProperty GrowsProperty = DependencyProperty.RegisterAttached("Grows", typeof(bool), typeof(HomeGrid), new PropertyMetadata(false));
    public static bool GetGrows(DependencyObject d) => (bool)d.GetValue(GrowsProperty);
    public static void SetGrows(DependencyObject d, bool v) => d.SetValue(GrowsProperty, v);

    /// <summary>A row's height.</summary>
    public double Row { get; set; } = 52;
    public bool Map { get; set; }

    HomeLayout? _layout;
    List<HomeLayout.Spot> _spots = new(); // as drawn
    List<HomeLayout.Spot>? _trying;       // while dragging
    readonly List<HomeChrome> _chrome = new();
    readonly Dictionary<UIElement, Rect> _was = new();
    string? _extra;

    public bool Editing { get; private set; }

    public void Use(HomeLayout layout)
    {
        _layout = layout;
        layout.Changed += Refresh;
        Refresh();
    }

    /// <summary>One shown on top although it's hidden (the phone, while none is connected).</summary>
    public string? Extra
    {
        get => _extra;
        set { if (_extra == value) return; _extra = value; Refresh(); }
    }

    public void Edit(bool on)
    {
        if (Editing == on) return;
        Editing = on;
        _was.Clear();
        foreach (UIElement c in InternalChildren)
            if (c is not HomeChrome)
            {
                c.IsHitTestVisible = !on;
                KeyboardNavigation.SetTabNavigation(c, on ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
            }
        Refresh();
    }

    List<HomeLayout.Spot> Wanted()
    {
        var all = (_trying ?? _layout?.Shown ?? Array.Empty<HomeLayout.Spot>()).ToList();
        if (_extra != null && !Editing && !Map && all.All(s => s.Id != _extra))
        {
            var k = HomeLayout.Of(_extra);
            all = all.Select(s => s with { Y = s.Y + k.H }).Prepend(new HomeLayout.Spot(k.Id, 0, 0, k.W, k.H)).ToList();
        }
        return all;
    }

    void Refresh()
    {
        var want = Wanted();
        foreach (UIElement c in InternalChildren)
            if (c is not HomeChrome) c.Visibility = want.Any(s => s.Id == GetId(c)) ? Visibility.Visible : Visibility.Collapsed;
        // one frame over each widget while editing
        var ids = Editing ? want.Select(s => s.Id).ToList() : new List<string>();
        foreach (var gone in _chrome.Where(c => !ids.Contains(GetId(c))).ToList()) { _chrome.Remove(gone); _was.Remove(gone); Children.Remove(gone); }
        foreach (var id in ids.Where(i => _chrome.All(c => GetId(c) != i)))
        {
            var c = new HomeChrome(this, HomeLayout.Of(id));
            _chrome.Add(c);
            Children.Add(c);
        }
        // Tab goes through them as they stand
        foreach (var c in _chrome) KeyboardNavigation.SetTabIndex(c, ids.IndexOf(GetId(c)));
        InvalidateMeasure();
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ in place

    double Col(double width) => width / HomeLayout.Columns;

    Rect At(HomeLayout.Spot s, double width) => new(s.X * Col(width), s.Y * Row, s.W * Col(width), s.H * Row);

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 800 : available.Width;
        _spots = Wanted();
        if (!Map && _trying == null)
        {
            var rows = new Dictionary<string, int>();
            foreach (UIElement c in InternalChildren)
                if (c is not HomeChrome && GetGrows(c) && _spots.FirstOrDefault(s => s.Id == GetId(c)) is { } s)
                {
                    c.Measure(new Size(s.W * Col(width), double.PositiveInfinity));
                    rows[s.Id] = (int)Math.Ceiling((c.DesiredSize.Height - 1) / Row);
                }
            _spots = HomeLayout.Grown(_spots, rows);
        }
        foreach (UIElement c in InternalChildren)
            if (_spots.FirstOrDefault(s => s.Id == GetId(c)) is { } s) c.Measure(Held(GetId(c)) is { } h ? h.Size : At(s, width).Size);
            else c.Measure(new Size(0, 0));
        return new Size(width, _spots.Select(s => s.Y + s.H).DefaultIfEmpty(0).Max() * Row);
    }

    protected override Size ArrangeOverride(Size final)
    {
        foreach (UIElement c in InternalChildren)
        {
            if (_spots.FirstOrDefault(s => s.Id == GetId(c)) is not { } s) { c.Arrange(new Rect(0, 0, 0, 0)); _was.Remove(c); continue; }
            var held = Held(s.Id);
            var to = held ?? At(s, final.Width);
            c.Arrange(to);
            if (!Editing) continue;
            if (held == null && Theme.Motion && _was.TryGetValue(c, out var from) && (Math.Abs(from.X - to.X) > 1 || Math.Abs(from.Y - to.Y) > 1)) Glide(c, from.TopLeft - to.TopLeft);
            else if (held != null) c.RenderTransform = Transform.Identity;
            _was[c] = to;
        }
        InvalidateVisual();
        return final;
    }

    static void Glide(UIElement c, Vector by)
    {
        // from where it is on screen now, even halfway through another glide
        if (c.RenderTransform is TranslateTransform now) by += new Vector(now.X, now.Y);
        var t = new TranslateTransform();
        c.RenderTransform = t;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(by.X, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(by.Y, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!Editing || RenderSize.Width <= 0) return;
        // the grid, in dots, and where the held one will land
        double col = Col(ActualWidth), end = Math.Max(ActualHeight, Map ? 0 : 200);
        var dot = TryFindResource("LineStrong") as Brush ?? Brushes.Gray;
        double r = Map ? 0.8 : 1.3;
        for (double y = 0; y <= end + 1; y += Row)
            for (int x = 0; x <= HomeLayout.Columns; x++) dc.DrawEllipse(dot, null, new Point(x * col, y), r, r);
        if (_heldId == null || _spots.FirstOrDefault(s => s.Id == _heldId) is not { } spot) return;
        var to = At(spot, ActualWidth);
        double m = Map ? 2 : 6, round = Map ? 8 : 20;
        to.Inflate(-m, -m);
        dc.DrawRoundedRectangle(TryFindResource("Tile2") as Brush, new Pen(TryFindResource("Red") as Brush, 1.6) { DashStyle = new DashStyle(new double[] { 0, 3 }, 0), DashCap = PenLineCap.Round }, to, round, round);
    }

    // ------------------------------------------------------------------ dragging

    string? _heldId;
    public bool Holding => _heldId != null;
    HomeSides _sides;
    Rect _heldFrom, _heldNow;
    Point _grab;
    IReadOnlyList<HomeLayout.Spot> _before = Array.Empty<HomeLayout.Spot>();
    DispatcherTimer? _edge;

    Rect? Held(string id) => id == _heldId ? _heldNow : null;

    internal void Take(string id, HomeSides sides, Point at)
    {
        if (_layout == null || _layout.Shown.FirstOrDefault(s => s.Id == id) is not { } s) return;
        _before = _layout.Shown.ToList();
        _trying = _before.ToList();
        _sides = sides;
        _grab = at;
        // an ungrown one may have been drawn taller, or pushed lower
        _heldFrom = _heldNow = At(_spots.FirstOrDefault(x => x.Id == id) ?? s, ActualWidth);
        _heldId = id;
        foreach (UIElement c in InternalChildren)
            if (GetId(c) == id) { SetZIndex(c, c is HomeChrome ? 11 : 10); c.BeginAnimation(OpacityProperty, null); if (c is not HomeChrome) c.Opacity = 0.9; }
        // near the top or bottom the page scrolls along
        if (!Map)
        {
            _edge = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Input, (_, _) => Scroll(), Dispatcher);
            _edge.Start();
        }
        InvalidateMeasure();
    }

    void Scroll()
    {
        DependencyObject? d = this;
        while (d != null && d is not ScrollViewer) d = VisualTreeHelper.GetParent(d);
        if (d is not ScrollViewer sv || _heldId == null) return;
        double y = Mouse.GetPosition(sv).Y, step = y < 46 ? (y - 46) / 3 : y > sv.ViewportHeight - 46 ? (y - sv.ViewportHeight + 46) / 3 : 0;
        if (step == 0) return;
        double was = sv.VerticalOffset;
        sv.ScrollToVerticalOffset(was + Math.Clamp(step, -16, 16));
        sv.UpdateLayout();
        if (sv.VerticalOffset != was) Drag(Mouse.GetPosition(this));
    }

    internal void Drag(Point at)
    {
        if (_heldId == null) return;
        var by = at - _grab;
        double col = Col(ActualWidth);
        var k = HomeLayout.Of(_heldId);
        var start = _before.First(s => s.Id == _heldId);
        List<HomeLayout.Spot> got;
        if (_sides != HomeSides.None)
        {
            bool left = _sides.HasFlag(HomeSides.Left);
            double w = _heldFrom.Width, h = _heldFrom.Height;
            if (left) w = Math.Clamp(w - by.X, k.MinW * col, (start.X + start.W) * col);
            else if (_sides.HasFlag(HomeSides.Right)) w = Math.Clamp(w + by.X, k.MinW * col, (HomeLayout.Columns - start.X) * col);
            if (_sides.HasFlag(HomeSides.Bottom)) h = Math.Clamp(h + by.Y, k.MinH * Row, HomeLayout.MaxHeight * Row);
            _heldNow = new Rect(left ? _heldFrom.Right - w : _heldFrom.X, _heldFrom.Y, w, h);
            // a side that isn't pulled stays as it was, even while it's drawn taller
            got = HomeLayout.Resized(_before, _heldId, (int)Math.Round(w / col), _sides.HasFlag(HomeSides.Bottom) ? (int)Math.Round(h / Row) : start.H, left);
        }
        else
        {
            double x = Math.Clamp(_heldFrom.X + by.X, -20, Math.Max(0, ActualWidth - _heldFrom.Width) + 20), y = Math.Max(-20, _heldFrom.Y + by.Y);
            _heldNow = new Rect(x, y, _heldFrom.Width, _heldFrom.Height);
            got = HomeLayout.Moved(_before, _heldId, (int)Math.Round(x / col), (int)Math.Round(y / Row));
        }
        _trying = got;
        foreach (var c in _chrome)
            if (GetId(c) == _heldId) c.Say(_sides != HomeSides.None && got.First(s => s.Id == _heldId) is { } z ? z.W + " × " + z.H : null);
        InvalidateMeasure();
        InvalidateArrange();
    }

    internal void LetGo(bool keep)
    {
        if (_heldId is not { } id) return;
        _edge?.Stop();
        _edge = null;
        var got = _trying;
        _heldId = null;
        _trying = null;
        foreach (UIElement c in InternalChildren)
            if (GetId(c) == id) { SetZIndex(c, c is HomeChrome ? 1 : 0); c.Opacity = 1; (c as HomeChrome)?.Say(null); }
        if (keep && got != null && !got.SequenceEqual(_before)) _layout?.Set(got);
        else Refresh();
    }

    internal void Nudge(string id, int x, int y, bool sizing)
    {
        if (_layout == null || _heldId != null || _layout.Shown.FirstOrDefault(s => s.Id == id) is not { } s) return;
        if (sizing) { _layout.Set(HomeLayout.Resized(_layout.Shown, id, s.W + x, s.H + y)); return; }
        // up and down: past the next one, however tall
        for (int step = 1; step <= 40; step++)
        {
            var got = HomeLayout.Moved(_layout.Shown, id, s.X + x, s.Y + y * step);
            if (got.SequenceEqual(_layout.Shown) && y != 0 && s.Y + y * step > 0) continue;
            _layout.Set(got);
            break;
        }
    }

    internal void Remove(string id) => _layout?.Hide(id);
}

[Flags]
public enum HomeSides { None = 0, Left = 1, Right = 2, Bottom = 4 }

/// <summary>A widget's frame while editing: drag it to move, a side or corner to resize, its cross to take it away.</summary>
public sealed class HomeChrome : Grid
{
    readonly HomeGrid _home;
    readonly HomeLayout.Kind _kind;
    readonly Rectangle _line;
    readonly TextBlock _name;
    HomeSides _sides;
    bool _down, _moved;
    Point _at;

    public HomeChrome(HomeGrid home, HomeLayout.Kind kind)
    {
        _home = home;
        _kind = kind;
        bool map = home.Map;
        HomeGrid.SetId(this, kind.Id);
        Panel.SetZIndex(this, 1);
        Margin = new Thickness(map ? 2 : 6);
        Focusable = true;
        Cursor = Cursors.SizeAll;
        FocusVisualStyle = null;
        AutomationProperties.SetName(this, kind.Name + " widget");
        AutomationProperties.SetHelpText(this, "Arrow keys move it, Shift and arrow keys resize it, Delete removes it.");

        double round = map ? 8 : 20;
        var fill = new Rectangle { RadiusX = round, RadiusY = round, Opacity = map ? 1 : 0.55 };
        fill.SetResourceReference(Shape.FillProperty, map ? "Tile2" : "Canvas");
        Children.Add(fill);
        _line = new Rectangle { RadiusX = round, RadiusY = round, StrokeThickness = map ? 1.2 : 1.8, StrokeDashArray = new DoubleCollection { 0, map ? 3 : 2.6 }, StrokeDashCap = PenLineCap.Round };
        _line.SetResourceReference(Shape.StrokeProperty, "Ink3");
        Children.Add(_line);

        _name = new TextBlock { Text = kind.Name, FontSize = map ? 11 : 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new LineIcon { Data = Theme.Geo(kind.Icon), Width = map ? 12 : 15, Height = map ? 12 : 15, Margin = new Thickness(0, 0, map ? 6 : 9, 0) });
        label.Children.Add(_name);
        var pill = new Border { Child = label, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        if (!map)
        {
            pill.Padding = new Thickness(14, 8, 16, 8);
            pill.CornerRadius = new CornerRadius(17);
            pill.BorderThickness = new Thickness(1);
            pill.SetResourceReference(Border.BackgroundProperty, "Tile");
            pill.SetResourceReference(Border.BorderBrushProperty, "Line");
        }
        Children.Add(pill);

        var cross = new Button
        {
            Style = Theme.StyleOf("BtnIcon"), Width = map ? 20 : 30, Height = map ? 20 : 30, Tag = map ? "10" : "15", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(map ? 3 : 10), Content = new LineIcon { Data = Theme.Geo("IconClose"), Width = map ? 8 : 11, Height = map ? 8 : 11 }, ToolTip = "Remove " + kind.Name, IsTabStop = false
        };
        AutomationProperties.SetName(cross, "Remove " + kind.Name);
        cross.Click += (_, _) => _home.Remove(kind.Id);
        Children.Add(cross);

        // what to pull: the bottom corners (a thick quarter turn) and the sides between
        double c = map ? 18 : 32;
        foreach (bool left in new[] { true, false })
        {
            var arc = new Path
            {
                StrokeThickness = map ? 2 : 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false, Width = c, Height = c,
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Data = Geometry.Parse(map ? "M14 5 A9 9 0 0 1 5 14" : "M24 8 A16 16 0 0 1 8 24")
            };
            if (left) { arc.RenderTransform = new ScaleTransform(-1, 1); arc.RenderTransformOrigin = new Point(0.5, 0.5); }
            arc.SetResourceReference(Shape.StrokeProperty, "Ink");
            Children.Add(arc);
            var grip = new Border { Width = map ? 2 : 3.5, Height = map ? 14 : 30, CornerRadius = new CornerRadius(2), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right, Margin = new Thickness(map ? 3 : 6, 0, map ? 3 : 6, 0) };
            grip.SetResourceReference(Border.BackgroundProperty, "Ink");
            Children.Add(grip);
        }
        var under = new Border { Width = map ? 14 : 30, Height = map ? 2 : 3.5, CornerRadius = new CornerRadius(2), IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Bottom,
            HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, map ? 3 : 6) };
        under.SetResourceReference(Border.BackgroundProperty, "Ink");
        Children.Add(under);

        MouseEnter += (_, _) => Lit();
        MouseLeave += (_, _) => Lit();
        GotKeyboardFocus += (_, _) => Lit();
        LostKeyboardFocus += (_, _) => Lit();
    }

    void Lit() => _line.SetResourceReference(Shape.StrokeProperty, _down ? "Red" : IsMouseOver || IsKeyboardFocused ? "Ink" : "Ink3");

    HomeSides SidesAt(Point p) => SidesAt(p, RenderSize, _home.Map);

    /// <summary>The sides pulled from this point; none moves it. (Not the top: widgets always close up to the one above.)</summary>
    internal static HomeSides SidesAt(Point p, Size s, bool map)
    {
        double edge = map ? 9 : 16, corner = map ? 18 : 34;
        bool low = p.Y > s.Height - corner;
        if (low && p.X < corner) return HomeSides.Left | HomeSides.Bottom;
        if (low && p.X > s.Width - corner) return HomeSides.Right | HomeSides.Bottom;
        return p.X < edge ? HomeSides.Left : p.X > s.Width - edge ? HomeSides.Right : p.Y > s.Height - edge ? HomeSides.Bottom : HomeSides.None;
    }

    internal void Say(string? s) => _name.Text = s ?? _kind.Name;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        _sides = SidesAt(e.GetPosition(this));
        _at = e.GetPosition(_home);
        _down = true;
        _moved = false;
        Focus();
        CaptureMouse();
        Lit();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_down)
        {
            Cursor = SidesAt(e.GetPosition(this)) switch
            {
                HomeSides.Left or HomeSides.Right => Cursors.SizeWE,
                HomeSides.Bottom => Cursors.SizeNS,
                HomeSides.Left | HomeSides.Bottom => Cursors.SizeNESW,
                HomeSides.Right | HomeSides.Bottom => Cursors.SizeNWSE,
                _ => Cursors.SizeAll
            };
            return;
        }
        if (!_moved)
        {
            if ((e.GetPosition(_home) - _at).Length < 4) return;
            _moved = true;
            _home.Take(_kind.Id, _sides, _at);
        }
        _home.Drag(e.GetPosition(_home));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => End(true);

    protected override void OnLostMouseCapture(MouseEventArgs e) => End(false);

    void End(bool keep)
    {
        if (!_down) return;
        _down = false;
        if (_moved) _home.LetGo(keep);
        ReleaseMouseCapture();
        Lit();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _down) { End(false); e.Handled = true; return; }
        if (_down) return;
        bool big = Keyboard.Modifiers == ModifierKeys.Shift;
        switch (e.Key)
        {
            case Key.Left: _home.Nudge(_kind.Id, -1, 0, big); break;
            case Key.Right: _home.Nudge(_kind.Id, 1, 0, big); break;
            case Key.Up: _home.Nudge(_kind.Id, 0, -1, big); break;
            case Key.Down: _home.Nudge(_kind.Id, 0, 1, big); break;
            case Key.Delete: _home.Remove(_kind.Id); break;
            default: return;
        }
        e.Handled = true;
    }
}

/// <summary>As many squares as fit, in whole rows and columns; the rest are left out.</summary>
public sealed class FitSquares : Panel
{
    (int Cols, int Rows, double Side) Fit(Size s)
    {
        if (s.Width < 1 || s.Height < 1 || double.IsInfinity(s.Width) || double.IsInfinity(s.Height)) return (0, 0, 0);
        (int, int, double) best = (1, 1, Math.Min(s.Width, s.Height));
        double covered = 0;
        void Try(double side)
        {
            if (side < 70 || side > 230) return;
            int cols = (int)(s.Width / side + 0.001), rows = (int)(s.Height / side + 0.001);
            double c = cols * rows * side * side;
            if (c > covered * 1.02) { covered = c; best = (cols, rows, side); }
        }
        for (int n = 1; n <= 30; n++) { Try(s.Width / n); Try(s.Height / n); } // whole rows or whole columns, whichever leaves less empty
        return best;
    }

    protected override Size MeasureOverride(Size a)
    {
        var (cols, rows, side) = Fit(a);
        for (int i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Measure(i < cols * rows ? new Size(side, side) : new Size(0, 0));
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size f)
    {
        var (cols, rows, side) = Fit(f);
        for (int i = 0; i < InternalChildren.Count; i++)
            InternalChildren[i].Arrange(i < cols * rows ? new Rect(i % cols * side, i / cols * side, side, side) : new Rect(0, 0, 0, 0));
        return f;
    }
}
