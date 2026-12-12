using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PhoneBridge;

/// <summary>
/// The tiles, laid out on the island's grid. While editing: drag a tile to move it, drop an app on a
/// folder to put it in, × takes a tile out and the corner arrow changes a widget's size.
/// </summary>
public sealed class IslandBoard : Canvas
{
    static double Step => IslandTiles.Cell + IslandTiles.Gap;
    public static double Wide => IslandTiles.Span(IslandLayout.Columns);

    readonly IslandLayout _layout;
    readonly Dictionary<string, Slot> _slots = new();
    bool _editing;

    /// <summary>A folder was opened (a click, or in edit mode a click without a drag).</summary>
    public event Action<IslandLayout.Item>? Opened;

    public IslandBoard(IslandLayout layout)
    {
        _layout = layout;
        Width = Wide;
        ClipToBounds = false;
        Build();
    }

    public bool Editing
    {
        get => _editing;
        set { if (_editing == value) return; _editing = value; foreach (var s in _slots.Values) s.Edit(value); InvalidateVisual(); }
    }

    /// <summary>
    /// A tile on the board. While editing it wears the same dress as a widget on Nyx's home page:
    /// dimmed, a dotted outline that lights up under the pointer (red while held, or when an app
    /// would drop into it), its name, and its buttons inside it.
    /// </summary>
    sealed class Slot : Grid
    {
        public IslandLayout.Item Item;
        public readonly FrameworkElement Tile;
        public readonly Grid Chrome = new() { Visibility = Visibility.Collapsed, Opacity = 0 };
        readonly Rectangle _line;
        public readonly TranslateTransform Shift = new();
        public readonly ScaleTransform Grow = new(1, 1);
        bool _held, _target;

        public Slot(IslandLayout.Item it, FrameworkElement tile)
        {
            Item = it;
            Tile = tile;
            Width = tile.Width;
            Height = tile.Height;
            RenderTransformOrigin = new Point(0.5, 0.5);
            RenderTransform = new TransformGroup { Children = { Grow, Shift } };
            FocusVisualStyle = null;
            Background = Brushes.Transparent; // the whole tile takes the press while editing (its insides don't)
            Children.Add(tile);
            var dim = new Rectangle { RadiusX = IslandTiles.Radius, RadiusY = IslandTiles.Radius, Opacity = 0.55, IsHitTestVisible = false };
            dim.SetResourceReference(Shape.FillProperty, "Tile");
            Chrome.Children.Add(dim);
            _line = new Rectangle { RadiusX = IslandTiles.Radius, RadiusY = IslandTiles.Radius, StrokeThickness = 1.8, StrokeDashArray = new DoubleCollection { 0, 2.6 }, StrokeDashCap = PenLineCap.Round, IsHitTestVisible = false };
            Chrome.Children.Add(_line);
            if (it.W > 1 || it.H > 1)
            {
                // its name in the middle, as on the home page
                var label = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = IslandIcons.Icon(IslandLayout.Of(it.Kind)?.Icon ?? "folder", 13);
                icon.SetResourceReference(TextElement.ForegroundProperty, "Ink");
                icon.Margin = new Thickness(0, 0, 7, 0);
                label.Children.Add(icon);
                var name = IslandTiles.Text(IslandLayout.Of(it.Kind)?.Name ?? it.Name, 12, "Ink", FontWeights.SemiBold);
                name.VerticalAlignment = VerticalAlignment.Center;
                label.Children.Add(name);
                var pill = new Border { Child = label, Padding = new Thickness(11, 6, 13, 6), CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, MaxWidth = Width - 16 };
                pill.SetResourceReference(Border.BackgroundProperty, "Tile");
                pill.SetResourceReference(Border.BorderBrushProperty, "Line");
                Chrome.Children.Add(pill);
            }
            Children.Add(Chrome);
            MouseEnter += (_, _) => Lit();
            MouseLeave += (_, _) => Lit();
            GotKeyboardFocus += (_, _) => Lit();
            LostKeyboardFocus += (_, _) => Lit();
            Lit();
        }

        public bool Held { set { _held = value; Lit(); } }
        public bool Target { set { _target = value; Lit(); } }

        void Lit()
        {
            _line.SetResourceReference(Shape.StrokeProperty, _held || _target ? "Red" : IsMouseOver || IsKeyboardFocused ? "Ink" : "Ink3");
            _line.StrokeThickness = _target ? 2.4 : 1.8;
        }

