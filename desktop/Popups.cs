using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace PhoneBridge;

/// <summary>
/// Shared look and motion for the two floating panels. Motion rules: enter with a
/// strong ease-out from 96% scale (never from nothing), leave faster than you came,
/// and skip all of it when Windows animations are switched off.
/// </summary>
public abstract class FloatingPanel : Window
{
    protected readonly Border Card;
    readonly ScaleTransform _scale = new(1, 1);
    readonly TranslateTransform _shift = new(0, 0);
    bool _closing;

    protected FloatingPanel(string surfaceKey, double width)
    {
        Title = "Nyx pop-up"; // for screen readers (and never who it's from: streaming apps list the names of windows)
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Theme.Paint("Clear");
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = width;
        SizeToContent = SizeToContent.Height;
        FontFamily = Theme.Font("UiFont");
        FontSize = 14;
        UseLayoutRounding = true;

        Card = new Border
        {
            CornerRadius = new CornerRadius(22),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(18, 14, 18, 22), // room for the shadow
            RenderTransformOrigin = new Point(0.5, 1),
            RenderTransform = new TransformGroup { Children = { _scale, _shift } },
            Effect = new DropShadowEffect
            {
                Color = Colors.Black, Opacity = 0.22, BlurRadius = 26, ShadowDepth = 7, Direction = 270
            }
        };
        Content = Card;
        // resource references, so an open panel repaints when the theme switches
        Card.SetResourceReference(Border.BackgroundProperty, surfaceKey);
        Card.SetResourceReference(Border.BorderBrushProperty, "Line");
        ThemeManager.ApplyTitleBar(this);

        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth;
            Top = PlaceAtTop ? area.Top + 6 : area.Bottom - ActualHeight;
            Enter();
        };
    }

    protected virtual bool PlaceAtTop => false;

    static readonly KeySpline StrongEaseOut = new(0.23, 1, 0.32, 1);

    static DoubleAnimationUsingKeyFrames Ease(double from, double to, int ms)
    {
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        a.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), StrongEaseOut));
        return a;
    }

    void Enter()
    {
        if (!Theme.Motion) return;
        double rise = PlaceAtTop ? -10 : 10;
        Card.BeginAnimation(OpacityProperty, Ease(0, 1, 180));
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Ease(0.96, 1, 220));
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Ease(0.96, 1, 220));
        _shift.BeginAnimation(TranslateTransform.YProperty, Ease(rise, 0, 220));
    }

    /// <summary>Fade out quickly, then close.</summary>
    public void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        if (!Theme.Motion)
        {
            Close();
            return;
        }
        var fade = Ease(Card.Opacity, 0, 130);
        fade.Completed += (_, _) => Close();
        Card.BeginAnimation(OpacityProperty, fade);
    }

    protected static TextBlock MakeText(string text, string inkKey, double size, FontWeight weight) => new()
    {
        Text = text,
        Foreground = Theme.Paint(inkKey),
        FontSize = size,
        FontWeight = weight,
        TextTrimming = TextTrimming.CharacterEllipsis
    };
}

/// <summary>
/// Bottom-right notice for a new notification, text or Nyx message. Same surface as the
/// app's tiles: the source on a small line of its own, then the title and the text.
/// A thin red line runs out while it is shown; hovering stops the clock.
/// </summary>
public sealed class ToastWindow : FloatingPanel
{
    const int Most = 3;
    const double Overlap = 26; // each window has room for its shadow; the cards sit 10 apart
    static readonly List<ToastWindow> Shown = new(); // oldest first; the newest sits at the bottom

    readonly string _subject;
    readonly bool _keep;
    Action? Reveal; // shows the hidden words, with a fresh countdown

    /// <summary>What's quiet now, and what the bell on a pop-up does (set once by the main window).</summary>
    public static QuietList? QuietNow;
    public static Action<PopSource, bool, TimeSpan?>? OnQuiet;
    public static Action<string>? OnWake;

