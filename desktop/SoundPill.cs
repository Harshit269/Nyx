using System.Globalization;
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
/// The round speaker button over a mirrored phone: a click mutes, and while the pointer is on it
/// a volume bar slides out to its left. Drag or click the bar, or scroll anywhere on the button.
/// The level is remembered for the next mirror.
/// </summary>
public sealed class SoundPill : Border
{
    public const double Round = 36, BarW = 104, Open = Round + 14 + BarW + 6 + 34 + 8 + 2; // closed and opened widths (the last 2: its border)
    static readonly Color Red = Color.FromRgb(0xEB, 0x2F, 0x37);

    readonly DispatcherTimer _collapse = new() { Interval = TimeSpan.FromMilliseconds(900) };
    readonly Grid _bar = new() { Width = BarW, Height = 22, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = "Mirror volume: drag, click or scroll" };
    readonly Rectangle _fill = new() { Height = 4, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Ellipse _knob = new() { Width = 12, Height = 12, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _pct = new() { Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Width = 34,
                                      TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.9, Margin = new Thickness(6, 0, 0, 0) };
    readonly Button _btn = new() { Width = Round, Height = Round, Padding = new Thickness(0), Cursor = Cursors.Hand, Focusable = false };
    readonly StackPanel _extra = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0),
                                         Opacity = 0, IsHitTestVisible = false };
    readonly string _playingTip, _mutedTip;
    bool _dragging, _over;

    public double Level { get; private set; } = Saved();
    public bool Muted { get; private set; }
    public bool Silent => Muted || Level <= 0;
    /// <summary>The volume bar is out.</summary>
    public bool IsOpen { get; private set; }
    /// <summary>The level or the mute was just changed here.</summary>
    public event Action? Changed;

    /// <summary>The tips say what a click does while the sound plays here, and while it's muted.</summary>
    public SoundPill(string playingTip, string mutedTip)
    {
        (_playingTip, _mutedTip) = (playingTip, mutedTip);

        // the bar: a faint track, a white fill up to the level, and a round knob
        _bar.Children.Add(new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)) });
        _bar.Children.Add(_fill);
        _bar.Children.Add(_knob);
        _bar.MouseLeftButtonDown += (_, e) => { _dragging = true; _bar.CaptureMouse(); FromPointer(e); e.Handled = true; };
        _bar.MouseMove += (_, e) => { if (_dragging) FromPointer(e); };
        _bar.MouseLeftButtonUp += (_, _) => _bar.ReleaseMouseCapture();
        _bar.LostMouseCapture += (_, _) => { _dragging = false; Save(); if (!_over) _collapse.Start(); }; // let go, the mirror closed, or something else took the pointer

        _extra.Children.Add(_bar);
        _extra.Children.Add(_pct);
        var row = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(_btn, Dock.Right);
        row.Children.Add(_btn);
        DockPanel.SetDock(_extra, Dock.Right);
        row.Children.Add(_extra);

        Child = row;
        Width = Height = Round;
        CornerRadius = new CornerRadius(Round / 2);
        HorizontalAlignment = HorizontalAlignment.Right;
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.FromArgb(0xC7, 0x10, 0x10, 0x10));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.35, Color = Colors.Black };

        _btn.Template = RoundTemplate();
        _btn.Click += (_, _) => Toggle();
        _collapse.Tick += (_, _) => { _collapse.Stop(); if (!_dragging && !_over) Slide(false); };
        MouseWheel += (_, e) => { SetLevel(Level + (e.Delta > 0 ? 0.05 : -0.05)); Save(); e.Handled = true; }; // 5% a notch
        MouseEnter += (_, _) => Over(true);
        MouseLeave += (_, _) => Over(false);
        Paint();
    }

    /// <summary>The pointer is on it (the bar slides out) or has left (it goes back in a moment later).</summary>
    public void Over(bool on)
    {
        if (on == _over) return;
        _over = on;
        if (on) { _collapse.Stop(); Slide(true); }
        else if (!_dragging) _collapse.Start();
    }

    void Slide(bool open)
    {
        if (open == IsOpen) return;
        IsOpen = open;
        BeginAnimation(WidthProperty, new DoubleAnimation(open ? Open : Round, TimeSpan.FromMilliseconds(open ? 220 : 180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        _extra.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 1 : 0, TimeSpan.FromMilliseconds(open ? 200 : 120))
            { BeginTime = open ? TimeSpan.FromMilliseconds(60) : TimeSpan.Zero });
        _extra.IsHitTestVisible = open;
    }

    void FromPointer(MouseEventArgs e) => SetLevel((e.GetPosition(_bar).X - 6) / (BarW - 12));

    public void SetLevel(double v)
    {
        Level = Math.Round(Math.Clamp(v, 0, 1), 2);
        if (Level > 0) Muted = false; // turning it up unmutes, like Windows' own slider
        Paint();
        Changed?.Invoke();
    }

    public void Toggle()
    {
        Muted = !Silent;
        if (!Muted && Level < 0.05) { Level = 0.3; Save(); } // unmuting a bar at zero would still be silent
        Paint();
        Changed?.Invoke();
    }

    /// <summary>Shows this instead of what a click does, until the next change.</summary>
    public void Say(string tip) => _btn.ToolTip = tip;

    static double Saved() => double.TryParse(AppPrefs.GetText("mirrorVolume", "1"), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 0, 1) : 1;

    void Save() => AppPrefs.SetText("mirrorVolume", Level.ToString("0.00", CultureInfo.InvariantCulture));

    void Paint()
    {
        // the speaker: crossed out and red when silent, one or two waves by level
        string waves = Level < 0.34 ? "" : Level < 0.67 ? " M15.5 8.5a5 5 0 0 1 0 7" : " M15.5 8.5a5 5 0 0 1 0 7 M19 5a10 10 0 0 1 0 14";
        _btn.Content = new Path
        {
            Data = Geometry.Parse("M11 5 6 9H2v6h4l5 4V5z" + (Silent ? " M22 9l-6 6 M16 9l6 6" : waves)),
            Stroke = Silent ? new SolidColorBrush(Red) : Brushes.White,
            StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 16, Height = 16, Stretch = Stretch.Uniform
        };
        _btn.ToolTip = Silent ? _mutedTip : _playingTip;
        AutomationProperties.SetName(_btn, Silent ? "Unmute" : "Mute");
        double span = BarW - 12;
        _fill.Width = 6 + span * Level;
        _fill.Fill = Silent ? new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)) : Brushes.White;
        _knob.Margin = new Thickness(span * Level, 0, 0, 0);
        _knob.Fill = Silent ? new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)) : Brushes.White;
        _pct.Text = Silent ? "Off" : Math.Round(Level * 100) + "%";
    }

    static ControlTemplate RoundTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Face");
        border.SetValue(CornerRadiusProperty, new CornerRadius(Round / 2));
        border.SetValue(BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        t.VisualTree = border;
        // a soft light under the pointer, a little darker while pressed
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), "Face"));
        var press = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), "Face"));
        t.Triggers.Add(hover);
        t.Triggers.Add(press);
        return t;
    }
}
