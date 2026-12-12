using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace PhoneBridge;

/// <summary>The dynamic island: starting it, what its buttons do here, and its tab in Settings.</summary>
public partial class MainWindow
{
    Island? _island;
    IslandPanel? _islandEditor;
    IDisposable? _islandEditorUse;
    System.Windows.Threading.DispatcherTimer? _islandEditorTick;
    int _phonePct = -1;
    LyricsView.DotBar? _islandSize;
    bool _phoneCharging;

    void SetUpIsland()
    {
        IslandData.Act = IslandAct;
        IslandData.FocusOn = () => _focus.On;
        IslandOnBox.IsChecked = AppPrefs.Get("islandOn", true);
        IslandHoverBox.IsChecked = AppPrefs.GetText("islandOpen", "click") == "hover";
        IslandPeekBox.IsChecked = AppPrefs.Get("islandPeek", true);
        IslandFullBox.IsChecked = AppPrefs.Get("islandHideFull", true);
        string mode = Island.ModeOf(AppPrefs.GetText("islandClosed", ""), AppPrefs.Get("islandTuck", false));
        IslandBar.IsChecked = mode == "bar";
        IslandPill.IsChecked = mode == "pill";
        IslandTuck.IsChecked = mode == "tuck";
        IslandLyricsBox.IsChecked = IslandData.LyricsOn;
        IslandLyricsBarBox.IsChecked = AppPrefs.Get("islandLyricsBar", true);
        IslandWavesBox.IsChecked = AppPrefs.Get("islandWaves", true);
        IslandClosedSub.Text = ClosedText(mode);
        _islandSize = new LyricsView.DotBar { Height = 26, KeyStep = 5.0 / (Island.SizeMax - Island.SizeMin) };
        System.Windows.Automation.AutomationProperties.SetName(_islandSize, "Island size");
        _islandSize.ToolTip = "Drag to make the island bigger or smaller";
        _islandSize.Picked += f =>
        {
            int pct = (int)Math.Round((Island.SizeMin + f * (Island.SizeMax - Island.SizeMin)) / 5.0) * 5;
            SetIslandSize(pct);
        };
        IslandSizeHost.Child = _islandSize;
        FillIslandColours();
        IslandEditorHost.Background = IslandColours.Apply(IslandEditorHost);
        SetIslandSize(Island.SizeOf(AppPrefs.GetText("islandSize", "100")), save: false);
        IslandPhone();
        ShowIsland(IslandOnBox.IsChecked == true);
        Closed += (_, _) => { _island?.Close(); _islandEditorUse?.Dispose(); };
    }

    void ShowIsland(bool on)
    {
        if (on && _island == null)
        {
            _island = new Island();
            _island.Closed += (_, _) => _island = null;
            _island.Show();
        }
        else if (!on && _island != null) _island.Close();
        IslandOptions.IsEnabled = on;
        IslandOnBox.IsChecked = on;
        _trayMenu = null; // its Show/Hide line follows
    }

    /// <summary>The phone as the island shows it.</summary>
    void IslandPhone()
    {
        var (state, title, _) = PhonePill.Pick(_androidState, _androidTitle, _linkKind, _iphone.Connected, _iphone.DeviceName);
        bool on = state == "on";
        bool android = _androidState == "on";
        IslandData.SetPhone(title, on, on && android && _haveStatus ? _phonePct : -1, on && android && _haveStatus && _phoneCharging);
    }

    /// <summary>The island's buttons that need Nyx.</summary>
    void IslandAct(string what)
    {
        switch (what)
        {
            case "find":
                if (!_client.IsConnected) { IslandData.Peek("bell", "Link your phone first", red: true); return; }
                if (ToggleRing()) IslandData.Peek("bell", _ringing ? "Ringing your phone" : "Stopped ringing");
                break;
            case "send":
                if (!_client.IsConnected) { IslandData.Peek("send", "Link your phone first", red: true); return; }
                ShowFromTray(-1);
                PickAndSendFiles();
                break;
            case "mirror":
                ShowFromTray(PageScreen);
                break;
            case "focus":
                if (_focus.On && !_focus.ByPhone) { EndFocus(); IslandData.Peek("moon", "Focus is off"); }
                else OpenFocusPicker();
                break;
            case "hide":
                AppPrefs.Set("islandOn", false);
                ShowIsland(false);
                ToastWindow.Show("Island hidden", "Bring it back from Nyx's icon by the clock, or in Settings, Island.", seconds: 6);
                break;
            case "size":
                SetIslandSize(Island.SizeOf(AppPrefs.GetText("islandSize", "100")), save: false);
                break;
            case "island":
                ShowFromTray(PageSetup);
                TabIsland.IsChecked = true;
                break;
            default: // "nyx"
                ShowFromTray(-1);
                break;
        }
    }

