using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace PhoneBridge;

/// <summary>
/// How long to focus, as a ring of dots you drag round like a kitchen timer, the time in the
/// middle, a few lengths in one click, then Start. The steps grow with the time (five minutes
/// up to two hours, then a quarter, a half, and whole hours up to a day), so short times stay
/// exact and a whole day fits one ring. The same dial as on the phone.
/// </summary>
public sealed class FocusDialControl : FrameworkElement
{
    public const int Step = 5, Max = 24 * 60;
    /// <summary>Every length the dial can stop at, in order.</summary>
    public static readonly int[] Values = Enumerable.Range(1, 24).Select(i => i * 5)
        .Concat(Enumerable.Range(1, 8).Select(i => 120 + i * 15))
        .Concat(Enumerable.Range(1, 8).Select(i => 240 + i * 30))
        .Concat(Enumerable.Range(1, 16).Select(i => 480 + i * 60)).ToArray();
    static readonly int Dots = Values.Length;
    static readonly HashSet<int> Marks = new() { 60, 120, 240, 480, 720, Max };

    /// <summary>The nearest length the dial can show.</summary>
    public static int Snap(int m) => Values.MinBy(v => Math.Abs(v - m));

    /// <summary>The next or previous length.</summary>
    public static int StepFrom(int m, int by) => Values[Math.Clamp(Array.IndexOf(Values, Snap(m)) + by, 0, Dots - 1)];

    int _minutes = 30;
    public int Minutes
    {
        get => _minutes;
        set { int v = Snap(value); if (v == _minutes) return; _minutes = v; InvalidateVisual(); Changed?.Invoke(v); }
    }
    public event Action<int>? Changed;

    public FocusDialControl()
    {
        Width = Height = 248;
        Focusable = true;
        Cursor = Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(this, "How long. Arrow keys change it a step at a time.");
    }

    /// <summary>A pointer at <paramref name="angle"/> (0 at the top, clockwise) as minutes, held at the ends rather than jumping across.</summary>
    public static int MinutesAt(double angle, int was)
    {
        int i = (int)Math.Round(angle / 360.0 * Dots);
        if (i == 0) i = Dots;
        int wasAt = Array.IndexOf(Values, Snap(was)) + 1;
        if (wasAt >= Dots - 6 && i <= 6) return Max;
        if (wasAt <= 6 && i >= Dots - 6) return Values[0];
        return Values[Math.Clamp(i, 1, Dots) - 1];
    }

    protected override void OnRender(DrawingContext dc)
    {
        var ink = (Brush)FindResource("Ink");
        var off = (Brush)FindResource("LineStrong");
        var red = (Brush)FindResource("Red");
        double cx = ActualWidth / 2, cy = ActualHeight / 2, ring = Math.Min(cx, cy) - 12;
        int lit = Array.IndexOf(Values, _minutes) + 1;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // the whole face takes the pointer
        for (int i = 0; i < Dots; i++)
        {
            double a = ((i + 1) * 360.0 / Dots - 90) * Math.PI / 180;
            var at = new Point(cx + ring * Math.Cos(a), cy + ring * Math.Sin(a));
            bool head = i == lit - 1, on = i < lit;
            double r = head ? 6.5 : Marks.Contains(Values[i]) ? 3.6 : 2.7;
            dc.DrawEllipse(head ? red : on ? ink : off, null, at, r, r);
        }
    }

    void Follow(Point p)
    {
        double ang = (Math.Atan2(p.Y - ActualHeight / 2, p.X - ActualWidth / 2) * 180 / Math.PI + 90 + 360) % 360;
        Minutes = MinutesAt(ang, _minutes);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Focus(); CaptureMouse(); Follow(e.GetPosition(this)); e.Handled = true; }
    protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Follow(e.GetPosition(this)); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnMouseWheel(MouseWheelEventArgs e) { Minutes = StepFrom(_minutes, e.Delta > 0 ? 1 : -1); e.Handled = true; }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key is Key.Right or Key.Up) { Minutes = StepFrom(_minutes, 1); e.Handled = true; }
        else if (e.Key is Key.Left or Key.Down) { Minutes = StepFrom(_minutes, -1); e.Handled = true; }
        else if (e.Key == Key.PageUp) { Minutes = StepFrom(_minutes, 6); e.Handled = true; }
        else if (e.Key == Key.PageDown) { Minutes = StepFrom(_minutes, -6); e.Handled = true; }
    }

    /// <summary>"45 min", "1 h", "1 h 30 min".</summary>
    public static string Label(int m) => m < 60 ? m + " min" : m % 60 == 0 ? m / 60 + " h" : m / 60 + " h " + m % 60 + " min";
}