        public void Edit(bool on)
        {
            Tile.IsHitTestVisible = !on;
            Focusable = on;
            Cursor = on ? Cursors.SizeAll : null;
            if (on) Chrome.Visibility = Visibility.Visible;
            var fade = new DoubleAnimation(on ? 1 : 0, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 160 : 0));
            if (!on) fade.Completed += (_, _) => { if (!Focusable) Chrome.Visibility = Visibility.Collapsed; };
            Chrome.BeginAnimation(OpacityProperty, fade);
        }
    }

    /// <summary>Lays the tiles out again from the layout (tiles that didn't change are kept, and glide to their place).</summary>
    public void Build()
    {
        var spots = IslandLayout.Pack(_layout.Items);
        var keep = new HashSet<string>();
        foreach (var sp in spots)
        {
            var it = sp.Item;
            keep.Add(it.Key);
            if (!_slots.TryGetValue(it.Key, out var slot) || !Same(slot.Item, it))
            {
                if (slot != null) Children.Remove(slot);
                slot = MakeSlot(it);
                _slots[it.Key] = slot;
                Children.Add(slot);
                Place(slot, sp.X, sp.Y, animate: false);
            }
            else
            {
                slot.Item = it;
                Place(slot, sp.X, sp.Y, animate: true);
            }
        }
        foreach (var gone in _slots.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            Children.Remove(_slots[gone]);
            _slots.Remove(gone);
        }
        Height = Math.Max(IslandTiles.Cell, IslandTiles.Span(Math.Max(1, IslandLayout.Rows(spots))));
    }

    static bool Same(IslandLayout.Item a, IslandLayout.Item b) =>
        a.Kind == b.Kind && a.W == b.W && a.H == b.H && a.Name == b.Name && a.Target == b.Target && a.Inside.SequenceEqual(b.Inside);

    Slot MakeSlot(IslandLayout.Item it)
    {
        var slot = new Slot(it, IslandTiles.Make(it, i => Opened?.Invoke(i)));
        // its buttons, inside it: take it out, and (a widget) its size
        var remove = Badge("close", "Take " + Name(it) + " out", small: it.W == 1 && it.H == 1);
        remove.HorizontalAlignment = HorizontalAlignment.Right;
        remove.VerticalAlignment = VerticalAlignment.Top;
        remove.Click += (_, _) => _layout.Remove(slot.Item.Key);
        slot.Chrome.Children.Add(remove);
        if (IslandLayout.Of(it.Kind) is { Sizes.Length: > 1 })
        {
            var size = Badge("resize", "Make " + Name(it) + " bigger or smaller");
            size.HorizontalAlignment = HorizontalAlignment.Right;
            size.VerticalAlignment = VerticalAlignment.Bottom;
            size.Click += (_, _) => _layout.Resize(slot.Item.Key);
            slot.Chrome.Children.Add(size);
        }
        System.Windows.Automation.AutomationProperties.SetName(slot, Name(it));
        System.Windows.Automation.AutomationProperties.SetHelpText(slot, "Arrow keys move it, Delete takes it out.");
        slot.Edit(_editing);
        slot.PreviewMouseLeftButtonDown += (s, e) => Down(slot, e);
        slot.KeyDown += (_, e) => Key(slot, e);
        return slot;
    }

    static string Name(IslandLayout.Item it) => IslandLayout.Of(it.Kind)?.Name ?? it.Name;

    /// <summary>Arrows move the focused tile a place; Delete takes it out.</summary>
    void Key(Slot slot, KeyEventArgs e)
    {
        if (!_editing) return;
        int at = _layout.Items.ToList().FindIndex(i => i.Key == slot.Item.Key);
        if (at < 0) return;
        switch (e.Key)
        {
            case System.Windows.Input.Key.Left or System.Windows.Input.Key.Up: _layout.Move(slot.Item.Key, at - 1); break;
            case System.Windows.Input.Key.Right or System.Windows.Input.Key.Down: _layout.Move(slot.Item.Key, at + 1); break;
            case System.Windows.Input.Key.Delete or System.Windows.Input.Key.Back: _layout.Remove(slot.Item.Key); break;
            default: return;
        }
        e.Handled = true;
    }

    static Button Badge(string icon, string tip, bool small = false)
    {
        double s = small ? 22 : 26;
        var i = IslandIcons.Icon(icon, small ? 9 : 11);
        i.SetResourceReference(TextElement.ForegroundProperty, "Ink");
        var b = new Button { Style = Theme.StyleOf("BtnIcon"), Width = s, Height = s, Padding = new Thickness(0), Tag = s / 2, Content = i, ToolTip = tip, Margin = new Thickness(small ? 3 : 5), IsTabStop = false };
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        return b;
    }

    /// <summary>While editing: the grid in dots, and (while a tile is held) where it will land.</summary>
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (!_editing) return;
        var dot = TryFindResource("LineStrong") as Brush ?? Brushes.Gray;
        double g = IslandTiles.Gap / 2;
        int rows = (int)Math.Round((Height + IslandTiles.Gap) / Step);
        for (int r = 0; r <= rows; r++)
            for (int c = 0; c <= IslandLayout.Columns; c++)
                dc.DrawEllipse(dot, null, new Point(c * Step - g, r * Step - g), 1.2, 1.2);
        if (_held == null || !_dragging || _intoFolder != null) return;
        var spot = new Rect(GetLeft(_held), GetTop(_held), _held.Width, _held.Height);
        var pen = new Pen(TryFindResource("Red") as Brush ?? Brushes.Red, 1.6) { DashStyle = new DashStyle(new double[] { 0, 3 }, 0), DashCap = PenLineCap.Round };
        dc.DrawRoundedRectangle(TryFindResource("Tile") as Brush, pen, spot, IslandTiles.Radius, IslandTiles.Radius);
    }

    static void Place(Slot slot, int x, int y, bool animate)
    {
        double left = x * Step, top = y * Step;
        if (!animate || double.IsNaN(GetLeft(slot)))
        {
            SetLeft(slot, left);
            SetTop(slot, top);
            return;
        }
        double fromL = GetLeft(slot), fromT = GetTop(slot);
        if (Math.Abs(fromL - left) < 0.5 && Math.Abs(fromT - top) < 0.5) return;
        SetLeft(slot, left);
        SetTop(slot, top);
        // glide from where it was
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        slot.Shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromL - left + slot.Shift.X, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        slot.Shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromT - top + slot.Shift.Y, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    /// <summary>Tells the live tiles to show what's new.</summary>
    public void Refresh()
    {
        foreach (var s in _slots.Values) if (s.Tile is IIslandLive l) l.Refresh();
    }

    // ------------------------------------------------------------------ dragging

    Slot? _held;
    Point _downAt, _grabOffset;
    bool _dragging;
    List<IslandLayout.Item> _order = new();
    Slot? _intoFolder;
    long _swappedAt;

    void Down(Slot slot, MouseButtonEventArgs e)
    {
        if (!_editing || e.OriginalSource is DependencyObject d && InBadge(d, slot)) return;
        Begin(slot.Item.Key, e.GetPosition(this), e.GetPosition(slot));
        CaptureMouse();
        e.Handled = true;
    }

    /// <summary>A press on a tile (where on the board, and where on the tile).</summary>
    internal void Begin(string key, Point at, Point onTile)
    {
        if (!_slots.TryGetValue(key, out var slot)) return;
        _held = slot;
        _downAt = at;
        _grabOffset = onTile;
        _dragging = false;
    }

    static bool InBadge(DependencyObject d, Slot slot)
    {
        for (var x = d; x != null && x != slot; x = (x is Visual ? VisualTreeHelper.GetParent(x) : null) ?? LogicalTreeHelper.GetParent(x))
            if (x is ButtonBase) return true; // its own buttons (take out, size)
        return false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_held == null || e.LeftButton != MouseButtonState.Pressed) return;
        DragTo(e.GetPosition(this));
    }

    /// <summary>The pointer moved, with the button still down.</summary>
    internal void DragTo(Point p)
    {
        if (_held == null) return;
        if (!_dragging)
        {
            if ((p - _downAt).Length < 5) return;
            _dragging = true;
            _order = _layout.Items.ToList();
            SetZIndex(_held, 10);
            _held.Opacity = 0.94;
            _held.Held = true;
            Lift(_held, 1.04);
            InvalidateVisual();
            _held.Shift.BeginAnimation(TranslateTransform.XProperty, null);
            _held.Shift.BeginAnimation(TranslateTransform.YProperty, null);
        }
        // the held tile follows the pointer
        _held.Shift.X = p.X - _grabOffset.X - GetLeft(_held);
        _held.Shift.Y = p.Y - _grabOffset.Y - GetTop(_held);

        // over a folder (with an app): it goes in; over another tile: it takes that tile's place
        var over = _slots.Values.FirstOrDefault(s => s != _held && Hit(s, p, 0));
        if (over is { Item.IsFolder: true } && _held.Item.IsApp)
        {
            // an app over a folder: its middle takes it in; its edge does nothing (swapping there would
            // move the folder out from under the pointer)
            Folder(Hit(over, p, 0.2) && over.Item.Inside.Count < IslandLayout.MaxInFolder ? over : null); // a full one takes no more
            return;
        }
        Folder(null);
        if (over == null) return;
        int from = _order.FindIndex(i => i.Key == _held.Item.Key), to = _order.FindIndex(i => i.Key == over.Item.Key);
        if (from < 0 || to < 0 || from == to || Environment.TickCount64 - _swappedAt < 220) return; // a moment between swaps, so tiles don't flip back and forth
        _swappedAt = Environment.TickCount64;
        var it = _order[from];
        _order.RemoveAt(from);
        _order.Insert(to, it);
        foreach (var sp in IslandLayout.Pack(_order))
            if (_slots.TryGetValue(sp.Item.Key, out var s) && s != _held) Place(s, sp.X, sp.Y, animate: true);
        InvalidateVisual();
        // the held one's home moves too; keep it under the pointer
        var mine = IslandLayout.Pack(_order).First(sp => sp.Item.Key == _held.Item.Key);
        SetLeft(_held, mine.X * Step);
        SetTop(_held, mine.Y * Step);
        _held.Shift.X = p.X - _grabOffset.X - GetLeft(_held);
        _held.Shift.Y = p.Y - _grabOffset.Y - GetTop(_held);
        Height = Math.Max(Height, IslandTiles.Span(Math.Max(1, IslandLayout.Rows(IslandLayout.Pack(_order)))));
    }

    /// <summary>Picked up a little (or put down), springily.</summary>
    static void Lift(Slot s, double to)
    {
        var ease = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut };
        var ms = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? 220 : 0);
        s.Grow.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(to, ms) { EasingFunction = ease });
        s.Grow.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(to, ms) { EasingFunction = ease });
    }

    /// <summary>Within the tile, less a margin on each side (a fraction of its size).</summary>
    static bool Hit(Slot s, Point p, double inset)
    {
        double l = GetLeft(s) + s.Shift.X, t = GetTop(s) + s.Shift.Y;
        double dx = s.Width * inset, dy = s.Height * inset;
        return p.X >= l + dx && p.X <= l + s.Width - dx && p.Y >= t + dy && p.Y <= t + s.Height - dy;
    }

    void Folder(Slot? f)
    {
        if (f == _intoFolder) return;
        if (_intoFolder != null) _intoFolder.Target = false;
        _intoFolder = f;
        if (f != null)
        {
            f.Target = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        Release(commit: true);
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        Release(commit: false);
    }

    /// <summary>Let go: <paramref name="commit"/> keeps the move (false when the drag was cut off).</summary>
    internal void Release(bool commit)
    {
        var held = _held;
        if (held == null) return;
        _held = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        bool dragged = _dragging;
        _dragging = false;
        var folder = _intoFolder;
        Folder(null);
        SetZIndex(held, 0);
        held.Opacity = 1;
        held.Held = false;
        Lift(held, 1);
        InvalidateVisual();
        if (!dragged)
        {
            if (commit && held.Item.IsFolder) Opened?.Invoke(held.Item);
            return;
        }
        // drop: glide home
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        held.Shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(held.Shift.X, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        held.Shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(held.Shift.Y, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        if (!commit) { Build(); return; }
        if (folder != null) _layout.IntoFolder(held.Item.Key, folder.Item.Key);
        else
        {
            int at = _order.FindIndex(i => i.Key == held.Item.Key);
            if (at >= 0) _layout.Move(held.Item.Key, at);
        }
        Build();
    }
}

/// <summary>
/// The island's open face: a short header, then the tiles, a folder, or the list of things to add.
/// The real island and its copy in Settings are both one of these.
/// </summary>
public sealed class IslandPanel : Grid
{
    public const double Pad = 14, HeadHeight = 34, Room = 7;
    public static double Wide => IslandBoard.Wide + 2 * Pad;
    const int MaxRowsShown = 4;

    readonly IslandLayout _layout;
    readonly bool _inSettings;
    readonly IslandBoard _board;
    readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
    readonly Grid _head = new() { Height = HeadHeight };
    readonly Grid _scrollBox = new();
    readonly Border _shade = new() { Height = 30, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(230, 0, 0, 0), 90) };
    readonly ContentControl _body = new() { Focusable = false };
    string _folder = ""; // the open folder's key
    bool _picking, _editing;

    /// <summary>The gear: open the island's settings in Nyx.</summary>
    public event Action? SettingsWanted;

    /// <summary>The eye: hide the island (Nyx's tray icon and Settings bring it back).</summary>
    public event Action? HideWanted;

    /// <summary>The size buttons while editing: so many percent bigger (or smaller); returns the new size.</summary>
    public Func<int, int>? SizeStep;

    /// <summary>Its size may have changed (another page, another row of tiles).</summary>
    public event Action? Resized;

    /// <summary>Editing started or stopped (the island stays open while editing).</summary>
    public event Action<bool>? EditingChanged;

    public IslandPanel(IslandLayout layout, bool inSettings)
    {
        _layout = layout;
        _inSettings = inSettings;
        _editing = inSettings;
        Width = Wide;
        Margin = new Thickness(0);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _head.Margin = new Thickness(Pad, Pad - 4, Pad, 0);
        Children.Add(_head);
        _body.Margin = new Thickness(Pad - Room, 0, Pad - Room, Pad - Room); // room for the edit badges, which stick out
        SetRow(_body, 1);
        Children.Add(_body);
        _board = new IslandBoard(layout) { Editing = _editing, Margin = new Thickness(Room) };
        _board.Opened += it => OpenFolder(it.Key);
        _scroll.Content = _board;
        _scroll.ScrollChanged += (_, _) => More();
        _shade.SetResourceReference(Border.BackgroundProperty, "Clear");
        _scrollBox.Children.Add(_scroll);
        _scrollBox.Children.Add(_shade);
        Show();
        _layout.Changed += OnLayout;
        IslandData.Changed += OnData;
        Unloaded += (_, _) => { _layout.Changed -= OnLayout; IslandData.Changed -= OnData; };
        Loaded += (_, _) => { _layout.Changed -= OnLayout; IslandData.Changed -= OnData; _layout.Changed += OnLayout; IslandData.Changed += OnData; Show(); };
    }

    /// <summary>Stops listening (its window is closing).</summary>
    public void Detach() { _layout.Changed -= OnLayout; IslandData.Changed -= OnData; }

    /// <summary>The island's colour, for the shade at the bottom of a long list.</summary>
    public void SetBody(Color body) =>
        _shade.Background = new LinearGradientBrush(Color.FromArgb(0, body.R, body.G, body.B), Color.FromArgb(230, body.R, body.G, body.B), 90);

    void OnLayout()
    {
        _board.Build();
        if (_folder.Length > 0 && _layout.Find(_folder) == null) _folder = "";
        if (_picking) FillApps(_folder); // keep the search and the place in the list
        else Show();
    }

    void OnData() { if (IsVisible) _board.Refresh(); }

    /// <summary>Called every second while it's on screen (music progress, the clock).</summary>
    public void Tick()
    {
        _board.Refresh();
        if (_layout.Has("mute")) IslandData.ReadMute(); // someone may have muted it elsewhere
    }

    public bool Editing
    {
        get => _editing;
        set
        {
            if (_inSettings || _editing == value) return;
            _editing = value;
            _board.Editing = value;
            if (!value) _picking = false;
            Show();
            EditingChanged?.Invoke(value);
        }
    }

    /// <summary>Back to the tiles (the island closing).</summary>
    public void Home()
    {
        _folder = "";
        _picking = false;
        if (!_inSettings) { _editing = false; _board.Editing = false; }
        Show();
    }

    void OpenFolder(string key)
    {
        _folder = key;
        _picking = false;
        Show();
    }

    // ------------------------------------------------------------------ what's showing

    void Show()
    {
        _head.Children.Clear();
        _folderBox = null;
        var folder = _folder.Length > 0 ? _layout.Find(_folder) : null;
        if (folder == null) _folder = "";
        if (_picking) ShowPicker(folder);
        else if (folder != null) ShowFolder(folder);
        else ShowTiles();
        Resized?.Invoke();
    }

    static TextBlock HeadText(string s)
    {
        var t = IslandTiles.Text(s, 12.5, "Ink2", FontWeights.SemiBold);
        t.VerticalAlignment = VerticalAlignment.Center;
        return t;
    }

    Button Pill(string text, string icon, Action click, bool ink = false)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal };
        if (icon.Length > 0)
        {
            var i = IslandIcons.Icon(icon, 13);
            i.SetResourceReference(TextElement.ForegroundProperty, ink ? "OnInk" : "Ink");
            i.Margin = new Thickness(0, 0, 6, 0);
            s.Children.Add(i);
        }
        s.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button { Content = s, Height = 28, Padding = new Thickness(12, 0, 12, 0), FontSize = 12, Tag = 14.0, Margin = new Thickness(6, 0, 0, 0) };
        if (ink) b.Style = Theme.StyleOf("BtnInk");
        b.Height = 28; b.Padding = new Thickness(12, 0, 12, 0); b.FontSize = 12; b.Tag = 14.0;
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Size − 100% + : the whole island, from here.</summary>
    StackPanel SizeRow()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
        var label = HeadText("Size");
        label.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(label);
        var pct = HeadText(SizeStep!(0) + "%");
        pct.Width = 44;
        pct.TextAlignment = TextAlignment.Center;
        pct.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        Typography.SetNumeralAlignment(pct, FontNumeralAlignment.Tabular);
        row.Children.Add(IslandTiles.RoundIcon("minus", () => pct.Text = SizeStep(-10) + "%", "Smaller", 28, 14));
        row.Children.Add(pct);
        row.Children.Add(IslandTiles.RoundIcon("plus", () => pct.Text = SizeStep(10) + "%", "Bigger", 28, 14));
        return row;
    }

    /// <summary>Reset asks once more first: it takes your folders away too.</summary>
    Button ResetPill()
    {
        Button? b = null;
        var sure = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        b = Pill("Reset", "reset", () =>
        {
            if (sure.IsEnabled) { sure.Stop(); _layout.Reset(); return; }
            sure.Start();
            if (b!.Content is StackPanel s && s.Children[^1] is TextBlock t) t.Text = "Reset everything?";
        });
        b.ToolTip = "Back to the tiles it started with";
        sure.Tick += (_, _) => { sure.Stop(); if (b.Content is StackPanel s && s.Children[^1] is TextBlock t) t.Text = "Reset"; };
        return b;
    }

    StackPanel Right(params UIElement[] items)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) s.Children.Add(i);
        _head.Children.Add(s);
        return s;
    }

    void ShowTiles()
    {
        if (_inSettings) _head.Children.Add(HeadText("Drag to move · drop an app on a folder"));
        else if (_editing && SizeStep != null) _head.Children.Add(SizeRow());
        else _head.Children.Add(HeadText(_editing ? "Editing the island" : DateTime.Now.ToString("dddd d MMMM")));
        if (_editing)
            Right(Pill("Add", "plus", () => { _picking = true; Show(); }),
                  _inSettings ? ResetPill() : Pill("Done", "check", () => Editing = false, ink: true));
        else
            Right(IslandTiles.RoundIcon("pencil", () => Editing = true, "Edit the island", 28, 14),
                  IslandTiles.RoundIcon("eyeoff", () => HideWanted?.Invoke(), "Hide the island", 28, 14),
                  IslandTiles.RoundIcon("settings", () => SettingsWanted?.Invoke(), "Island settings", 28, 14));
        _scroll.MaxHeight = _inSettings ? double.PositiveInfinity : IslandTiles.Span(MaxRowsShown) + 2 * Room; // Settings shows it all
        if (_layout.Items.Count == 0)
        {
            var empty = IslandTiles.Text("Nothing here yet. Press Add to put widgets, actions and apps in.", 12.5, "Ink3");
            empty.TextWrapping = TextWrapping.Wrap;
            empty.Margin = new Thickness(2, 6, 2, 12);
            var box = new StackPanel { Margin = new Thickness(Room) };
            box.Children.Add(empty);
            if (!_editing) { var add = Pill("Add something", "plus", () => { Editing = true; _picking = true; Show(); }); add.HorizontalAlignment = HorizontalAlignment.Left; add.Margin = new Thickness(0); box.Children.Add(add); }
            _body.Content = box;
            return;
        }
        _body.Content = _scrollBox;
        Dispatcher.InvokeAsync(More, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>A shade at the bottom while there's more to scroll to.</summary>
    void More() => _shade.Visibility = _scroll.ScrollableHeight > 1 && _scroll.VerticalOffset < _scroll.ScrollableHeight - 1 ? Visibility.Visible : Visibility.Collapsed;

    // ------------------------------------------------------------------ a folder

    TextBox? _folderBox;
    WrapPanel? _folderApps;

    void ShowFolder(IslandLayout.Item f)
    {
        var back = IslandTiles.RoundIcon("back", () => { _folder = ""; Show(); }, "Back", 28, 14);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        _head.Children.Add(back);
        if (_editing)
        {
            _folderBox = new TextBox { Text = f.Name, MaxLength = IslandLayout.MaxName, Height = 28, MinHeight = 0, FontSize = 12.5, Padding = new Thickness(10, 0, 10, 0), Width = 180, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(36, 0, 0, 0), Tag = "Folder name" };
            System.Windows.Automation.AutomationProperties.SetName(_folderBox, "Folder name");
            var key = f.Key;
            var box = _folderBox; // (the field is cleared when the view changes, which can come before the box loses focus)
            void Save() { if (_layout.Find(key)?.Name != box.Text.Trim()) _layout.Rename(key, box.Text); }
            _folderBox.LostKeyboardFocus += (_, _) => Save();
            _folderBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Save(); Keyboard.ClearFocus(); } };
            _head.Children.Add(_folderBox);
            Right(Pill("Add apps", "plus", () => { _picking = true; Show(); }),
                  _inSettings ? Pill("Done", "check", () => { _folder = ""; Show(); }, ink: true) : Pill("Done", "check", () => Editing = false, ink: true));
        }
        else
        {
            var name = HeadText(f.Name);
            name.Margin = new Thickness(36, 0, 0, 0);
            _head.Children.Add(name);
        }
        _folderApps = new WrapPanel { Width = IslandBoard.Wide + IslandTiles.Gap, Margin = new Thickness(Room, Room, 0, 0) };
        foreach (var a in f.Inside)
        {
            var app = a;
            var tile = new IslandTiles.AppButton(app, () => IslandData.Open(app)) { Width = IslandTiles.Cell, Height = IslandTiles.Cell };
            var holder = new Grid { Margin = new Thickness(0, 0, IslandTiles.Gap, IslandTiles.Gap) };
            holder.Children.Add(tile);
            if (_editing)
            {
                tile.IsHitTestVisible = false;
                var badges = new Grid();
                var remove = SmallBadge("close", "Take out of the folder", () => _layout.RemoveFromFolder(f.Key, app.Target));
                remove.HorizontalAlignment = HorizontalAlignment.Left; remove.VerticalAlignment = VerticalAlignment.Top; remove.Margin = new Thickness(-6, -6, 0, 0);
                badges.Children.Add(remove);
                var outBtn = SmallBadge("out", "Put it back on the island", () => _layout.OutOfFolder(f.Key, app.Target));
                outBtn.HorizontalAlignment = HorizontalAlignment.Right; outBtn.VerticalAlignment = VerticalAlignment.Bottom; outBtn.Margin = new Thickness(0, 0, -6, -6);
                badges.Children.Add(outBtn);
                holder.Children.Add(badges);
            }
            _folderApps.Children.Add(holder);
        }
        FrameworkElement content = _folderApps;
        if (f.Inside.Count == 0)
        {
            var s = new StackPanel { Margin = new Thickness(Room) };
            var t = IslandTiles.Text(_editing ? "An empty folder. Add apps to it, or drag apps onto it on the island." : "This folder is empty.", 12.5, "Ink3");
            t.TextWrapping = TextWrapping.Wrap;
            t.Margin = new Thickness(2, 6, 2, 12);
            s.Children.Add(t);
            if (!_editing) { var edit = Pill("Add apps", "plus", () => { Editing = true; _picking = true; Show(); }); edit.HorizontalAlignment = HorizontalAlignment.Left; edit.Margin = new Thickness(0); s.Children.Add(edit); }
            content = s;
        }
        _body.Content = new ScrollViewer { Content = content, MaxHeight = IslandTiles.Span(MaxRowsShown) + 2 * Room, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
    }

    static Button SmallBadge(string icon, string tip, Action click)
    {
        var i = IslandIcons.Icon(icon, 10);
        i.SetResourceReference(TextElement.ForegroundProperty, "OnInk");
        var b = new Button { Width = 22, Height = 22, Padding = new Thickness(0), Tag = 11.0, Content = i, ToolTip = tip, BorderThickness = new Thickness(2) };
        b.SetResourceReference(Control.BackgroundProperty, "Ink");
        b.SetResourceReference(Control.BorderBrushProperty, "Tile");
        System.Windows.Automation.AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => click();
        return b;
    }

    // ------------------------------------------------------------------ adding

    TextBox? _search;
    StackPanel? _appList;
    List<LaptopApps.App>? _apps;

    void ShowPicker(IslandLayout.Item? folder)
    {
        var back = IslandTiles.RoundIcon("back", () => { _picking = false; Show(); }, "Back", 28, 14);
        back.HorizontalAlignment = HorizontalAlignment.Left;
        _head.Children.Add(back);
        var title = HeadText(folder != null ? "Add apps to " + folder.Name : "Add to the island");
        title.Margin = new Thickness(36, 0, 0, 0);
        _head.Children.Add(title);
        Right(Pill("Done", "check", () => { _picking = false; Show(); }, ink: true));

        var stack = new StackPanel { Margin = new Thickness(Room, 0, Room, Room) };
        if (folder == null)
        {
            var widgets = _layout.Missing.Where(k => k.Widget).ToList();
            var actions = _layout.Missing.Where(k => !k.Widget).ToList();
            if (widgets.Count > 0) { stack.Children.Add(Section("Widgets")); stack.Children.Add(Chips(widgets)); }
            if (actions.Count > 0) { stack.Children.Add(Section("Actions")); stack.Children.Add(Chips(actions)); }
            stack.Children.Add(Section("Folders"));
            var nf = Pill("New folder", "folder", () =>
            {
                var key = _layout.AddFolder("Folder " + (_layout.Items.Count(i => i.IsFolder) + 1));
                if (key.Length > 0) { _picking = false; _folder = key; Show(); }
            });
            nf.HorizontalAlignment = HorizontalAlignment.Left;
            nf.Margin = new Thickness(0, 0, 0, 4);
            nf.IsEnabled = !_layout.Full;
            stack.Children.Add(nf);
        }
        stack.Children.Add(Section(folder != null ? "Apps" : "Apps on this laptop"));
        _search = new TextBox { Tag = "Search apps", Height = 32, MinHeight = 0, FontSize = 12.5, Padding = new Thickness(12, 0, 12, 0), Margin = new Thickness(0, 0, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetName(_search, "Search apps");
        stack.Children.Add(_search);
        _appList = new StackPanel();
        stack.Children.Add(_appList);
        var fKey = folder?.Key ?? "";
        _search.TextChanged += (_, _) => FillApps(fKey);
        if (_layout.Full && folder == null) stack.Children.Insert(0, Note("The island is full. Take something out to add more."));
        _body.Content = new ScrollViewer { Content = stack, Height = IslandTiles.Span(MaxRowsShown) + 2 * Room, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        FillApps(fKey);
        if (_apps == null) LoadApps(fKey);
    }

    async void LoadApps(string folderKey)
    {
        var list = await Task.Run(LaptopApps.List);
        _apps = list;
        if (_picking && (_folder == folderKey)) FillApps(folderKey);
    }

    bool _waitingIcons;

    void FillApps(string folderKey)
    {
        if (_appList == null) return;
        _appList.Children.Clear();
        if (_apps == null) { _appList.Children.Add(Note("Reading your apps…")); return; }
        var folder = folderKey.Length > 0 ? _layout.Find(folderKey) : null;
        string q = _search?.Text.Trim() ?? "";
        var match = _apps.Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        var shown = match.Take(60).ToList();
        bool full = folder != null ? folder.Inside.Count >= IslandLayout.MaxInFolder : _layout.Full;
        if (full) _appList.Children.Add(Note(folder != null ? $"This folder is full ({IslandLayout.MaxInFolder} apps). Take one out to add another." : "The island is full. Take something out to add more."));
        if (shown.Count == 0) { _appList.Children.Add(Note(q.Length > 0 ? "No app called that." : "No apps found.")); return; }
        foreach (var a in shown)
        {
            var app = new IslandLayout.App(a.Name, a.Parsing);
            bool have = folder != null ? folder.Inside.Any(x => x.Target.Equals(a.Parsing, StringComparison.OrdinalIgnoreCase)) : _layout.HasApp(a.Parsing);
            var row = new DockPanel();
            var pic = IslandIcons.AppPic(a.Parsing);
            var img = new Image { Width = 22, Height = 22, Source = pic, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(img, Dock.Left);
            row.Children.Add(img);
            var mark = IslandIcons.Icon(have ? "check" : "plus", 14);
            mark.SetResourceReference(TextElement.ForegroundProperty, have ? "Online" : "Ink2");
            DockPanel.SetDock(mark, Dock.Right);
            row.Children.Add(mark);
            row.Children.Add(IslandTiles.Text(a.Name, 12.5));
            var b = new Button { Content = row, Height = 36, Tag = 12.0, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch, FontWeight = FontWeights.Normal, IsEnabled = !have && !full, ToolTip = have ? "Already added" : "Add " + a.Name };
            b.SetResourceReference(Control.BackgroundProperty, "Tile2");
            System.Windows.Automation.AutomationProperties.SetName(b, (have ? "Already added: " : "Add ") + a.Name);
            b.Click += (_, _) =>
            {
                if (folderKey.Length > 0) _layout.AddToFolder(folderKey, app);
                else _layout.AddApp(app);
                FillApps(folderKey);
            };
            _appList.Children.Add(b);
        }
        if (match.Count > shown.Count) _appList.Children.Add(Note($"{match.Count - shown.Count} more. Type a name to find one."));
        if (!IslandIcons.AppsLoaded && !_waitingIcons)
        {
            _waitingIcons = true; // once, however much is typed meanwhile
            void Ready() { IslandIcons.AppsReady -= Ready; _waitingIcons = false; if (_picking) FillApps(_folder); }
            IslandIcons.AppsReady += Ready;
        }
    }

    static TextBlock Section(string s)
    {
        var t = IslandTiles.Text(s.ToUpperInvariant(), 10.5, "Ink3", FontWeights.SemiBold);
        t.Margin = new Thickness(2, 10, 0, 8);
        return t;
    }

    static TextBlock Note(string s)
    {
        var t = IslandTiles.Text(s, 12, "Ink3");
        t.TextWrapping = TextWrapping.Wrap;
        t.Margin = new Thickness(2, 0, 2, 8);
        return t;
    }

    WrapPanel Chips(IEnumerable<IslandLayout.Kind> kinds)
    {
        var w = new WrapPanel();
        foreach (var k in kinds)
        {
            var s = new StackPanel { Orientation = Orientation.Horizontal };
            var i = IslandIcons.Icon(k.Icon, 14);
            i.SetResourceReference(TextElement.ForegroundProperty, "Ink");
            i.Margin = new Thickness(0, 0, 8, 0);
            s.Children.Add(i);
            s.Children.Add(new TextBlock { Text = k.Name, VerticalAlignment = VerticalAlignment.Center });
            var b = new Button { Content = s, Height = 32, Padding = new Thickness(12, 0, 14, 0), Tag = 16.0, FontSize = 12, Margin = new Thickness(0, 0, 6, 6), ToolTip = k.About, IsEnabled = !_layout.Full };
            System.Windows.Automation.AutomationProperties.SetName(b, "Add " + k.Name);
            var id = k.Id;
            b.Click += (_, _) => { _layout.Add(id); Show(); };
            w.Children.Add(b);
        }
        return w;
    }
}