    // ------------------------------------------------------------------ Settings

    void IslandTab_Checked(object sender, RoutedEventArgs e)
    {
        SettingsTab_Checked(sender, e);
        if (_islandEditor == null)
        {
            _islandEditor = new IslandPanel(IslandData.Layout, inSettings: true);
            IslandEditorHost.Child = _islandEditor;
            _islandEditor.SetBody(IslandColours.Body);
            _islandEditorTick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _islandEditorTick.Tick += (_, _) =>
            {
                if (WindowState != WindowState.Minimized) _islandEditor.Tick();
            };
            PageSettings.IsVisibleChanged += (_, _) => EditorLive(); // another page, or Nyx hidden in the tray
        }
        EditorLive();
    }

    void IslandTab_Unchecked(object sender, RoutedEventArgs e) => EditorLive();

    /// <summary>The copy of the island here listens (music, the clock) only while you can see it.</summary>
    void EditorLive()
    {
        bool on = TabIsland.IsChecked == true && PageSettings.IsVisible;
        if (on) { _islandEditorUse ??= IslandData.Use(this); _islandEditorTick?.Start(); } // its music tile works with the island off too
        else { _islandEditorUse?.Dispose(); _islandEditorUse = null; _islandEditorTick?.Stop(); }
    }

    void IslandOn_Click(object sender, RoutedEventArgs e)
    {
        bool on = IslandOnBox.IsChecked == true;
        AppPrefs.Set("islandOn", on);
        ShowIsland(on);
    }