/// <summary>The panel with the dial: start Focus, or (with an "editing" title) pick a length for a quick button.</summary>
public sealed class FocusPicker : Window
{
    readonly FocusDialControl _dial = new();
    readonly DotText _big = new() { Dot = 4.5, HorizontalAlignment = HorizontalAlignment.Center };
    readonly TextBlock _unit = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), FontSize = 11 };
    readonly TextBlock _ends = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0), FontSize = 12 };
    readonly Button _go;
    readonly bool _editing;
    bool _closing;

    /// <param name="start">Minutes the dial starts at.</param>
    /// <param name="chosen">What was picked (minutes; 0: until you end it).</param>
    /// <param name="editing">For a quick button: its name. Then there's Save instead of Start.</param>
    /// <param name="end">Shown while Focus is on: ends it.</param>
    public FocusPicker(int start, Action<int> chosen, string? editing = null, string? onNow = null, Action? end = null)
    {
        _editing = editing != null;
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = (FontFamily)FindResource("UiFont");
        SetResourceReference(ForegroundProperty, "Ink");
        Title = "Focus";

        var card = new Border { CornerRadius = new CornerRadius(22), BorderThickness = new Thickness(1), Padding = new Thickness(22, 20, 22, 18), Margin = new Thickness(14), Width = 320 };
        card.SetResourceReference(Border.BackgroundProperty, "Tile");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        card.Effect = new DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.45, Direction = 270 };
        var stack = new StackPanel();
        card.Child = stack;
        Content = card;

        var cap = new TextBlock { Text = editing ?? "Focus" };
        cap.SetResourceReference(StyleProperty, "Cap");
        stack.Children.Add(cap);
        var sub = new TextBlock
        {
            Text = _editing ? "Pick the length this button starts." : "Nothing from your phone pops up for a while. It all waits in Nyx, with one summary at the end. Calls still come through.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), FontSize = 12
        };
        sub.SetResourceReference(StyleProperty, "Sub");
        stack.Children.Add(sub);
        if (onNow != null)
        {
            var now = new TextBlock { Text = onNow, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 0) };
            now.SetResourceReference(TextBlock.ForegroundProperty, "Red");
            stack.Children.Add(now);
        }

        // the dial, the time inside it
        var face = new Grid { Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        face.Children.Add(_dial);
        var middle = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        _big.SetResourceReference(DotText.ForegroundProperty, "Ink");
        _unit.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        _ends.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        middle.Children.Add(_big); middle.Children.Add(_unit); middle.Children.Add(_ends);
        face.Children.Add(middle);
        stack.Children.Add(face);

        // a few lengths in one click
        var presets = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        foreach (int m in new[] { 15, 30, 60, 120, 240, 480, 1440 })
        {
            var b = new Button { Content = m < 60 || m % 60 != 0 ? m + " min" : m / 60 + " h", Height = 30, Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(3), Tag = "14" };
            b.SetResourceReference(StyleProperty, "BtnQuiet");
            int mm = m;
            b.Click += (_, _) => _dial.Minutes = mm;
            presets.Children.Add(b);
        }
        stack.Children.Add(presets);

        _go = new Button { Height = 40, Margin = new Thickness(0, 14, 0, 0), Tag = "14", HorizontalAlignment = HorizontalAlignment.Stretch };
        _go.SetResourceReference(StyleProperty, "BtnInk");
        _go.Click += (_, _) => { chosen(_dial.Minutes); Dismiss(); };
        stack.Children.Add(_go);
        if (!_editing)
        {
            var forever = new Button { Content = "Until I end it", Height = 36, Margin = new Thickness(0, 6, 0, 0), Tag = "14", HorizontalAlignment = HorizontalAlignment.Stretch };
            forever.SetResourceReference(StyleProperty, "BtnQuiet");
            forever.Click += (_, _) => { chosen(0); Dismiss(); };
            stack.Children.Add(forever);
            if (end != null)
            {
                var stop = new Button { Content = "End focus", Height = 36, Margin = new Thickness(0, 6, 0, 0), Tag = "14", HorizontalAlignment = HorizontalAlignment.Stretch };
                stop.SetResourceReference(StyleProperty, "BtnQuiet");
                stop.SetResourceReference(Button.ForegroundProperty, "Red");
                stop.Click += (_, _) => { end(); Dismiss(); };
                stack.Children.Add(stop);
            }
        }

        _dial.Changed += Show;
        _dial.Minutes = start;
        Show(_dial.Minutes);
        Deactivated += (_, _) => Dismiss();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Dismiss(); };
        Loaded += (_, _) => { _dial.Focus(); Place(); };
    }

    void Show(int m)
    {
        _big.Text = m < 60 ? m.ToString() : m / 60 + ":" + (m % 60).ToString("00");
        _unit.Text = m < 60 ? "MINUTES" : "HOURS";
        var at = DateTime.Now.AddMinutes(m);
        _ends.Text = _editing ? FocusDialControl.Label(m) : "until " + (at.Date == DateTime.Today ? at.ToString("t") : at.ToString("ddd") + " " + at.ToString("t"));
        _go.Content = (_editing ? "Save: " : "Focus for ") + FocusDialControl.Label(m);
        System.Windows.Automation.AutomationProperties.SetHelpText(_dial, FocusDialControl.Label(m));
    }

    /// <summary>By the pointer (where you clicked), kept on that screen.</summary>
    void Place()
    {
        var p = System.Windows.Forms.Control.MousePosition;
        var area = System.Windows.Forms.Screen.FromPoint(p).WorkingArea; // in pixels, like the pointer
        var src = PresentationSource.FromVisual(this);
        double sx = src?.CompositionTarget?.TransformFromDevice.M11 ?? 1, sy = src?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
        Left = Within(p.X * sx - ActualWidth / 2, ActualWidth, area.Left * sx, area.Right * sx);
        Top = Within(p.Y * sy - 40, ActualHeight, area.Top * sy, area.Bottom * sy);
    }

    /// <summary>Moved as little as it takes to fit between the two edges; what's too long for that starts at the first one.</summary>
    internal static double Within(double at, double length, double from, double to) => Math.Max(from, Math.Min(at, to - length));

    void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        try { Close(); } catch { }
    }
}
