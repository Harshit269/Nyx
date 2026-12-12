using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>The home page's widgets: where they are, and editing that.</summary>
public partial class MainWindow
{
    HomeLayout _home = null!;
    string? _homeBefore; // the arrangement a Reset put away
    readonly Dictionary<string, CheckBox> _homeSwitches = new();
    DateTime? _phoneAway = DateTime.MinValue;

    void InitHome()
    {
        _home = _demo ? new HomeLayout() : new HomeLayout(AppPrefs.GetText("home", ""), s => AppPrefs.SetText("home", s)); // --demo keeps nothing
        Home.Use(_home);
        HomeMap.Use(_home);
        HomeMap.Edit(true);
        foreach (var k in HomeLayout.Kinds)
        {
            var words = new StackPanel();
            words.Children.Add(new TextBlock { Text = k.Name });
            words.Children.Add(new TextBlock { Text = k.About, Style = Theme.StyleOf("Sub") });
            var line = new DockPanel();
            var icon = new LineIcon { Data = Theme.Geo(k.Icon), Width = 17, Height = 17, Margin = new Thickness(2, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            line.Children.Add(icon);
            line.Children.Add(words);
            var box = new CheckBox { Content = line, Margin = new Thickness(0, 16, 0, 0) };
            AutomationProperties.SetName(box, k.Name);
            box.Click += (_, _) => { if (box.IsChecked == true) _home.Show(k.Id); else _home.Hide(k.Id); };
            _homeSwitches[k.Id] = box;
            HomeSwitches.Children.Add(box);
        }
        for (int i = 0; i < 20; i++) BatteryDots.Children.Add(new Ellipse { Width = 7, Height = 7 });
        HomePhotos.ItemsSource = _photos;
        _photos.CollectionChanged += (_, _) => HomePhotosEmpty.Visibility = _photos.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _home.Changed += HomeChanged;
        HomeChanged();
        HomeBattery(-1, "Ink", "");
        HomeTick();
        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => HomeTick();
        tick.Start();
        Closed += (_, _) => tick.Stop();
    }

    void HomeChanged()
    {
        foreach (var (id, box) in _homeSwitches) box.IsChecked = _home.Shown.Any(s => s.Id == id);
        HomeEmpty.Visibility = _home.Shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        HomeAdd.Children.Clear();
        foreach (var k in _home.Hidden)
        {
            var words = new StackPanel { Orientation = Orientation.Horizontal };
            words.Children.Add(new LineIcon { Data = Theme.Geo("IconPlus"), Width = 11, Height = 11, Margin = new Thickness(0, 0, 7, 0) });
            words.Children.Add(new TextBlock { Text = k.Name });
            var b = new Button { Content = words, Style = Theme.StyleOf("Btn"), Height = 32, Tag = "16", Padding = new Thickness(12, 0, 14, 0), Margin = new Thickness(0, 3, 6, 3) };
            AutomationProperties.SetName(b, "Add " + k.Name);
            b.Click += (_, _) =>
            {
                _home.Show(k.Id);
                // where it landed, on screen
                if (_home.Shown.FirstOrDefault(s => s.Id == k.Id) is { } at)
                    Dispatcher.InvokeAsync(() => PageOverview.ScrollToVerticalOffset(Math.Max(0, at.Y * Home.Row - 60)), DispatcherPriority.Loaded);
            };
            HomeAdd.Children.Add(b);
        }
        HomeResetBtn.Content = HomeResetBtn2.Content = "Reset"; // any change: there's nothing to undo any more
        if (_homeBefore != null && !_resetting) _homeBefore = null;
        if (_homeBefore != null) HomeResetBtn.Content = HomeResetBtn2.Content = "Undo reset";
    }

    bool _resetting;

    void HomeReset_Click(object sender, RoutedEventArgs e)
    {
        if (_homeBefore is { } before)
        {
            _homeBefore = null;
            _home.Set(new HomeLayout(before).Shown);
            return;
        }
        _resetting = true;
        _homeBefore = _home.Text();
        _home.Reset();
        _resetting = false;
    }

    void HomeEdit_Click(object sender, RoutedEventArgs e) => EditHome(!Home.Editing);
    void HomeDone_Click(object sender, RoutedEventArgs e) { EditHome(false); HomeEditBtn.Focus(); }
    void HomeEditThere_Click(object sender, RoutedEventArgs e) { Go(PageHome); EditHome(true); }
    void GoPhotos_Click(object sender, RoutedEventArgs e) => Go(PagePictures);

    void EditHome(bool on)
    {
        if (Home.Editing == on) return;
        if (on) _lyricsCard.Close();
        Home.Edit(on);
        HomeBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Home.Margin = new Thickness(0, 0, 0, on ? 110 : 0); // the last ones above the bar
        HomeEditBtn.SetResourceReference(BackgroundProperty, on ? "Ink" : "Tile");
        HomeEditBtn.SetResourceReference(ForegroundProperty, on ? "OnInk" : "Ink");
        HomeEditBtn.ToolTip = on ? "Done" : "Edit this page";
        if (on && Theme.Motion) Rise(HomeBar, 0, 30);
    }

    /// <summary>Every second: the clock, and the phone's own widget while no phone is connected.</summary>
    void HomeTick()
    {
        // without it a hidden phone couldn't be connected or paired; a short drop doesn't bring it
        if (_client.IsConnected || _demo) _phoneAway = null; else _phoneAway ??= DateTime.UtcNow;
        bool need = PairPanel.Visibility == Visibility.Visible || (_phoneAway is { } since && DateTime.UtcNow - since > TimeSpan.FromSeconds(8));
        Home.Extra = need ? "phone" : null;
        if (!ClockCard.IsVisible) return;
        var now = DateTime.Now;
        string time = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H') == false) time = now.ToString("h:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (ClockText.Text != time) { ClockText.Text = time; FitDots(ClockText, ClockCard, 64); }
        ClockDay.Text = now.ToString("dddd");
        ClockDate.Text = now.ToString("d MMMM yyyy");
    }

    // ------------------------------------------------------------------ each at its size

    /// <summary>The biggest dots that fit the card.</summary>
    static void FitDots(DotText t, Border card, double others)
    {
        double w = card.ActualWidth - 42, h = card.ActualHeight - 38 - others;
        if (w <= 0 || h <= 0) return;
        double cols = 0;
        foreach (char c in t.Text) cols += (c == ' ' ? 3 : c is ':' or '.' ? 2 : 5) + 1;
        double dot = Math.Clamp(Math.Min(w / (Math.Max(1, cols - 1) * 1.5), h / 10.5), 1.6, 16);
        if (Math.Abs(t.Dot - dot) > 0.05) t.Dot = dot;
    }

    void ClockCard_SizeChanged(object sender, SizeChangedEventArgs e) { HomeTick(); FitDots(ClockText, ClockCard, 64); }
    void BatteryCard_SizeChanged(object sender, SizeChangedEventArgs e) => FitDots(BatteryBig, BatteryCard, 84);

    void HomeBattery(int pct, string tone, string say)
    {
        BatteryBig.Text = pct < 0 ? "-" : pct + "%";
        BatteryBig.SetResourceReference(DotText.ForegroundProperty, pct < 0 ? "Ink3" : tone);
        BatterySay.Text = pct < 0 ? "Waiting for your phone" : say.Length > 0 ? say : "On battery";
        int lit = pct <= 0 ? 0 : Math.Max(1, (int)Math.Round(pct / 5.0));
        for (int i = 0; i < BatteryDots.Children.Count; i++)
            ((Ellipse)BatteryDots.Children[i]).SetResourceReference(Shape.FillProperty, i < lit ? tone : "DotOff");
        FitDots(BatteryBig, BatteryCard, 84);
    }

    void ActionsCard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width - 34, h = e.NewSize.Height - 70;
        int best = 2;
        double score = -1;
        foreach (int cols in new[] { 1, 2, 4 }) // the roomiest for an icon with a word under it
        {
            double s = Math.Min(w / cols / 96, h / (4 / cols) / 66);
            if (s > score + 0.02) { score = s; best = cols; }
        }
        ActionsGrid.Columns = best;
        ActionsGrid.Rows = 4 / best;
    }

    void TodayCard_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double room = e.NewSize.Height - 38 - 150;
        var show = room >= 60 ? Visibility.Visible : Visibility.Collapsed;
        ActivityBars.Visibility = TodayAxis.Visibility = show;
        ActivityBars.Height = Math.Clamp(room, 60, 240);
    }

    void FitMedia()
    {
        double w = MediaCard.ActualWidth - 42, h = MediaCard.ActualHeight - 38 - 34;
        if (w <= 0 || h <= 0) return;
        bool stacked = w < 455;
        double art = stacked ? Math.Min(w, h - 150) : Math.Min(h, Math.Min(w * 0.42, w - 28 - 240));
        art = Math.Min(art, 340);
        MediaArt.Visibility = art < 56 ? Visibility.Collapsed : Visibility.Visible;
        MediaArt.Width = MediaArt.Height = Math.Max(56, Math.Floor(art));
        DockPanel.SetDock(MediaArt, stacked ? Dock.Top : Dock.Left);
        MediaArt.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        MediaWords.Margin = art < 56 ? new Thickness(0) : stacked ? new Thickness(0, 14, 0, 0) : new Thickness(28, 0, 0, 0);
        MediaTitle.FontSize = stacked ? 21 : w < 520 ? 24 : 28;
        MediaButtons.Margin = new Thickness(0, stacked ? 14 : 22, 0, 0);
    }
}