    void IslandOption_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.SetText("islandOpen", IslandHoverBox.IsChecked == true ? "hover" : "click");
        AppPrefs.Set("islandPeek", IslandPeekBox.IsChecked == true);
        AppPrefs.Set("islandHideFull", IslandFullBox.IsChecked == true);
        string mode = IslandPill.IsChecked == true ? "pill" : IslandTuck.IsChecked == true ? "tuck" : "bar";
        AppPrefs.SetText("islandClosed", mode);
        bool lyricsWere = IslandData.LyricsOn;
        AppPrefs.Set("islandLyrics", IslandLyricsBox.IsChecked == true);
        AppPrefs.Set("islandLyricsBar", IslandLyricsBarBox.IsChecked == true);
        AppPrefs.Set("islandWaves", IslandWavesBox.IsChecked == true);
        if (lyricsWere != IslandData.LyricsOn) IslandData.LyricsChanged();
        IslandClosedSub.Text = ClosedText(mode);
        _island?.ReadPrefs();
    }

    // ------------------------------------------------------------------ colours

    void FillIslandColours()
    {
        IslandColourHost.Children.Clear();
        IslandAccentHost.Children.Clear();
        IslandColourHost.Children.Add(ColourRow("islandColour", IslandColours.BodyStart, IslandColours.Bodies, deep: true));
        IslandAccentHost.Children.Add(ColourRow("islandAccent", IslandColours.AccentStart, IslandColours.Accents, deep: false));
        FillWaveColours();
    }

    void FillWaveColours()
    {
        IslandWavesHost.Children.Clear();
        IslandWavesHost.Children.Add(ColourRow("islandWavesColour", IslandColours.WavesStart, IslandColours.WaveColours, deep: false));
    }

    /// <summary>Round swatches, a last one for your own colour, and a strip to pick it on.</summary>
    FrameworkElement ColourRow(string key, string start, (string Name, string Hex)[] presets, bool deep)
    {
        string now = AppPrefs.GetText(key, start);
        var box = new StackPanel();
        var row = new WrapPanel();
        bool isPreset = presets.Any(p => p.Hex.Equals(now, StringComparison.OrdinalIgnoreCase));
        var strip = new HueStrip { Height = 22, Margin = new Thickness(0, 10, 0, 0), Visibility = isPreset ? Visibility.Collapsed : Visibility.Visible, ToolTip = "Drag to pick your own" };
        if (IslandColours.Parse(now) is { } cur && !isPreset) strip.Show(deep ? Brighten(cur) : cur);
        Button Swatch(Brush fill, string name, bool on)
        {
            var s = new Button { Width = 28, Height = 28, Tag = 14.0, Padding = new Thickness(0), Background = fill, Margin = new Thickness(0, 0, 10, 6), ToolTip = name, BorderThickness = new Thickness(on ? 2.5 : 1) };
            s.SetResourceReference(Border.BorderBrushProperty, on ? "Ink" : "LineStrong");
            System.Windows.Automation.AutomationProperties.SetName(s, name + (on ? ", chosen" : ""));
            return s;
        }
        void Save(string hex)
        {
            AppPrefs.SetText(key, hex);
            IslandEditorHost.Background = IslandColours.Apply(IslandEditorHost);
            _islandEditor?.SetBody(IslandColours.Body);
            _island?.ReadPrefs();
            if (key != "islandWavesColour") FillWaveColours(); // its first two follow these
        }
        foreach (var (name, hex) in presets)
        {
            var c = IslandColours.WavesOf(hex, IslandColours.Body, IslandColours.Accent); // "island" and "accent" show as they are now
            var s = Swatch(new SolidColorBrush(c), name, hex.Equals(now, StringComparison.OrdinalIgnoreCase));
            s.Click += (_, _) => { Save(hex); FillIslandColours(); };
            row.Children.Add(s);
        }
        var sweep = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        foreach (var (h, at) in new[] { (0.0, 0.0), (60.0, 0.2), (140.0, 0.4), (210.0, 0.6), (280.0, 0.8), (340.0, 1.0) })
            sweep.GradientStops.Add(new GradientStop(HueStrip.FromHue(h), at));
        var own = Swatch(isPreset ? sweep : new SolidColorBrush(IslandColours.Parse(now) ?? Colors.Black), "Your own colour", !isPreset);
        own.Click += (_, _) => strip.Visibility = strip.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        row.Children.Add(own);
        strip.Picked += c =>
        {
            var pick = deep ? IslandColours.Mix(Colors.Black, c, 0.2) : c;
            Save(IslandColours.Hex(pick));
            own.Background = new SolidColorBrush(pick);
            own.BorderThickness = new Thickness(2.5);
            own.SetResourceReference(Border.BorderBrushProperty, "Ink");
            foreach (var other in row.Children.OfType<Button>().Where(b => b != own))
            {
                other.BorderThickness = new Thickness(1);
                other.SetResourceReference(Border.BorderBrushProperty, "LineStrong");
            }
        };
        box.Children.Add(row);
        box.Children.Add(strip);
        return box;
    }

    /// <summary>The strip's bright colour that a deep island colour came from (to put its marker back).</summary>
    static Color Brighten(Color deep) => Color.FromRgb((byte)Math.Min(255, deep.R * 5), (byte)Math.Min(255, deep.G * 5), (byte)Math.Min(255, deep.B * 5));

    static string ClosedText(string mode) => mode switch
    {
        "pill" => "A pill with the time, your music or a running timer.",
        "tuck" => "Nothing at all until your pointer touches the top of the screen where the island sits.",
        _ => "A thin bar you can just see. Press it to open the island.",
    };

    void SetIslandSize(int pct, bool save = true)
    {
        pct = Math.Clamp(pct, Island.SizeMin, Island.SizeMax);
        if (save) AppPrefs.SetText("islandSize", pct.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _islandSize?.Set((pct - Island.SizeMin) / (double)(Island.SizeMax - Island.SizeMin));
        IslandSizeReset.Content = pct + "%";
        IslandSizeReset.IsEnabled = pct != 100;
        _island?.ReadPrefs();
    }

    void IslandSizeReset_Click(object sender, RoutedEventArgs e) => SetIslandSize(100);

    void IslandMiddle_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.SetText("islandAt", "0.5");
        _island?.ReadPrefs();
    }

    /// <summary>The tray menu's line for the island.</summary>
    (string, System.Windows.Media.Geometry?, bool, Action) IslandTrayItem() => _island != null
        ? ("Hide the island", IslandIcons.Geo("eyeoff"), false, () => IslandAct("hide"))
        : ("Show the island", IslandIcons.Geo("eye"), false, () => { AppPrefs.Set("islandOn", true); ShowIsland(true); });

    void IslandPeekTry_Click(object sender, RoutedEventArgs e)
    {
        if (_island == null) return;
        _island.Open();
    }
}