    ToastWindow(string from, string title, string body, Action? onClick, int seconds, bool keep, bool hidden = false,
                PopSource? who = null, (string Label, Action Run)[]? actions = null) : base("Tile", 380)
    {
        // streaming: the words wait behind Show, and the window stays out of the stream either way
        if (hidden) SourceInitialized += (_, _) => Streaming.KeepOffCaptures(this);
        _subject = from + "\n" + title;
        _keep = keep;
        Loaded += (_, _) => Stack();
        SizeChanged += (_, _) => { if (IsLoaded) Stack(); }; // Show and the bell change its height: its bottom stays put
        ShowActivated = false;
        Cursor = Cursors.Hand;
        Card.Padding = new Thickness(16, 14, 12, 0);
        Card.CornerRadius = new CornerRadius(18);
        Card.ClipToBounds = true;

        // --- source line: initial disc, NAME · now, close
        var disc = new Border
        {
            Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
            Background = Theme.Paint("Tile2"), Margin = new Thickness(0, 0, 9, 0),
            Child = new TextBlock
            {
                Text = Theme.Initial(from), FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = Theme.Paint("Ink"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        bool nyx = from == "Nyx";
        var source = MakeText(from.ToUpperInvariant() + "  ·  now", "Ink2", 11, FontWeights.SemiBold);
        source.VerticalAlignment = VerticalAlignment.Center;

        var close = new Button
        {
            Style = Theme.StyleOf("BtnQuiet"), Width = 26, Height = 26, Padding = new Thickness(0), Opacity = 0,
            Margin = new Thickness(6, -4, 0, -4),
            ToolTip = "Dismiss", Cursor = Cursors.Hand,
            Content = new LineIcon { Data = Theme.Geo("IconClose"), Width = 12, Height = 12 }
        };
        close.Click += (_, e) => { e.Handled = true; Dismiss(); };
        System.Windows.Automation.AutomationProperties.SetName(close, "Dismiss");

        // the bell: no more pop-ups from this person or app
        var bell = new Button
        {
            Style = Theme.StyleOf("BtnQuiet"), Width = 26, Height = 26, Padding = new Thickness(0), Opacity = 0,
            Margin = new Thickness(6, -4, -2, -4), ToolTip = "Stop pop-ups from this", Cursor = Cursors.Hand,
            Visibility = who != null && QuietNow != null ? Visibility.Visible : Visibility.Collapsed,
            Content = new LineIcon { Data = Theme.Geo("IconBellOff"), Width = 13, Height = 13 }
        };
        System.Windows.Automation.AutomationProperties.SetName(bell, "Stop pop-ups from this");

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8), LastChildFill = true };
        DockPanel.SetDock(disc, Dock.Left);
        DockPanel.SetDock(close, Dock.Right);
        DockPanel.SetDock(bell, Dock.Right);
        head.Children.Add(disc);
        head.Children.Add(close);
        head.Children.Add(bell);
        head.Children.Add(source);

        // --- title and text
        var panel = new StackPanel();
        panel.Children.Add(head);
        var words = new StackPanel { Margin = new Thickness(0, 0, 4, 14) };
        void Fill()
        {
            words.Children.Clear();
            if (title.Length > 0) words.Children.Add(MakeText(title, "Ink", 14.5, FontWeights.SemiBold));
            if (body.Length > 0)
            {
                var text = MakeText(body, "Ink2", 13, FontWeights.Normal);
                text.TextWrapping = TextWrapping.Wrap;
                text.MaxHeight = nyx ? 96 : 40; // two lines of a message, then …; Nyx's own words tell you what to do, so all of them
                text.LineHeight = 19;
                text.Margin = new Thickness(0, title.Length > 0 ? 3 : 0, 0, 0);
                words.Children.Add(text);
            }
            if (actions is { Length: > 0 })
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-2, 10, 0, 0) };
                foreach (var (label, run) in actions) row.Children.Add(Small(label, () => { run(); Dismiss(); }));
                words.Children.Add(row);
            }
        }
        static Button Small(string label, Action run)
        {
            var b = new Button { Style = Theme.StyleOf("Btn"), Content = label, Height = 30, Padding = new Thickness(13, 0, 13, 0), Margin = new Thickness(0, 0, 8, 0), FontSize = 12.5, Cursor = Cursors.Hand, Tag = "15" };
            b.Click += (_, e) => { e.Handled = true; run(); };
            return b;
        }
        bool shown = !hidden;
        if (shown) Fill();
        else
        {
            var row = new DockPanel { LastChildFill = true };
            var show = new Button { Style = Theme.StyleOf("BtnQuiet"), Content = "Show", Padding = new Thickness(14, 4, 14, 4), Cursor = Cursors.Hand, ToolTip = "Show it here. It stays out of your stream." };
            DockPanel.SetDock(show, Dock.Right);
            row.Children.Add(show);
            var note = MakeText("Hidden while you're streaming", "Ink", 14.5, FontWeights.SemiBold);
            note.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(note);
            words.Children.Add(row);
            show.Click += (_, e) => { e.Handled = true; shown = true; Fill(); Reveal?.Invoke(); };
        }
        panel.Children.Add(words);

        // --- time left: a 2px red line along the bottom edge that runs out
        var bar = new Border
        {
            Height = 2, CornerRadius = new CornerRadius(1), Background = Theme.Paint("Red"), Margin = new Thickness(0, 0, 4, 14),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            RenderTransformOrigin = new Point(0, 0.5),
        };
        var shrink = new ScaleTransform(1, 1);
        bar.RenderTransform = shrink;
        if (!Theme.Motion) bar.Opacity = 0;
        panel.Children.Add(bar);
        Card.Child = panel;

        if (nyx) seconds = Math.Max(seconds, body.Length / 14); // time to read it
        // hidden, it waits longer: there's a Show to press first; once shown, a fresh read
        if (hidden) seconds = Math.Max(seconds, 12);
        var countdown = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(seconds));
        var clock = countdown.CreateClock();
        Reveal = () =>
        {
            var again = new DoubleAnimation(1, 0, TimeSpan.FromSeconds(6)).CreateClock();
            again.Completed += (c, _) => { if (ReferenceEquals(c, clock)) Dismiss(); };
            clock.Controller?.Stop();
            clock = again;
            shrink.ApplyAnimationClock(ScaleTransform.ScaleXProperty, again);
            if (IsMouseOver) again.Controller?.Pause();
        };
        clock.Completed += (c, _) => { if (ReferenceEquals(c, clock)) Dismiss(); }; // (not an old one replaced by Show)
        shrink.ApplyAnimationClock(ScaleTransform.ScaleXProperty, clock);

        MouseEnter += (_, _) => { clock.Controller?.Pause(); close.Opacity = bell.Opacity = 1; };
        MouseLeave += (_, _) => { clock.Controller?.Resume(); close.Opacity = bell.Opacity = 0; };

        bool choosing = false;
        bell.Click += (_, e) =>
        {
            e.Handled = true;
            if (who is not { } sender || QuietNow == null) return;
            choosing = shown = true;
            words.Children.Clear();
            words.Children.Add(QuietChooser.Build(sender, QuietNow,
                (app, span) =>
                {
                    OnQuiet?.Invoke(sender, app, span);
                    Done(QuietChooser.Say(app ? sender.AppName : sender.Chat, span), app ? sender.AppKey : sender.ChatKey);
                },
                key => { OnWake?.Invoke(key); Dismiss(); }));
            bell.Visibility = Visibility.Collapsed;
            Reveal?.Invoke(); // time to choose
        };
        // said and done, with a way back
        void Done(string say, string key)
        {
            words.Children.Clear();
            var row = new DockPanel { LastChildFill = true };
            var undo = Small("Undo", () => { OnWake?.Invoke(key); Dismiss(); });
            undo.Margin = new Thickness(8, 0, 0, 0);
            DockPanel.SetDock(undo, Dock.Right);
            row.Children.Add(undo);
            var line = MakeText(say, "Ink", 14, FontWeights.SemiBold);
            line.TextWrapping = TextWrapping.Wrap;
            line.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(line);
            words.Children.Add(row);
            Reveal?.Invoke();
        }

        MouseLeftButtonUp += (_, _) =>
        {
            // still hidden: a click shows it here, rather than opening Nyx (full of notifications) on the stream
            if (!shown) { shown = true; Fill(); Reveal?.Invoke(); return; }
            if (choosing) return; // the buttons are what's asked for
            if (onClick != null) { onClick(); Dismiss(); return; }
            var main = Application.Current.MainWindow;
            if (main != null)
            {
                if (!main.IsVisible) main.Show();
                if (main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
                main.Activate();
            }
            Dismiss();
        };

        Closed += (_, _) =>
        {
            clock.Controller?.Stop();
            if (Shown.Remove(this)) Stack();
        };
    }

    /// <param name="onClick">What a click does; by default it brings Nyx to the front.</param>
    /// <param name="from">Who it's from, shown small on top: an app name, a contact, or Nyx itself.</param>
    /// <param name="keep">Something you may need to act on in time (a restart you can cancel): nothing pushes it out.</param>
    /// <param name="personal">From the phone (a notification, a text, a file's name): hidden behind Show while you stream.</param>
    /// <param name="source">Who it's from, for its bell (stop pop-ups from this person or app).</param>
    /// <param name="actions">Buttons under the words; each closes the pop-up.</param>
    public static void Show(string title, string body, Action? onClick = null, int seconds = 6, string from = "Nyx", bool always = false, bool keep = false, bool personal = false,
                            PopSource? source = null, (string Label, Action Run)[]? actions = null)
    {
        // no pop-ups over a game or full-screen app (unless it must be seen, like a shutdown you can still cancel)
        if (!always && Quiet.HeldFor() is { Length: > 0 } why) { Diag.Log("pop-up held: " + why); return; }
        if (from.Length == 0) from = "Nyx";
        foreach (var gone in Leaving(Shown.Select(t => (t._subject, t._keep)).ToList(), from + "\n" + title).Select(i => Shown[i]).ToList())
            try { Shown.Remove(gone); gone.Close(); } catch { }
        var toast = new ToastWindow(from, title, body, onClick, seconds, keep, hidden: personal && Streaming.Active, source, actions);
        Shown.Add(toast);
        toast.Show();
    }

    /// <summary>What it was about is over.</summary>
    public static void Gone(string title, string from = "Nyx")
    {
        foreach (var t in Shown.Where(t => t._subject == from + "\n" + title).ToList()) t.Dismiss();
    }

    /// <summary>Which open pop-ups (oldest first) make way for a new one: the same one, updated, then the oldest that may go.</summary>
    internal static List<int> Leaving(IReadOnlyList<(string Subject, bool Keep)> open, string subject)
    {
        var leave = Enumerable.Range(0, open.Count).Where(i => open[i].Subject == subject).ToList();
        for (int i = 0; i < open.Count && open.Count - leave.Count >= Most; i++)
            if (!open[i].Keep && !leave.Contains(i)) leave.Add(i);
        return leave;
    }

    /// <summary>Newest in the corner, older ones above it.</summary>
    static void Stack()
    {
        double bottom = SystemParameters.WorkArea.Bottom;
        for (int i = Shown.Count - 1; i >= 0; i--)
        {
            var t = Shown[i];
            if (!t.IsLoaded) continue;
            double top = bottom - t.ActualHeight, was = t.Top;
            bottom = top + Overlap;
            if (Math.Abs(top - was) < 1) continue;
            t.Top = top;
            if (Theme.Motion && i < Shown.Count - 1)
                t.BeginAnimation(TopProperty, new DoubleAnimation(was, top, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop });
        }
    }
}

/// <summary>Top-right incoming call panel. Not modal: the rest of the app stays usable.</summary>
public sealed class CallWindow : FloatingPanel
{
    protected override bool PlaceAtTop => true;

    readonly Button _answer;

    /// <summary>Call sound can get ready while it's still ringing.</summary>
    public void AnswersHere(bool here) => SetLabel(_answer, here ? "Answer here" : "Answer");

    /// <param name="here">Answering here talks through this laptop (call sound is on and ready).</param>
    public CallWindow(string name, string number, Action answer, Action decline, bool here = false) : base("Tile", 396)
    {
        Title = "Incoming call";
        ShowActivated = false; // never steal the keyboard from whatever the user is typing
        if (Streaming.Active) SourceInitialized += (_, _) => Streaming.KeepOffCaptures(this); // who's calling stays off the stream
        Card.Padding = new Thickness(18);
        Card.SetResourceReference(Border.BorderBrushProperty, "Line");
        Card.BorderThickness = new Thickness(1);

        // avatar with a ring that pulses while the phone rings: the one moving thing here,
        // and it means something (the call is still ringing)
        var ring = new Ellipse
        {
            Width = 46, Height = 46,
            Stroke = Theme.Paint("Red"), StrokeThickness = 1.5, Opacity = 0,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1, 1)
        };
        var disc = new Border
        {
            Width = 46, Height = 46, CornerRadius = new CornerRadius(23),
            Background = Theme.Paint("Tile2"),
            Child = new TextBlock
            {
                Text = Theme.Initial(name.Length > 0 ? name : number),
                Foreground = Theme.Paint("Ink"), FontSize = 18, FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        };
        var avatar = new Grid { Width = 62, Height = 62, Margin = new Thickness(-8, -8, 6, -8) };
        avatar.Children.Add(ring);
        avatar.Children.Add(disc);

        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        string headline = name.Length > 0 ? name : (number.Length > 0 ? number : "Unknown number");
        who.Children.Add(MakeText(headline, "Ink", 18, FontWeights.SemiBold));
        string under = name.Length > 0 && number.Length > 0 ? "Calling from " + number : "Calling your phone";
        var sub = MakeText(under, "Ink2", 13, FontWeights.Normal);
        sub.Margin = new Thickness(0, 2, 0, 0);
        who.Children.Add(sub);

        var top = new DockPanel();
        DockPanel.SetDock(avatar, Dock.Left);
        top.Children.Add(avatar);
        top.Children.Add(who);

        var declineBtn = ActionButton("Decline", "BtnRed", 135);
        var answerBtn = ActionButton(here ? "Answer here" : "Answer", "BtnInk", 0);
        _answer = answerBtn;
        declineBtn.Click += (_, _) => { decline(); Dismiss(); };
        answerBtn.Click += (_, _) => { answer(); Dismiss(); };

        var buttons = new Grid { Margin = new Thickness(0, 18, 0, 0) };
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        buttons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        buttons.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(declineBtn, 0);
        Grid.SetColumn(answerBtn, 2);
        buttons.Children.Add(declineBtn);
        buttons.Children.Add(answerBtn);

        var panel = new StackPanel();
        panel.Children.Add(top);
        panel.Children.Add(buttons);
        Card.Child = panel;

        Loaded += (_, _) => { if (Theme.Motion) Pulse(ring); };
    }

    static Button ActionButton(string label, string styleKey, double iconAngle)
    {
        var icon = new LineIcon
        {
            Data = Theme.Geo("IconPhone"), Width = 16, Height = 16, Margin = new Thickness(0, 0, 9, 0),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new RotateTransform(iconAngle)
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(icon);
        row.Children.Add(new TextBlock { FontSize = 14 });
        var button = new Button { Style = Theme.StyleOf(styleKey), Content = row, Height = 44, Tag = "22" };
        SetLabel(button, label);
        return button;
    }

    static void SetLabel(Button button, string label)
    {
        ((TextBlock)((StackPanel)button.Content).Children[1]).Text = label;
        System.Windows.Automation.AutomationProperties.SetName(button, label); // (an icon and a text have no name of their own)
    }

    static void Pulse(Ellipse ring)
    {
        var grow = new DoubleAnimation(1, 1.32, TimeSpan.FromSeconds(1.5))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fade = new DoubleAnimation(0.55, 0, TimeSpan.FromSeconds(1.5)) { RepeatBehavior = RepeatBehavior.Forever };
        ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        ring.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
        ring.BeginAnimation(OpacityProperty, fade);
    }
}
