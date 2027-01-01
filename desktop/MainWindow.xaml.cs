using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PhoneBridge;

public partial class MainWindow : Window
{
    const int PageHome = 0, PageNotifications = 1, PageSms = 2, PageCall = 3, PageScreen = 4, PagePictures = 5, PageSetup = 6;
    static readonly string[] PageNames = { "Overview", "Notifications", "Messages", "Calls", "Mirror", "Photos", "Settings" };

    readonly BridgeClient _client = new();
    readonly ObservableCollection<NavItem> _nav = new();
    readonly ObservableCollection<NotifItem> _notifs = new();
    readonly ObservableCollection<MessageRow> _recent = new();
    readonly ObservableCollection<Conversation> _convs = new();
    readonly ObservableCollection<MessageRow> _unread = new();
    readonly ObservableCollection<SmsItem> _thread = new();
    readonly ObservableCollection<ContactItem> _contactView = new();
    readonly List<ContactItem> _contacts = new();
    readonly Dictionary<string, string> _names = new(); // the contacts' names by KeyOf their number
    // notifications received (not updates to one already there), for the Today tile
    readonly List<DateTime> _arrivals = new(), _iosArrivals = new();
    readonly string[] _args = Environment.GetCommandLineArgs();
    readonly bool _demo;
    FrameworkElement[] _pages = Array.Empty<FrameworkElement>();
    int _lastPage = -1;

    DeviceEntry? _device;
    bool _userDisconnected = true;
    bool _connecting;
    bool _closing;
    bool _composing;
    bool _syncingMode;
    string _callState = "idle";
    CallWindow? _callWindow;
    readonly LanDiscovery _lan = new();
    readonly ClipSync _clip = new();
    readonly AwayLock _away = new();
    bool _autoPaused;          // the user pressed Disconnect: don't jump back on Wi-Fi until they connect again
    string _linkKind = "";     // Wi-Fi or Bluetooth for the current (or last) link
    string _phoneId = "";      // the phone's Nyx id, from its hello
    /// <summary>What this laptop app expects from the phone app; older phones get an update note.</summary>
    const int PhoneProto = 3;
    int _phoneProto;           // what the phone app has, from its hello too
    string _callWindowWho = "";

    public MainWindow()
    {
        _demo = _args.Contains("--demo");
        _callSound = new(new CallWire(o => _client.TrySendAsync(o), CallDoorAsync));
        InitializeComponent();
        Application.Current.Deactivated += (_, _) => Quiet.LeftNyx = DateTime.UtcNow;
        FitToScreen();
        // a monitor unplugged, the resolution or scaling changed: never leave the window off screen
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(KeepOnScreen);
        IsVisibleChanged += (_, _) => { if (IsVisible) KeepOnScreen(); };
        LoadCachedWallpaper();
        ThemeManager.ApplyTitleBar(this);

        _nav.Add(new NavItem { Title = "Overview", Icon = Theme.Geo("IconGrid") });
        _nav.Add(new NavItem { Title = "Notifications", Icon = Theme.Geo("IconBell") });
        _nav.Add(new NavItem { Title = "Messages", Icon = Theme.Geo("IconMessage") });
        _nav.Add(new NavItem { Title = "Calls", Icon = Theme.Geo("IconPhone") });
        _nav.Add(new NavItem { Title = "Screen mirror", Icon = Theme.Geo("IconMonitor") });
        _nav.Add(new NavItem { Title = "Photos", Icon = Theme.Geo("IconImage") });
        _nav.Add(new NavItem { Title = "Settings", Icon = Theme.Geo("IconSettings") });
        NavList.ItemsSource = _nav;
        _pages = new FrameworkElement[] { PageOverview, PageNotifs, PageMessages, PageCalls, PageMirror, PagePhotos, PageSettings };

        NotifList.ItemsSource = _notifs;
        RecentList.ItemsSource = _recent;
        ConvList.ItemsSource = WhatsAppEnabled ? _waConvs : _convs;
        UnreadList.ItemsSource = _unread;
        ThreadList.ItemsSource = _thread;
        ContactList.ItemsSource = _contactView;

        _client.MessageReceived += msg =>
        {
            string? t = msg["t"]?.ToString();
            if (RemoteInput.Is(t)) RemoteFromPhone(msg);
            // fingers on the second screen go to Windows straight from the link, never waiting on the window
            else if (t == "screen_fingers") ScreenFingers(msg);
            else
            {
                // After input and drawing, so a big file arriving never freezes the window. And only so many
                // wait at once: past that the phone is made to wait (this is the link's own thread).
                _inbox.Wait(5000);
                Dispatcher.InvokeAsync(() => { try { OnMessage(msg); } finally { try { _inbox.Release(); } catch (SemaphoreFullException) { } } },
                    System.Windows.Threading.DispatcherPriority.Background);
            }
        };
        _client.Disconnected += () => Dispatcher.InvokeAsync(() => OnDisconnected(), System.Windows.Threading.DispatcherPriority.Background); // after what arrived before it

        ThemeManager.Changed += SyncThemeControls;
        ThemeManager.Posing += OnThemePosing;
        // the picture of the other theme is kept fresh while the pointer is on the button
        _themeReady.Tick += (_, _) =>
        {
            if (IsVisible && ThemeBtn.IsMouseOver) ThemeManager.Prepare(this);
            else _themeReady.Stop();
        };
        // it's taken as the pointer arrives, so the click starts at once
        ThemeBtn.MouseEnter += (_, _) =>
        {
            ThemeManager.Prepare(this);
            if (!ThemeManager.Spreading) ThemeIcon.Hover(true);
            _themeReady.Start();
        };
        ThemeBtn.MouseLeave += (_, _) => { _themeReady.Stop(); ThemeManager.Forget(); ThemeIcon.Hover(false); };
        SyncThemeControls();

        _lan.PhoneSeen += (id, ep, name) => Dispatcher.InvokeAsync(() => OnPhoneSeen(id, ep, name));
        AllowControlBox.IsChecked = AppPrefs.Get("allowControl", true);
        AllowControlChanged();
        StartWithWindowsBox.IsChecked = AppPrefs.StartWithWindows;
        StreamHideBox.IsChecked = Streaming.WhenStreaming;
        StreamHideAlwaysBox.IsChecked = Streaming.Always;
        // where the phone was last time, so Connect has somewhere to call after a restart
        if (PhoneIpBox.Text.Trim().Length == 0 && AppPrefs.GetText("lastPhoneIp", "") is var lastIp && InputCheck.IsIPv4(lastIp)) PhoneIpBox.Text = lastIp;
        PopupsInGamesBox.IsChecked = AppPrefs.Get("popupsInGames", false);
        InitQuiet();
        InitCallSound();
        ClipSyncBox.IsChecked = AppPrefs.Get("clipSync", true);
        _clip.Attach(this);
        _clip.Copied += text =>
        {
            if (ClipSyncBox.IsChecked == true && _client.IsConnected)
                _ = _client.SendAsync(new JsonObject { ["t"] = "clip", ["text"] = text });
        };
        AwayLockBox.IsChecked = _away.Enabled = AppPrefs.Get("awayLock", false);
        _away.Warning += () => ToastWindow.Show("Locking in 15 seconds", "Your phone left. Move the mouse or press a key to stay.", null, 15, always: true, keep: true);
        _away.Locked += () => Diag.Log("awaylock: phone left, laptop locked");
        SendToBox.IsChecked = AppPrefs.Get("sendTo", true);
        if (SendToBox.IsChecked == true) SendToMenu.Add(); else SendToMenu.Remove();
        if (AppPrefs.Get("browserExt", false)) NativeHost.Register(); // keeps the path right after updates
        TodayWholeDayBox.IsChecked = AppPrefs.Get("todayWholeDay", true);
        InitLaptopSound();
        InitHome();
        InitPhoneExtras();
        InitUpdates();
        MirrorSoundBox.IsChecked = AppPrefs.Get("mirrorSound", true);
        AutoReconnect.IsChecked = AppPrefs.Get("autoReconnect", true);
        WatchMirrorStatus();
        ScrcpyPath.Text = AppPrefs.GetText("scrcpyPath", "scrcpy"); // the one picked with Browse, remembered
        WifiAdbBox.IsChecked = AppPrefs.Get("wifiAdb", false); // it opens the phone's debugging port on the Wi-Fi: yours to choose
        ShowMirrorAdvanced(AppPrefs.Get("mirrorAdvanced", false) || WifiAdbBox.IsChecked == true); // open for whoever already uses it
        var v = typeof(MainWindow).Assembly.GetName().Version;
        VersionText.Text = v == null ? "Nyx" : v.Build > 0 ? $"Nyx {v.Major}.{v.Minor}.{v.Build}" : $"Nyx {v.Major}.{v.Minor}";
        if (v != null) VersionDots.Text = $"V{v.Major}.{v.Minor}"; // the big dotted badge, never stale again
        // USB quality over Wi-Fi: whenever the phone is plugged in, make sure its Wi-Fi debugging is on
        _wifiAdbTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _wifiAdbTimer.Tick += async (_, _) =>
        {
            await ArmWifiAdb();
            try { await UnlockControlIfPlugged(); } catch (Exception ex) { Diag.Log("control: " + ex.Message); }
            // you chose the cable: relink through it whenever it's plugged in (a file on its way finishes first)
            if (LinkPrefer == "usb" && _client.Kind != "USB" && !_connecting && !_closing && !_autoPaused && !_sendingFiles && !FileTransfer.Receiving)
                await ConnectUsbAsync(quiet: true);
            await KeepCallsReadyAsync();
        };
        _wifiAdbTimer.Start();
        UsbSoundBox.IsChecked = AppPrefs.Get("usbSound", true);
        VirtualCam.FillFrame = AppPrefs.Get("webcamFill", false);
        WebcamFillBox.IsChecked = VirtualCam.FillFrame;
        RefreshPaired();
        // at sign-in (or with --minimized): straight to the tray, nothing on screen or taskbar
        if (_args.Contains("--minimized") || AppPrefs.StartedAtSignIn)
        {
            WindowState = WindowState.Minimized;
            EventHandler? once = null;
            once = (_, _) => { ContentRendered -= once; Hide(); WindowState = WindowState.Normal; };
            ContentRendered += once;
        }

        PageSub.Text = DateTime.Now.ToString("dddd, d MMMM");
        ResetThread();
        RefreshEmptyStates();
        RefreshToday();
        SetupNotifApps();
        // once a minute: the dots move along with the clock, and the date turns over at midnight
        var minute = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        minute.Tick += (_, _) => { PageSub.Text = DateTime.Now.ToString("dddd, d MMMM"); RefreshToday(); RefreshNotifAppsDaily(); };
        minute.Start();

        int start = PageHome;
        int i = Array.IndexOf(_args, "--page");
        if (i >= 0 && i + 1 < _args.Length && int.TryParse(_args[i + 1], out int p) && p >= 0 && p < PageNames.Length) start = p;
        NavList.SelectedIndex = start;
    }

    // ------------------------------------------------------------ navigation

    void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ThemeManager.Forget();
        if (_pages.Length == 0 || NavList.SelectedIndex < 0) return;
        int page = NavList.SelectedIndex;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = PageNames[page].ToUpperInvariant();
        LyricsPane?.Close(); // a pop-up was clicked
        EditHome(false);
        HomeEditBtn.Visibility = page == PageHome ? Visibility.Visible : Visibility.Collapsed;
        // Messages always opens on the list with no conversation open; pick one to read it
        if (page == PageSms && _lastPage != PageSms && !_composing && ConvList.SelectedItem != null)
        {
            ConvList.SelectedItem = null;
            ResetThread();
            RefreshEmptyStates();
        }
        _lastPage = page;
        if (page == PageNotifications) _nav[PageNotifications].Count = 0;
        if (page == PageCall || page == PageSms) AskContacts();
        if (page == PageCall || page == PageSetup) RefreshCallSound(); // (another headset since?)
        if (page == PagePictures) { _nav[PagePictures].Count = 0; PhotosOpened(); }
        if (page == PageScreen) RefreshMirror();
        if (_pages[page] == PageSettings) { _ = RefreshWakeSetup(); _ = RefreshPadDriver(); }
        Enter(_pages[page]);
        Dispatcher.InvokeAsync(MovePuck, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    DateTime _contactsAt;

    /// <summary>Someone added on the phone since it linked shows up here too. Not more than twice a minute.</summary>
    void AskContacts()
    {
        if (!_client.IsConnected || DateTime.UtcNow - _contactsAt < TimeSpan.FromSeconds(30)) return;
        _contactsAt = DateTime.UtcNow;
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "get_contacts" });
    }

    void Go(int page) => NavList.SelectedIndex = page;

    void GoMessages_Click(object sender, RoutedEventArgs e) => Go(PageSms);
    void GoNotifs_Click(object sender, RoutedEventArgs e) => Go(PageNotifications);
    System.Windows.Controls.Primitives.Popup? _linkPicker;

    /// <summary>The top-bar pill: a small Nyx card to pick how the phone is linked, Wi-Fi or the USB cable.</summary>
    void LinkPill_Click(object sender, RoutedEventArgs e)
    {
        if (_linkPicker?.IsOpen == true) { _linkPicker.IsOpen = false; return; }
        string now = _client.IsConnected ? _client.Kind : "";
        var list = new StackPanel();
        var head = new TextBlock { Text = "LINK", Style = Theme.StyleOf("Cap"), Margin = new Thickness(12, 6, 12, 8) };
        list.Children.Add(head);

        var popup = new System.Windows.Controls.Primitives.Popup
        {
            PlacementTarget = LinkPill, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            VerticalOffset = 8, StaysOpen = false, AllowsTransparency = true,
            PopupAnimation = Theme.Motion ? System.Windows.Controls.Primitives.PopupAnimation.Fade : System.Windows.Controls.Primitives.PopupAnimation.None
        };

        Border Row(string icon, string title, string sub, bool current, Action pick)
        {
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 4, 0) };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "Online");
            dot.Visibility = current ? Visibility.Visible : Visibility.Hidden;
            var iconBox = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Margin = new Thickness(0, 0, 12, 0) };
            iconBox.SetResourceReference(Border.BackgroundProperty, "Tile2");
            var glyph = new LineIcon { Data = Theme.Geo(icon), Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            glyph.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink");
            iconBox.Child = glyph;
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var t = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold };
            t.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            var st = new TextBlock { Text = sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
            st.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
            words.Children.Add(t);
            words.Children.Add(st);
            var dock = new DockPanel();
            DockPanel.SetDock(iconBox, Dock.Left);
            DockPanel.SetDock(dot, Dock.Right);
            dock.Children.Add(iconBox);
            dock.Children.Add(dot);
            dock.Children.Add(words);
            var row = new Border { Child = dock, Padding = new Thickness(10), CornerRadius = new CornerRadius(14), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "Tile2");
            row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
            row.MouseLeftButtonUp += (_, _) => { popup.IsOpen = false; pick(); };
            System.Windows.Automation.AutomationProperties.SetName(row, title);
            return row;
        }

        list.Children.Add(Row("IconWifi", "Wi-Fi", "Links by itself on the same Wi-Fi", now == "Wi-Fi",
            async () => await SwitchLink("wifi", fromPhone: false)));
        list.Children.Add(Row("IconPlug", "USB cable", "Through the cable, steady and fast", now == "USB",
            async () => await SwitchLink("usb", fromPhone: false)));
        list.Children.Add(Row("IconBluetooth", _iphone.Connected ? _iphone.DeviceName : "iPhone",
            _iphone.Connected ? "Notifications over Bluetooth" : "Notifications over Bluetooth, no app needed", _iphone.Connected,
            async () => await ConnectIphoneAsync(quiet: false)));

        var card = new Border
        {
            Child = list, Width = 300, Padding = new Thickness(6), CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1),
            Margin = new Thickness(12), // room for the shadow
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.35, Direction = 270 }
        };
        card.SetResourceReference(Border.BackgroundProperty, "Tile");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        System.Windows.Documents.TextElement.SetFontFamily(card, Theme.Font("UiFont"));
        popup.Child = card;
        popup.HorizontalOffset = LinkPill.ActualWidth - 300 - 12; // right edges line up
        _linkPicker = popup;
        popup.IsOpen = true;
    }

    string LinkPrefer => AppPrefs.GetText("linkPrefer", "wifi");

    /// <summary>Moves the link to Wi-Fi or the USB cable (from the pill here or the phone's pill).</summary>
    async Task SwitchLink(string kind, bool fromPhone)
    {
        AppPrefs.SetText("linkPrefer", kind);
        _autoPaused = false; // asked for a link: that ends an earlier Disconnect
        string? problem = kind == "usb" ? await ConnectUsbAsync(quiet: false) : await ConnectWifiNowAsync();
        Diag.Log("link: switch to " + kind + " " + (problem ?? "ok"));
        if (problem != null && !_autoPaused) // (Disconnect pressed meanwhile: nothing more to say)
        {
            ToastWindow.Show(kind == "usb" ? "Couldn't link over USB" : "Couldn't link over Wi-Fi", problem, always: true);
            // don't leave "Linking through the USB cable..." up with nothing happening behind it
            if (!_client.IsConnected && !_connecting) SetConn("off", "No phone connected", problem);
            if (fromPhone) await _client.TrySendAsync(new JsonObject { ["t"] = "pc_result", ["action"] = "link_" + kind, ["ok"] = false, ["msg"] = problem });
        }
    }

    /// <summary>Links through the USB cable: adb forwards a laptop port to the phone's internal-only door. Null = linked.</summary>
    async Task<string?> ConnectUsbAsync(bool quiet)
    {
        if (_connecting) return "Already linking, try again in a moment.";
        if (_client.IsConnected && _client.Kind == "USB") return null;
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (adb == null) return "The USB link uses adb, which comes with scrcpy. Download scrcpy on the Mirror page first.";
        var pair = PairStore.Find(_phoneId) ?? PairStore.Phones.FirstOrDefault();
        if (pair == null) return "Pair the phone first.";
        _connecting = true;
        (string Adb, string Serial, int Port)? forward = null;
        try
        {
            var list = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "devices");
            var serial = Mirror.UsbSerial(list.Output);
            if (serial == null) return "Plug the phone in with a USB cable, with USB debugging on (and tap Allow on the phone).";
            _ = UnlockControl(adb, serial, say: false);
            var fwd = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(8), "-s", serial, "forward", "tcp:0", "tcp:47823");
            if (!int.TryParse(fwd.Output.Trim(), out int port) || port is <= 0 or > 65535)
                return "adb couldn't open the cable link: " + fwd.Output.Trim();
            forward = (adb, serial, port);
            if (!quiet && !_autoPaused && !_client.IsConnected) SetConn("busy", pair.Name, "Linking through the USB cable...");
            await _client.ConnectLanAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port), pair, kind: "USB");
            CutFiles();
            if (_autoPaused) { _client.Close(); LinkGone(); SetConn("off", "No phone connected", "Disconnected."); return "Cancelled."; } // you pressed Disconnect meanwhile
            _linkKind = "USB";
            _userDisconnected = false;
            SetConn("on", pair.Name, "Connected over the USB cable, encrypted.");
            var old = _usbForward;
            _usbForward = forward;
            forward = old; // the last link's way through is finished with
            return null;
        }
        catch (Exception ex)
        {
            if (_usbSaid != ex.Message) Diag.Log("usb link: " + (_usbSaid = ex.Message)); // (tried every 30 s: once is enough)
            return "The phone didn't answer through the cable (" + ErrorText.Plain(ex) + "). Update Nyx on the phone and keep it unlocked.";
        }
        finally
        {
            _connecting = false;
            // adb keeps every forward it's given: take back the ones nothing uses
            if (forward is { } f) _ = Mirror.RunAsync(f.Adb, TimeSpan.FromSeconds(6), "-s", f.Serial, "forward", "--remove", "tcp:" + f.Port);
        }
    }

    (string Adb, string Serial, int Port)? _usbForward;
    string _usbSaid = "";

    /// <summary>Links over Wi-Fi straight away, using the phone's last Wi-Fi address. Null = linked.</summary>
    async Task<string?> ConnectWifiNowAsync()
    {
        if (_client.IsConnected && _client.Kind == "Wi-Fi") return null;
        string ip = PhoneIpBox.Text.Trim();
        var pair = PairStore.Find(_phoneId) ?? PairStore.Phones.FirstOrDefault();
        if (pair == null) return "Pair the phone first.";
        if (!InputCheck.IsIPv4(ip)) return "The phone's Wi-Fi address isn't known yet. Put both on the same Wi-Fi; Nyx links by itself.";
        if (_connecting) return "Already linking, try again in a moment.";
        _connecting = true;
        try
        {
            await _client.ConnectLanAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Parse(ip), 47823), pair);
            CutFiles();
            if (_autoPaused) { _client.Close(); LinkGone(); SetConn("off", "No phone connected", "Disconnected."); return "Cancelled."; } // you pressed Disconnect meanwhile
            _linkKind = "Wi-Fi";
            _userDisconnected = false;
            SetConn("on", pair.Name, "Connected over Wi-Fi, encrypted.");
            return null;
        }
        catch (Exception ex) { Diag.Log("wifi link: " + ex.Message); return "The phone isn't reachable on Wi-Fi (" + ErrorText.Plain(ex) + "). Are both on the same Wi-Fi?"; }
        finally { _connecting = false; }
    }

    static readonly IEasingFunction Out = new ExponentialEase { Exponent = 5, EasingMode = EasingMode.EaseOut };

    /// <summary>The selection puck in the rail glides to the chosen icon.</summary>
    void MovePuck()
    {
        if (NavList.ItemContainerGenerator.ContainerFromIndex(NavList.SelectedIndex) is not FrameworkElement item) return;
        double y = item.TranslatePoint(new Point(0, 0), NavList).Y;
        if (!Theme.Motion || !RailPuck.IsLoaded)
        {
            RailPuck.BeginAnimation(Canvas.TopProperty, null);
            Canvas.SetTop(RailPuck, y);
            return;
        }
        RailPuck.BeginAnimation(Canvas.TopProperty,
            new DoubleAnimation(y, TimeSpan.FromMilliseconds(460)) { EasingFunction = new BackEase { Amplitude = 0.25, EasingMode = EasingMode.EaseOut } });
    }

    /// <summary>A page rises into place; its tiles follow one after another.</summary>
    void Enter(FrameworkElement page)
    {
        if (!Theme.Motion || !IsLoaded) return;
        var tiles = FindTiles(page).Take(8).Cast<FrameworkElement>().ToList();
        if (tiles.Count == 0) tiles.Add(page);
        for (int i = 0; i < tiles.Count; i++) Rise(tiles[i], i * 45);
    }

    static void Rise(UIElement el, int delayMs, double from = 18)
    {
        var shift = new TranslateTransform(0, from);
        el.RenderTransform = shift;
        var begin = TimeSpan.FromMilliseconds(delayMs);
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = begin, EasingFunction = Out });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(from, 0, TimeSpan.FromMilliseconds(560)) { BeginTime = begin, EasingFunction = Out });
    }

    static IEnumerable<Border> FindTiles(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is Border b && b.Style == Application.Current.TryFindResource("TileBox") as Style)
            {
                yield return b;
                continue;
            }
            foreach (var t in FindTiles(child)) yield return t;
        }
    }

    void Window_Activated(object? sender, EventArgs e)
    {
        if (NavList.SelectedIndex == PageSms && ConvList.SelectedItem is Conversation c) MarkRead(c);
    }

    /// <summary>A popup is only worth showing when the user is not already looking at that page.</summary>
    bool Watching(int page) => IsActive && WindowState != WindowState.Minimized && NavList.SelectedIndex == page;

    void RefreshEmptyStates()
    {
        NotifEmpty.Visibility = _notifs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearNotifsBtn.Visibility = _notifs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        MarkAllNotifsBtn.Visibility = _notifs.Any(n => n.CanRead) ? Visibility.Visible : Visibility.Collapsed;
        NotifSummary.Text = _notifs.Count switch
        {
            0 => "Nothing new",
            1 => "1 notification",
            _ => _notifs.Count + " notifications"
        };

        RefreshToday(); // "on your phone now" changes whenever the list does

        // the bell never counts more than is actually there (notifications leave when the phone clears them)
        if (_nav.Count > PageNotifications && _nav[PageNotifications].Count > _notifs.Count)
            _nav[PageNotifications].Count = _notifs.Count;

        // Overview: notifications (WhatsApp, Instagram, everything) on the left, unread texts on the right
        _unread.Clear();
        foreach (var n in _notifs.Where(n => !MessageRow.IsText(n)).Take(30)) _unread.Add(MessageRow.From(n));
        ClearUnreadBtn.Visibility = _unread.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        UnreadEmpty.Visibility = _unread.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        // texts are left out here (they have Messages), so "quiet" next to a bell saying 1 would look wrong
        int texts = _notifs.Count(MessageRow.IsText);
        UnreadEmptyTitle.Text = texts == 0 ? "Quiet so far" : "No app notifications";
        UnreadEmptySub.Text = texts == 0
            ? "WhatsApp, Instagram and your other apps' notifications land here while they're on your phone."
            : (texts == 1 ? "1 new text is waiting in Messages." : texts + " new texts are waiting in Messages.");

        _recent.Clear();
        foreach (var c in _waConvs.Concat(_convs).Where(c => c.Unread > 0).OrderByDescending(c => c.LastTime).Take(30))
            _recent.Add(MessageRow.From(c));
        RecentEmpty.Visibility = _recent.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MarkAllReadTile.Visibility = _recent.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        _nav[PageSms].Count = _convs.Sum(c => c.Unread) + _waConvs.Sum(c => c.Unread);

        var shown = ShowingWhatsApp ? _waConvs : _convs;
        ConvEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConvEmpty.Text = ShowingWhatsApp
            ? _notifAccessOff
                ? "WhatsApp chats need notification access, which is off for Nyx on your phone. See the Notifications page for the steps."
                : "WhatsApp chats appear here as messages arrive on your phone. WhatsApp doesn't let other apps read older chats, " +
                  "so they start from when Nyx is running."
            : _smsHelp.Length > 0 ? _smsHelp : "Your text conversations load here once the phone is connected.";
        bool threadOpen = _composing || ConvList.SelectedItem != null;
        ThreadEmpty.Visibility = threadOpen ? Visibility.Collapsed : Visibility.Visible;
        Composer.Visibility = threadOpen ? Visibility.Visible : Visibility.Collapsed;
        ContactEmpty.Visibility = _contactView.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ContactEmpty.Text = _contactHelp != null && _contacts.Count == 0 ? _contactHelp :
            _contacts.Count > 0 && _contactView.Count == 0
            ? "No contact matches that search."
            : _contactsHere && _client.IsConnected ? "No contacts with a phone number on your phone yet."
            : "Contacts from your phone appear here. Click one to fill the number, double-click to call.";
    }

    bool _contactsHere;

    int _phoneToday;
    string _phoneTodayDay = "";

    /// <summary>The Today tile: count since midnight and one dot column per hour for the last 12 hours.</summary>
    void RefreshToday()
    {
        var now = DateTime.Now;
        // whole day (counted on the phone, so nothing is missed while the laptop was off), or
        // what's on the phone right now; Settings picks
        bool wholeDay = AppPrefs.Get("todayWholeDay", true);
        int today = wholeDay
            ? CountToday(_phoneTodayDay == now.ToString("yyyy-MM-dd") ? _phoneToday : null, _arrivals, _iosArrivals, now)
            : _notifs.Count;
        TodayCount.Text = today.ToString();
        TodayCap.Text = wholeDay ? "Today" : "On your phone";
        TodayUnit.Text = wholeDay ? (today == 1 ? "notification today" : "notifications today")
                                  : (today == 1 ? "notification now" : "notifications now");
        // the phone's own arrival times when it sent them (they include while the laptop was off)
        var bars = HourBars((_phoneTimes ?? _arrivals).Concat(_iosArrivals), now);
        if (!bars.SequenceEqual(ActivityBars.Values ?? Array.Empty<int>())) ActivityBars.Values = bars;
        ActivityBars.ToolTip = $"Notifications per hour, last 12 hours. This hour: {bars[11]}";
    }

    List<DateTime>? _phoneTimes;

    /// <summary>The phone's own count when it sent one (it knows every arrival), and the iPhone's on top.</summary>
    internal static int CountToday(int? phone, IEnumerable<DateTime> here, IEnumerable<DateTime> ios, DateTime now) =>
        (phone ?? here.Count(t => t.Date == now.Date)) + ios.Count(t => t.Date == now.Date);

    /// <summary>Arrivals per hour, oldest first: [11] is the last 60 minutes, [0] is 11 to 12 hours ago.</summary>
    internal static int[] HourBars(IEnumerable<DateTime> times, DateTime now)
    {
        var bars = new int[12];
        foreach (var t in times)
        {
            if (t > now) continue;
            int hoursAgo = (int)Math.Floor((now - t).TotalHours);
            if (hoursAgo < 12) bars[11 - hoursAgo]++;
        }
        return bars;
    }

    // ------------------------------------------------------------ theme

    readonly System.Windows.Threading.DispatcherTimer _themeReady = new() { Interval = TimeSpan.FromSeconds(1.7) };

    double _ringBefore;

    void OnThemePosing(bool dark)
    {
        bool back = dark == ThemeManager.IsDark;
        if (!back) _ringBefore = ThemeIcon.Ring;
        ThemeIcon.Pose(dark);
        if (back) ThemeIcon.Ring = _ringBefore;
    }

    void SyncThemeControls()
    {
        ThemeIcon.Pose(ThemeManager.IsDark); // it has changed already, on top of the spread
        _syncingMode = true;
        (ThemeManager.Mode switch { ThemeMode.Light => ModeLight, ThemeMode.Dark => ModeDark, _ => ModeAuto }).IsChecked = true;
        _syncingMode = false;
        MoveSegThumb();
    }

    static double SegAt(ThemeMode m) => 76 * (m switch { ThemeMode.Light => 0, ThemeMode.Dark => 1, _ => 2 });

    void MoveSegThumb()
    {
        double x = SegAt(ThemeManager.Mode);
        if (!Theme.Motion || !IsLoaded) { SegThumbX.BeginAnimation(TranslateTransform.XProperty, null); SegThumbX.X = x; return; }
        SegThumbX.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(x, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut } });
    }

    Point CentreOf(FrameworkElement el) =>
        el.TranslatePoint(new Point(el.ActualWidth / 2, el.ActualHeight / 2), (UIElement)Content);

    void ThemeBtn_Click(object sender, RoutedEventArgs e)
    {
        if (ThemeManager.Spreading) return; // one at a time, as on the website
        ThemeManager.SetMode(ThemeManager.IsDark ? ThemeMode.Light : ThemeMode.Dark, this, CentreOf(ThemeBtn), ThemeIcon);
    }

    void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_syncingMode || sender is not RadioButton rb) return;
        var mode = rb == ModeLight ? ThemeMode.Light : rb == ModeDark ? ThemeMode.Dark : ThemeMode.Auto;
        // the choice sits where it will be before the new look's picture is taken
        SegThumbX.BeginAnimation(TranslateTransform.XProperty, null);
        SegThumbX.X = SegAt(mode);
        ThemeManager.SetMode(mode, this, CentreOf(rb));
    }

    // ------------------------------------------------------------ live dots

    /// <summary>A soft ring pulses out of a red dot: the app's only looping motion, used for "live".</summary>
    static void Pulse(Ellipse? halo, UIElement? dot, bool on)
    {
        if (halo != null)
        {
            var st = (ScaleTransform)halo.RenderTransform;
            if (!on || !Theme.Motion)
            {
                halo.Tag = null;
                halo.BeginAnimation(OpacityProperty, null); halo.Opacity = 0;
                st.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                return;
            }
            // three beats when a phone links, then still: one that never stopped kept the laptop redrawing all day
            if (halo.Tag != null) return;
            halo.Tag = "linked";
            halo.Opacity = 0;
            var beats = new RepeatBehavior(3);
            var grow = new DoubleAnimation(1, 2.6, TimeSpan.FromSeconds(1.8)) { RepeatBehavior = beats, EasingFunction = Out, FillBehavior = FillBehavior.Stop };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            halo.BeginAnimation(OpacityProperty, new DoubleAnimation(0.45, 0, TimeSpan.FromSeconds(1.8)) { RepeatBehavior = beats, FillBehavior = FillBehavior.Stop });
        }
        if (dot != null)
        {
            if (!on || !Theme.Motion) { dot.BeginAnimation(OpacityProperty, null); dot.Opacity = 1; return; }
            dot.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(0.7)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }
    }

    // ------------------------------------------------------------ starting up

    /// <summary>
    /// Buttons and switches whose label is two lines of text (or a picture and a word) get that
    /// text as their name, so a screen reader says what they are: "Allow control from the phone".
    /// </summary>
    internal static void NameForReaders(DependencyObject root)
    {
        foreach (var c in Descendants(root).OfType<ButtonBase>())
        {
            if (!string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(c)) || c.Content is string) continue;
            var words = Descendants(c).OfType<TextBlock>().Select(t => t.Text?.Trim() ?? "").Where(t => t.Length > 0).ToList();
            if (words.Count == 0) continue;
            System.Windows.Automation.AutomationProperties.SetName(c, words[0]);
            if (words.Count > 1 && string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetHelpText(c)))
                System.Windows.Automation.AutomationProperties.SetHelpText(c, string.Join(" ", words.Skip(1)));
        }
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject d)
    {
        foreach (var c in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
        {
            yield return c;
            foreach (var g in Descendants(c)) yield return g;
        }
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        NameForReaders(this);
        MovePuck();
        Enter(_pages[NavList.SelectedIndex]);
        if (!_demo) _lan.Start();
        _ = Task.Run(() => FileTransfer.CleanLeftovers());
        RefreshInstallOffer();
        // give Windows' own "allow?" question a few seconds first, then check what it decided
        _ = Task.Delay(8000).ContinueWith(_ => Dispatcher.BeginInvoke(CheckFirewall));
        SetUpTray();
        SetUpIphone();
        SetUpIsland();
        // a virtual display left switched on (a session that never ended, a restart, or the driver
        // install itself, which switches it on): Windows puts windows on it, Nyx's own included,
        // where nobody can see them. Nothing is on the phone now, so bring everything back.
        if (!_demo)
        {
            bool crashed = AppPrefs.Get("screenOn", false);
            AppPrefs.Set("screenOn", false);
            _ = Task.Run(() =>
            {
                var t = SecondScreen.FindTargetAnyway();
                if (t != null)
                {
                    SecondScreen.Tidy(t);
                    Diag.Log("second screen: switched off a virtual display nothing was using" + (crashed ? " (a session that didn't end)" : ""));
                }
            });
        }
        // heartbeat: the phone drops a link that goes quiet for 75 s, which is how it notices
        // this laptop went to sleep without closing the connection
        var heartbeat = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        heartbeat.Tick += async (_, _) =>
        {
            if (!_client.IsConnected) return;
            // pings for a minute and a half without a word back: gone without closing. Say so, instead of looking linked
            if (!_sendingFiles && _client.Quiet > TimeSpan.FromSeconds(95)) { Diag.Log("link: no answer for " + (int)_client.Quiet.TotalSeconds + " s, dropped"); _client.Drop(); return; }
            await _client.TrySendAsync(new JsonObject { ["t"] = "ping" });
        };
        heartbeat.Start();
        await RefreshDevicesAsync();
        if (_demo) LoadDemo();
        // files named on the command line go to the phone once it's connected
        if (App.StartupFiles.Count > 0) SendQueue.Add(App.StartupFiles);
    }

    // ------------------------------------------------------------------ files

    readonly Dictionary<string, string> _unconfirmed = new(); // files gone out that the phone hasn't answered for yet: id, path
    bool _sendingFiles;
    int _links; // counts the links that ended, so a file being sent knows when its own did

    void SendFile_Click(object sender, RoutedEventArgs e) => PickAndSendFiles();

    /// <summary>Sends what waited for the phone, and what another launch handed over.</summary>
    /// <param name="justCame">The files handed over this moment: if they can't go yet, that's said.</param>
    public async void SendQueuedFiles(List<string>? justCame = null)
    {
        if (_client.IsConnected)
            foreach (var (isLink, value) in SendQueue.TakeNotes())
            {
                // shared from Windows' Share window: a link opens on the phone, text goes on its clipboard
                bool went = await _client.TrySendAsync(isLink
                    ? new JsonObject { ["t"] = "open_url", ["url"] = value }
                    : new JsonObject { ["t"] = "clip", ["text"] = value });
                if (!went) { ToastWindow.Show("Not sent", "The phone's link dropped. Share it again when it's back."); continue; }
                ToastWindow.Show(isLink ? "Link sent to your phone" : "Text sent to your phone",
                    isLink ? (LinkOpen.Safe(value)?.Host ?? value) : "Ready to paste on the phone.");
            }
        // (after the notes: while one goes out, sending files can begin or the phone can leave)
        if (!_client.IsConnected || _sendingFiles)
        {
            Diag.Log("send queue: waiting (phone not connected or busy)");
            if (justCame?.Count > 0) SayWaiting(justCame);
            return;
        }
        var files = SendQueue.Take();
        Diag.Log("send queue: " + files.Count + " file(s) to send");
        if (files.Count > 0) await SendFilesAsync(files);
    }

    /// <summary>Choose files and send them to the phone (also used by the tray panel).</summary>
    public async void PickAndSendFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = "Send to your phone" };
        if (dlg.ShowDialog(this) == true) await SendFilesAsync(dlg.FileNames);
    }

    /// <summary>Sends them, or keeps them for when they can go. Says why the last one that failed did (null: none).</summary>
    async Task<string?> SendFilesAsync(IEnumerable<string> paths)
    {
        var files = paths.Where(System.IO.File.Exists).Take(201).ToList();
        if (files.Count > 200) { files.RemoveAt(200); ToastWindow.Show("The first 200 are sent", "Send the rest after them."); }
        if (files.Count == 0) { ToastWindow.Show("Nothing to send", "Only files can be sent, not folders."); return "Nothing to send."; }
        if (!_client.IsConnected || _sendingFiles)
        {
            // kept, not refused: they go as soon as the phone links (that's usually seconds away), or after what's being sent
            SendQueue.Add(files);
            SayWaiting(files);
            return null;
        }
        _sendingFiles = true;
        string? failed = null;
        int sent = 0;
        bool waiting = false;
        try
        {
            for (int i = 0; i < files.Count; i++)
            {
                string path = files[i], name = System.IO.Path.GetFileName(path), id = "";
                string prefix = files.Count > 1 ? $"({i + 1} of {files.Count}) " : "";
                int lastPct = -1, link = _links;
                bool refused = false;
                string? problem = await FileTransfer.SendAsync(path, async msg =>
                {
                    if (msg["t"]?.ToString() == "file_start") _unconfirmed[id = msg["id"]!.ToString()] = path;
                    // the phone has said no (it's full, say): the rest would be for nothing
                    else if (link == _links && !_unconfirmed.ContainsKey(id)) { refused = true; return false; }
                    // a file's pieces count only over the link it started on: a newer one never saw its start
                    return await _client.TrySendAsync(msg) && link == _links;
                }, p =>
                {
                    int pct = (int)(p * 100);
                    if (pct == lastPct) return;
                    lastPct = pct;
                    Dispatcher.InvokeAsync(() => StatusText.Text = $"Sending {prefix}{name} to your phone · {pct}%");
                });
                if (refused) continue; // (why was said when the answer came)
                if (problem != null)
                {
                    if (link != _links || !_client.IsConnected || problem == FileTransfer.LinkDropped)
                    {
                        // the link died: Nyx relinks by itself, so finish the job then instead of dropping it
                        var left = files.Skip(i).ToList();
                        SendQueue.Add(left);
                        waiting = link == _links || !_client.IsConnected; // (another link may have taken over already: then they go on at once)
                        Diag.Log("send: link dropped, " + left.Count + " file(s) wait for the phone");
                        if (waiting) ToastWindow.Show("Sending paused", "Your phone's link dropped. Nyx sends " + (left.Count == 1 ? name : left.Count + " files") + " when it's back.");
                        break;
                    }
                    _unconfirmed.Remove(id);
                    ToastWindow.Show("Couldn't send " + name, failed = problem);
                    continue; // only this one: the others still go
                }
                sent++;
            }
            StatusText.Text = sent < files.Count ? (sent == 0 ? "Not sent." : $"Sent {sent} of {files.Count} files to your phone.")
                : sent == 1 ? "Sent to your phone." : $"Sent {sent} files to your phone.";
        }
        finally { _sendingFiles = false; }
        // anything handed over meanwhile (not what just failed: that waits for the next link, never a loop)
        if (!waiting) SendQueuedFiles();
        return failed;
    }

    /// <summary>These files can't go yet: say when they will.</summary>
    void SayWaiting(List<string> files)
    {
        string go = files.Count == 1 ? "It goes" : "They go";
        if (_client.IsConnected) { ToastWindow.Show("Still sending", go + " next, right after what's being sent now."); return; }
        ToastWindow.Show("Waiting for your phone", go + " as soon as your phone links.");
        StatusText.Text = "Waiting for your phone to send " + (files.Count == 1 ? System.IO.Path.GetFileName(files[0]) : files.Count + " files") + ".";
    }

    /// <summary>A link ended or another took over: what was half sent or half received can't go on over a new one.</summary>
    void CutFiles()
    {
        _links++;
        FileTransfer.AbortAll();
        SendQueue.Add(_unconfirmed.Values); // these may never have arrived: they go again
        _unconfirmed.Clear();
    }

    void OnFileReceived(FileTransfer.Received f)
    {
        if (OnPhotoArrived(f)) return; // a photo you clicked on the Photos page: opened, copied or shown
        StatusText.Text = f.Ok ? "Received " + f.Name + " from your phone." : "Couldn't receive " + f.Name + ".";
        if (!f.Ok) { ToastWindow.Show("Couldn't receive " + f.Name, f.Message, personal: true); return; }
        // click the notice to see the file in its folder (it is never opened by itself)
        ToastWindow.Show("Received " + f.Name, "From your phone · Downloads\\Nyx. Click to show it.", () =>
        {
            try { Sys.ShowInFolder(f.Path!); } catch { }
        }, 10, personal: true);
    }

    // drag files onto the window to send them
    static bool HasFiles(DragEventArgs e) => e.Data.GetDataPresent(DataFormats.FileDrop);

    void Window_DragEnter(object sender, DragEventArgs e)
    {
        if (!HasFiles(e)) return;
        _dragOver = true;
        if (DropVeil.Visibility == Visibility.Visible) return;
        DropHint.Text = _client.IsConnected ? "They go to your phone's Downloads/Nyx folder." : "Connect your phone first.";
        DropVeil.Visibility = Visibility.Visible;
        if (Theme.Motion) DropVeil.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 0.94, TimeSpan.FromMilliseconds(160)));
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasFiles(e) && _client.IsConnected ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_DragLeave(object sender, DragEventArgs e)
    {
        // leaving a part of the window raises this too, with an Enter for the next part right behind it.
        // Without one the files left the window, or Esc let go of them
        _dragOver = false;
        Dispatcher.BeginInvoke(() => { if (!_dragOver) DropVeil.Visibility = Visibility.Collapsed; });
    }

    bool _dragOver;

    async void Window_Drop(object sender, DragEventArgs e)
    {
        DropVeil.Visibility = Visibility.Collapsed;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await SendFilesAsync(paths);
    }

    // ------------------------------------------------------------------ tray

    public const int PageSmsIndex = PageSms, PageCallIndex = PageCall, PageNotificationsIndex = PageNotifications, PageScreenIndex = PageScreen;
    TrayIcon? _tray;
    TrayFlyout? _flyout;
    DateTime _flyoutClosedAt;
    bool _quitting, _btOn, _wifiOn;

    TrayMenu? _trayMenu;

    /// <summary>Nyx lives in the tray: click for the phone panel, right-click to open or quit.</summary>
    void SetUpTray()
    {
        if (_tray != null) return;
        System.Drawing.Icon? icon = null;
        try { icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }
        _tray = new TrayIcon("Nyx", icon);

        // one click: the phone panel, straight away (waiting out the double-click time felt slow)
        _tray.MouseClick += button =>
        {
            // In Windows 11's hidden-icons menu the first click closes the menu, so the icon never
            // hears the second click of a double-click. Nyx listens for it itself for a moment.
            if (button == System.Windows.Forms.MouseButtons.Left)
                Dispatcher.Invoke(() =>
                {
                    if (!TrayClickIsInOverflow()) { ToggleFlyout(); return; }
                    // hidden-icons menu: wait out the double-click time before the panel, so it
                    // can't get in the way; a second click in that time opens Nyx instead
                    bool doubled = false;
                    bool armed = SecondClick.Arm(() => Dispatcher.BeginInvoke(() =>
                    {
                        doubled = true;
                        ShowFromTray(-1);
                        // When the hidden-icons menu finishes closing, Windows hands focus back to
                        // whatever was in front before it opened. Wait for it to go, then for a
                        // moment keep coming forward if something takes the focus back.
                        var started = DateTime.UtcNow;
                        int tries = 0;
                        var watch = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
                        watch.Tick += (_, _) =>
                        {
                            double ms = (DateTime.UtcNow - started).TotalMilliseconds;
                            if (ms > 2000 || tries >= 3) { watch.Stop(); return; }
                            if (TrayOverflowOpen()) return; // still closing
                            if (!IsActive) { tries++; ForceToFront(this); }
                        };
                        watch.Start();
                    }));
                    Diag.Log("tray: click in hidden icons" + (armed ? "" : " (couldn't watch for a second click)"));
                    var wait = new System.Windows.Threading.DispatcherTimer
                        { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime + 40) };
                    wait.Tick += (_, _) => { wait.Stop(); if (!doubled && !SecondClick.Caught) ToggleFlyout(); };
                    wait.Start();
                });
            else if (button == System.Windows.Forms.MouseButtons.Right) Dispatcher.Invoke(() => TrayMenuNow().Show());
        };
        // build the panel once while idle, so its code and layout are loaded before the first click
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () =>
        {
            try { new TrayFlyout(this, FlyoutNow()).Close(); } catch { }
        });
        // double-click: the first click already opened the panel; swap it for Nyx itself
        _tray.MouseDoubleClick += button =>
        {
            if (button != System.Windows.Forms.MouseButtons.Left) return;
            Dispatcher.Invoke(() => { _flyout?.Dismiss(); ShowFromTray(-1); });
        };
    }

    /// <summary>
    /// Puts a window in front even when Windows' focus rules would only flash it in the
    /// taskbar (after a tray click it can't see as Nyx's own): briefly joins the input of the
    /// window that has focus, which lets the switch through, then lets go again.
    /// </summary>
    public static void ForceToFront(Window w)
    {
        var me = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (me == IntPtr.Zero) { w.Activate(); return; }
        var front = TrayNative.GetForegroundWindow();
        uint frontThread = TrayNative.GetWindowThreadProcessId(front, IntPtr.Zero);
        uint myThread = TrayNative.GetCurrentThreadId();
        bool joined = front != IntPtr.Zero && frontThread != myThread && TrayNative.AttachThreadInput(myThread, frontThread, true);
        try
        {
            // a key press from Nyx itself (an unassigned key, so nothing reacts to it) makes
            // Nyx "the app you used last", which Windows lets come to the front
            TrayNative.TapUnusedKey();
            TrayNative.BringWindowToTop(me);
            TrayNative.SetForegroundWindow(me);
            w.Activate();
        }
        finally
        {
            if (joined) TrayNative.AttachThreadInput(myThread, frontThread, false);
        }
        // last resort: on top for a moment, so it's at least visible
        bool ok = TrayNative.GetForegroundWindow() == me;
        if (!ok) { w.Topmost = true; w.Topmost = false; }
        Diag.Log("bring to front: " + (ok ? "done" : "Windows refused"));
    }

    /// <summary>Windows 11's hidden-icons menu is still on screen (it fades out after a click).</summary>
    static bool TrayOverflowOpen()
    {
        foreach (var cls in new[] { "TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow" })
        {
            var h = TrayNative.FindWindowEx(IntPtr.Zero, IntPtr.Zero, cls, null);
            if (h != IntPtr.Zero && TrayNative.IsWindowVisible(h)) return true;
        }
        return false;
    }

    /// <summary>True when the pointer isn't on any taskbar: the click came from the hidden-icons menu.</summary>
    static bool TrayClickIsInOverflow()
    {
        if (!TrayNative.GetCursorPos(out var p)) return false;
        bool onBar = false;
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
        {
            IntPtr h = IntPtr.Zero;
            while ((h = TrayNative.FindWindowEx(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
                if (TrayNative.GetWindowRect(h, out var r) && p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom)
                    onBar = true;
        }
        return !onBar;
    }

    static class TrayNative
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct POINT { public int X, Y; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        /// <summary>Presses and releases key 0xE8, which no keyboard has and nothing listens for.</summary>
        public static void TapUnusedKey()
        {
            keybd_event(0xE8, 0, 0, UIntPtr.Zero);
            keybd_event(0xE8, 0, 2 /* KEYEVENTF_KEYUP */, UIntPtr.Zero);
        }
    }

    TrayMenu TrayMenuNow() => _trayMenu ??= new TrayMenu(new (string, Geometry?, bool, Action)?[]
    {
        ("Open Nyx", (Geometry)FindResource("IconGrid"), false, () => ShowFromTray(-1)),
        _focus.On && !_focus.ByPhone ? ("End focus", (Geometry)FindResource("IconMoon"), false, EndFocus)
            : ("Focus for " + FocusDialControl.Label(FocusQuick(1)), (Geometry)FindResource("IconMoon"), false, () => StartFocus(TimeSpan.FromMinutes(FocusQuick(1)))),
        ("Send files…", (Geometry)FindResource("IconUpload"), false, PickAndSendFiles),
        ("Find phone", (Geometry)FindResource("IconBell"), false, () => RingFromTray()),
        IslandTrayItem(),
        null,
        ("Quit Nyx", (Geometry)FindResource("IconPower"), true, QuitFromTray),
    });

    /// <summary>One of its lines changed: it's made again the next time it opens.</summary>
    void DropTrayMenu()
    {
        _trayMenu?.Close();
        _trayMenu = null;
    }

    void ToggleFlyout()
    {
        // a click on the tray icon first takes focus away (closing the panel): don't reopen at once
        if (_flyout != null || (DateTime.UtcNow - _flyoutClosedAt).TotalMilliseconds < 300)
        {
            _flyout?.Dismiss();
            return;
        }
        var panel = _flyout = new TrayFlyout(this, FlyoutNow());
        _flyout.Closed += (_, _) => { _flyout = null; _flyoutClosedAt = DateTime.UtcNow; };
        // Shown at once, but it only takes focus after the double-click time: taking focus
        // closes Windows' hidden-icons menu, which would swallow the second click of a double-click.
        _flyout.ShowActivated = false;
        _flyout.Show();
        var focusLater = new System.Windows.Threading.DispatcherTimer
            { Interval = TimeSpan.FromMilliseconds(System.Windows.Forms.SystemInformation.DoubleClickTime) };
        focusLater.Tick += (_, _) => { focusLater.Stop(); if (ReferenceEquals(_flyout, panel)) panel.Activate(); };
        focusLater.Start();
    }

    FlyoutState FlyoutNow()
    {
        bool on = _client.IsConnected || _demo;
        return new FlyoutState(
            PhoneName.Text, on,
            on ? (_linkKind.Length > 0 ? "Connected over " + _linkKind : "Connected") : "Nyx connects by itself when your phone is on the same Wi-Fi.",
            PhoneWall.Source, PhoneDots.DotBrush,
            _btOn, _wifiOn, BatteryText.Text,
            _nav[PageNotifications].Count + _nav[PageSms].Count,
            RecentPeople(3));
    }

    /// <summary>Brings the window back, optionally on a page (and with a number ready to dial).</summary>
    public void ShowFromTray(int page, string? dial = null)
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        ForceToFront(this);
        if (page >= 0) Go(page);
        if (dial != null) DialBox.Text = dial;
    }

    public void QuitFromTray()
    {
        _quitting = true;
        Close();
    }

    /// <returns>True when the phone rings now.</returns>
    public bool RingFromTray()
    {
        if (!_ringing) ToggleRing();
        return _ringing;
    }

    bool _toldAboutTray;

    /// <summary>Closing the window keeps Nyx in the tray, so the phone stays linked.</summary>
    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_quitting || _tray == null) return;
        e.Cancel = true;
        Hide();
        if (!_toldAboutTray && !AppPrefs.Get("toldAboutTray", false))
        {
            _toldAboutTray = true;
            AppPrefs.Set("toldAboutTray", true);
            ToastWindow.Show("Nyx is still running", "It stays in the tray so your phone stays linked. Right-click the tray icon to quit.", always: true);
        }
    }

    void Window_Closed(object? sender, EventArgs e)
    {
        _closing = true;
        // quitting mid-session (or while the phone is asked): windows back and the invisible screen off first, as when it ends
        if (_screen?.Running == true || _screenWanted)
        {
            _screen?.Stop();
            try { _screenPreparing.Wait(6000); } catch (AggregateException) { } // Windows goes on switching it on without Nyx
            if (SecondScreen.FindTargetAnyway() is { } on) SecondScreen.Tidy(on);
            AppPrefs.Set("screenOn", false);
        }
        else try { _screenTidied.Wait(5000); } catch (AggregateException) { } // the last one is still being put away
        NotListening();
        _sound?.StopAndWait(); // programs that play on the phone are turned up here again
        _flyout?.Close();
        if (_tray != null) { _tray.Dispose(); _tray = null; }
        _iphone.Dispose();
        _userDisconnected = true;
        ThemeManager.Changed -= SyncThemeControls;
        ThemeManager.Posing -= OnThemePosing;
        _themeReady.Stop();
        _lan.Dispose();
        _client.Close();
        FileTransfer.AbortAll(); // nothing half-received stays in Downloads
        _pump.Dispose();
        _padMade?.Dispose();
        CloseCallWindow();
        _callRoute.Stop();
        _callSound.Stop(); // calls are the phone's alone again
    }

    // ------------------------------------------------------------ connection

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();

    /// <summary>The three-step guide: only while no phone has ever been paired here.</summary>
    void RefreshStart()
    {
        bool show = PairStore.Phones.Count == 0 && !_client.IsConnected && _pairing == null;
        StartPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && StartQr.Source == null)
            try { StartQr.Source = Qr.Make("https://harshit269.github.io/Nyx/#android").ToImage(); } catch { }
        if (show) StatusText.Text = "Welcome! Follow the steps below to link your Android phone.";
    }

    /// <summary>Phones that said they no longer know this laptop, so the device list doesn't promise they link by themselves.</summary>
    readonly HashSet<string> _unpairedOnPhone = new();
    DateTime _recvShown;

    /// <summary>
    /// The list below holds Bluetooth phones only. A phone paired over Wi-Fi isn't in it, and then
    /// "no paired phones" would be wrong: say where it is instead.
    /// </summary>
    void SetEmptyText()
    {
        var wifi = PairStore.Phones.FirstOrDefault();
        DeviceEmpty.Text = wifi != null && _unpairedOnPhone.Contains(wifi.Id)
            ? wifi.Name + " was unpaired on the phone, so it can't link until you pair again: on the phone, Settings > Pair another laptop; here, Settings > Phone control > Forget, then Pair."
            : wifi != null
            ? wifi.Name + " is paired over Wi-Fi: Nyx links by itself when it's on the same Wi-Fi with Nyx open, or press Connect. To link over Bluetooth too, pair it in Windows Bluetooth settings, then refresh."
            : "No phone yet. Install Nyx on your Android phone (harshit269.github.io/Nyx), open it and keep it on this Wi-Fi: it shows up here with a Pair button. No shared Wi-Fi? Pair the phone in Windows Bluetooth settings, then refresh.";
    }

    async Task RefreshDevicesAsync()
    {
        try
        {
            var (devices, sure) = await BridgeClient.GetPairedDevicesAsync();
            DeviceList.ItemsSource = devices;
            if (devices.Count > 0 && sure) DeviceList.SelectedIndex = 0; // a guess could be your earbuds
            DeviceEmpty.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            SetEmptyText();
            DeviceList.Visibility = devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception ex)
        {
            SetConn("off", "Bluetooth is off", "Turn Bluetooth on and refresh. (" + ErrorText.Plain(ex) + ")");
        }
    }

    string _androidState = "off", _androidTitle = "";

    /// <summary>The top-bar pill: the Android phone while it's linked, else a connected iPhone.</summary>
    void RefreshPill()
    {
        var (state, title, kind) = PhonePill.Pick(_androidState, _androidTitle, _linkKind, _iphone.Connected, _iphone.DeviceName);
        StatusDot.SetResourceReference(Shape.FillProperty, state switch { "on" => "Online", "busy" => "Ink3", _ => "LineStrong" });
        Pulse(LinkHalo, null, state == "on");
        Pulse(null, StatusDot, state == "busy");
        DeviceTitle.Text = title;
        LinkKind.Text = kind.Length > 0 ? "· " + kind : "";
        IslandPhone();
    }

    /// <param name="state">off, busy or on</param>
    void SetConn(string state, string title, string detail)
    {
        _androidState = state;
        _androidTitle = title;
        if (state == "on") _away.Cancel();
        PhoneName.Text = state == "off" ? "Not connected" : title;
        StatusText.Text = detail;
        FitWallHint();
        DevicePanel.Visibility = state == "off" ? Visibility.Visible : Visibility.Collapsed;
        if (state == "off" && DeviceEmpty != null) { SetEmptyText(); CheckFirewall(); }
        if (state == "on" && FirewallPanel != null) FirewallPanel.Visibility = Visibility.Collapsed; // the phone got through: nothing to fix right now
        if (StartPanel != null) RefreshStart();
        if (NearbyPanel != null) RefreshNearby();
        PhoneIcons.Visibility = state == "on" && _haveStatus ? Visibility.Visible : Visibility.Collapsed;
        ConnectedRow.Visibility = state == "off" ? Visibility.Collapsed : Visibility.Visible;
        ConnectedText.Text = state == "on" ? "Connected" : "Connecting";
        if (state == "off") { _haveStatus = false; HomeBattery(-1, "Ink", ""); }
        PhoneScreen.Opacity = state == "on" ? 1 : 0.4; // the phone picture dims while it's away
        if (state == "on" && _client.Kind.Length > 0) _linkKind = _client.Kind;
        RefreshPill();
        RefreshPaired();
        ConnectBtn.Content = state switch { "on" => "Disconnect", "busy" => "Cancel", _ => "Connect" };
        ConnectBtn.Style = Theme.StyleOf(state == "off" ? "BtnInk" : "Btn");
        ConnectBtn.Tag = "20";
    }

    async void Connect_Click(object sender, RoutedEventArgs e)
    {
        // The button reads Disconnect or Cancel only while linked or linking. Waiting to relink, it
        // reads Connect, and pressing it used to pause every way of linking instead.
        if (_client.IsConnected || _androidState == "busy") // busy covers the few seconds between retries too
        {
            _userDisconnected = true;
            _autoPaused = true;
            _away.Cancel(); // you disconnected on purpose
            _client.Close();
            LinkGone();
            SetConn("off", "No phone connected", "Pick your phone below, then connect.");
            CloseCallWindow();
            SetCall("idle", "", "");
            return;
        }
        _autoPaused = false;
        if (_connecting) { StatusText.Text = "Already linking, one moment."; return; }
        // a paired phone with a known Wi-Fi address: call it there first
        string? wifiError = null;
        if (PairStore.Phones.Count > 0 && InputCheck.IsIPv4(PhoneIpBox.Text.Trim()))
        {
            var name = (PairStore.Find(_phoneId) ?? PairStore.Phones[0]).Name;
            SetConn("busy", name, "Calling your phone on Wi-Fi...");
            wifiError = await ConnectWifiNowAsync();
            if (_autoPaused) return; // you pressed Cancel meanwhile
            if (wifiError == null) return;
            SetConn("off", "No phone connected", wifiError);
        }
        if (DeviceList.SelectedItem is not DeviceEntry device)
        {
            // paired over Wi-Fi with no address to call yet: say what helps, not "pick from the list" (there is none)
            StatusText.Text = wifiError ?? (PairStore.Phones.Count > 0
                ? "Looking for " + (PairStore.Find(_phoneId) ?? PairStore.Phones[0]).Name + " on this Wi-Fi. Open Nyx on the phone: it links by itself when both are on the same Wi-Fi."
                : "Pick a phone from the list first.");
            return;
        }
        _device = device;
        _userDisconnected = false;
        // a failed first attempt just reports why; only a dropped live link retries by itself
        if (!await TryConnectAsync(wifiError)) _userDisconnected = true;
    }

    /// <param name="wifiError">What went wrong over Wi-Fi just before, if that was tried first.</param>
    async Task<bool> TryConnectAsync(string? wifiError = null)
    {
        if (_device == null || _connecting) return false;
        _connecting = true;
        SetConn("busy", _device.Name, "Connecting over Bluetooth...");
        try
        {
            await _client.ConnectAsync(_device.Id);
            if (_userDisconnected)
            {
                _client.Close();
                return false;
            }
            SetConn("on", _device.Name, "Connected. Waiting for the phone to say hello.");
            return true;
        }
        catch (Exception ex)
        {
            if (!_userDisconnected)
                SetConn("off", "Could not connect", ex.GetType() == typeof(InvalidOperationException) ? ex.Message // ours: it says what to do
                    : wifiError != null ? wifiError + " Bluetooth didn't work either (" + ErrorText.Plain(ex) + ")."
                    : "Couldn't link over Bluetooth (" + ErrorText.Plain(ex) + "). Is the phone close by, with Bluetooth on and Nyx open?");
            return false;
        }
        finally
        {
            _connecting = false;
        }
    }

    // ----------------------------------------------------------- phone card

    bool _haveStatus;

    /// <summary>Bluetooth, Wi-Fi, signal bars and battery, as the phone reports them.</summary>
    void ShowStatus(JsonObject m)
    {
        _haveStatus = true;
        PhoneIcons.Visibility = Visibility.Visible;
        _btOn = B(m, "bt"); _wifiOn = B(m, "wifi");
        IconBt.Opacity = _btOn ? 1 : 0.3;
        IconWifi.Opacity = _wifiOn ? 1 : 0.3;
        int signal = -1;
        try { signal = m["signal"]?.GetValue<int>() ?? -1; } catch { }
        SignalBars.Visibility = signal < 0 ? Visibility.Collapsed : Visibility.Visible;
        for (int i = 0; i < SignalBars.Children.Count; i++)
            if (SignalBars.Children[i] is Shape bar)
                bar.SetResourceReference(Shape.FillProperty, i < signal ? "Ink" : "DotOff");
        int pct = -1;
        try { pct = m["battery"]?.GetValue<int>() ?? -1; } catch { }
        pct = Math.Clamp(pct, -1, 100);
        bool charging = B(m, "charging");
        BatteryText.Text = pct < 0 ? "" : pct + "%";
        BatteryFill.Width = pct < 0 ? 0 : Math.Max(1.5, 13.5 * pct / 100.0);
        bool saver = B(m, "saver");
        // green while charging, red when low, yellow in battery saver, plain otherwise
        string tone = charging ? "Charge" : pct >= 0 && pct <= 15 ? "Red" : saver ? "Saver" : "Ink";
        BatteryFill.SetResourceReference(Border.BackgroundProperty, tone);
        HomeBattery(pct, tone, charging ? "Charging" : saver ? "Battery saver is on" : pct is >= 0 and <= 15 ? "Low" : "");
        BatteryText.SetResourceReference(TextBlock.ForegroundProperty, tone);
        BatteryText.ToolTip = charging ? "Charging" : saver ? "Battery saver is on" : pct >= 0 && pct <= 15 ? "Battery low" : null;
        if (_linkKind.Length > 0)
            LinkKind.Text = "· " + _linkKind + (pct >= 0 ? " · " + pct + "%" : "");
        (_phonePct, _phoneCharging) = (pct, charging);
        IslandPhone();
    }

    /// <summary>
    /// The phone's wallpaper (or the picture chosen in Nyx). Untrusted bytes, even from a
    /// paired phone: size-capped, decoded small, and any decoder failure just keeps the dots.
    /// </summary>
    void ShowWallpaper(string jpgBase64, string color)
    {
        try
        {
            if (InputCheck.IsHexColour(color))
                PhoneDots.DotBrush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }
        catch { }

        if (jpgBase64.Length == 0) { PhoneWall.Source = null; return; }
        if (jpgBase64.Length > 2_000_000) return;
        try
        {
            var bytes = Convert.FromBase64String(jpgBase64);
            if (SetWallImage(bytes))
                try { System.IO.File.WriteAllBytes(WallCache, bytes); } catch { }
        }
        catch
        {
            PhoneWall.Source = null;
        }
    }

    static readonly string WallCache = System.IO.Path.Combine(Diag.Folder, "wallpaper.jpg");

    /// <summary>The last wallpaper the phone sent, so the card looks right before it connects.</summary>
    void LoadCachedWallpaper()
    {
        try
        {
            if (System.IO.File.Exists(WallCache) && new System.IO.FileInfo(WallCache).Length < 1_500_000)
                SetWallImage(System.IO.File.ReadAllBytes(WallCache));
        }
        catch { }
    }

    bool SetWallImage(byte[] bytes)
    {
        try
        {
            var img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.StreamSource = new System.IO.MemoryStream(bytes);
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.DecodePixelHeight = 300;
            img.EndInit();
            img.Freeze();
            PhoneWall.Source = img;
            if (Theme.Motion)
                PhoneWall.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(400)) { EasingFunction = Out });
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Says in words why the phone outline shows a colour instead of the wallpaper.</summary>
    void ShowWallHint(bool hasPicture, string why)
    {
        string text = hasPicture ? "" : why switch
        {
            "no_access" => "To show your wallpaper here: in Nyx on your phone, tap Show my wallpaper and switch on All files access.",
            "live" => "Your phone uses a live wallpaper, which Android can't share. In Nyx on your phone, tap Choose picture to show one here.",
            "" => "",
            _ => "Your phone wouldn't share its wallpaper. In Nyx on your phone, tap Choose picture to show one here.",
        };
        WallHint.Text = text;
        FitWallHint();
    }

    /// <summary>Only while linked: under "couldn't connect" it would read like part of the fix.</summary>
    void FitWallHint() => WallHint.Visibility = _androidState == "on" && WallHint.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>The Notifications page says plainly when the phone isn't allowed to share them.</summary>
    void ShowNotifAccess(bool on)
    {
        _notifAccessOff = !on;
        RefreshEmptyStates();
        NotifEmptyTitle.Text = on ? "Nothing here yet" : "Notification access is off on your phone";
        NotifEmptyBody.Text = on
            ? "Notifications show up here the moment they land on your phone. Dismiss one here and it clears on the phone too."
            : "Nyx on your phone isn't allowed to read notifications, so nothing can come through. On the phone: " +
              "Settings > Apps > Nyx > the ⋮ menu > Allow restricted settings. Then Settings > Notifications > Device & app notifications " +
              "(Notification access) > Nyx > on. Reconnect afterwards.";
        if (!on) StatusText.Text = "Notification access is off for Nyx on the phone, so notifications can't come through.";
    }

    bool _notifAccessOff;
    string _smsHelp = "";

    async void RefreshPhone_Click(object sender, RoutedEventArgs e)
    {
        if (!_client.IsConnected) return;
        await _client.SendAsync("get_status");
        await _client.SendAsync("get_contacts");
        if (WhatsAppEnabled) await _client.SendAsync("get_wa");
        await _client.SendAsync("get_notifs");
        await _client.SendAsync(new JsonObject { ["t"] = "get_calls", ["limit"] = 60 });
        await _client.SendAsync(new JsonObject { ["t"] = "get_sms", ["limit"] = 400 });
    }

    // ------------------------------------------------------ Wi-Fi pairing

    public sealed record NearbyPhone(string Id, string Name, System.Net.IPEndPoint At, DateTime Seen)
    {
        public override string ToString() => Name; // what a screen reader says
    }
    readonly ObservableCollection<NearbyPhone> _nearby = new();
    WifiPairing? _pairing;
    System.Windows.Threading.DispatcherTimer? _nearbySweep;

    /// <summary>An unpaired Nyx phone is on this Wi-Fi: offer to pair with it.</summary>
    void NoteNearby(string id, System.Net.IPEndPoint at, string name)
    {
        if (NearbyList.ItemsSource == null) NearbyList.ItemsSource = _nearby;
        var entry = new NearbyPhone(id, name.Length > 0 ? name : "Phone " + id[..Math.Min(4, id.Length)], at, DateTime.UtcNow);
        int i = _nearby.ToList().FindIndex(n => n.Id == id);
        bool news = name.Length > 0 && (i < 0 || _nearby[i].Name != entry.Name); // (its first call can come before it gives its name)
        if (i >= 0) _nearby[i] = entry; else if (_nearby.Count < 6) _nearby.Add(entry);
        if (news && !_client.IsConnected && _pairing == null)
            StatusText.Text = entry.Name + " is on this Wi-Fi. Press Pair to link them, no Bluetooth needed.";
        RefreshNearby();
        // phones that stop announcing themselves drop off the list
        _nearbySweep ??= new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(3), System.Windows.Threading.DispatcherPriority.Background,
            (_, _) =>
            {
                for (int k = _nearby.Count - 1; k >= 0; k--)
                    if (DateTime.UtcNow - _nearby[k].Seen > TimeSpan.FromSeconds(10)) _nearby.RemoveAt(k);
                RefreshNearby();
            }, Dispatcher);
    }

    void RefreshNearby()
    {
        NearbyPanel.Visibility = _nearby.Count > 0 && _pairing == null && !_client.IsConnected ? Visibility.Visible : Visibility.Collapsed;
        if (StartPanel != null) RefreshStart();
    }

    async void PairNearby_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not NearbyPhone phone || _pairing != null || _pairStarting) return;
        _pairStarting = true;
        _pairConfirmed = false;
        _pairHide?.Stop(); // the last try's message may still be up
        PairPanel.Visibility = Visibility.Visible;
        PairButtons.Visibility = Visibility.Collapsed;
        PairTitle.Text = "Asking " + phone.Name + "...";
        PairCode.Text = "";
        PairHint.Text = "Keep Nyx open on the phone, with Pair tapped there.";
        RefreshNearby();
        try
        {
            _pairing = await WifiPairing.StartAsync(phone.At, phone.Id);
            PairTitle.Text = "Pair with " + _pairing.PhoneName + "?";
            PairCode.Text = _pairing.Code[..3] + " " + _pairing.Code[3..];
            PairHint.Text = "Your phone shows a code too. If it's the same, press Codes match here and Allow on the phone.";
            System.Windows.Automation.AutomationProperties.SetName(PairHint, "Code " + string.Join(" ", _pairing.Code.ToCharArray()) + ". " + PairHint.Text); // the dots can't be read out
            PairButtons.Visibility = Visibility.Visible;
            _ = WatchRefusal(_pairing);
        }
        catch (Exception ex)
        {
            Diag.Log("pairing: " + ex.Message);
            EndPairing(ex is System.IO.InvalidDataException ? ex.Message : "Couldn't reach the phone: " + ErrorText.Plain(ex) + ".");
        }
        finally { _pairStarting = false; }
    }

    bool _pairStarting;
    System.Windows.Threading.DispatcherTimer? _pairHide;

    /// <summary>Deny on the phone takes the code away here at once, instead of leaving it up as if all were well.</summary>
    async Task WatchRefusal(WifiPairing p)
    {
        await p.RefusedAsync();
        if (_pairing == p && !_pairConfirmed) EndPairing("The phone didn't allow it, so nothing was paired.");
    }

    bool _pairConfirmed;

    async void PairConfirm_Click(object sender, RoutedEventArgs e)
    {
        var p = _pairing;
        if (p == null) return;
        _pairConfirmed = true;
        PairButtons.Visibility = Visibility.Collapsed;
        PairHint.ClearValue(System.Windows.Automation.AutomationProperties.NameProperty);
        PairHint.Text = "Now tap Allow on your phone.";
        bool ok;
        try { ok = await p.ConfirmAsync(); } catch { ok = false; }
        string name = p.PhoneName;
        p.Dispose();
        _pairing = null;
        if (!ok)
        {
            EndPairing("The phone didn't allow it, so nothing was paired.");
            return;
        }
        PairPanel.Visibility = Visibility.Collapsed;
        _nearby.Clear();
        RefreshNearby();
        RefreshPaired();
        _autoPaused = false;
        _lanBackoff.Clear(); // it said "not paired" a moment ago, perhaps: that's over
        StatusText.Text = "Paired with " + name + ". Linking over Wi-Fi...";
        ToastWindow.Show("Paired with " + name, "From now on they link by themselves on the same Wi-Fi.");
    }

    async void PairCancel_Click(object sender, RoutedEventArgs e)
    {
        var p = _pairing;
        _pairing = null;
        if (p != null) await p.CancelAsync();
        EndPairing("");
    }

    void EndPairing(string message)
    {
        _pairing?.Dispose();
        _pairing = null;
        _pairHide?.Stop();
        PairHint.ClearValue(System.Windows.Automation.AutomationProperties.NameProperty);
        if (message.Length > 0)
        {
            PairTitle.Text = message;
            PairCode.Text = "";
            PairHint.Text = "";
            PairButtons.Visibility = Visibility.Collapsed;
            _pairHide = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _pairHide.Tick += (_, _) => { _pairHide.Stop(); PairPanel.Visibility = Visibility.Collapsed; };
            _pairHide.Start();
        }
        else PairPanel.Visibility = Visibility.Collapsed;
        RefreshNearby();
    }

    // seen-but-failed phones are left alone for a while, so a forged beacon can't keep the laptop busy
    readonly Dictionary<string, DateTime> _lanBackoff = new();
    readonly SemaphoreSlim _inbox = new(300, 300);

    /// <summary>
    /// A phone announced itself on the local network. If it is one we paired with and we
    /// are not already linked (and the user did not press Disconnect), join it at once.
    /// </summary>
    async void OnPhoneSeen(string phoneId, System.Net.IPEndPoint at, string name)
    {
        if (PairStore.Find(phoneId) == null) { NoteNearby(phoneId, at, name); return; }
        if (_closing || _connecting || _autoPaused) return;
        // keyed by phone AND address: someone on the Wi-Fi repeating the phone's (public) id from
        // their own address can't make Nyx ignore the real phone
        string backoffKey = phoneId + "|" + at.Address;
        if (_lanBackoff.TryGetValue(backoffKey, out var until) && DateTime.UtcNow < until) return;
        if (_client.IsConnected && _client.Kind == "Wi-Fi") return;
        if (_client.IsConnected && _phoneId.Length > 0 && phoneId != _phoneId) return; // another paired phone doesn't take over this one's link
        if (_client.Kind == "USB" && LinkPrefer == "usb") return; // you chose the cable
        if (_client.IsConnected && (_sendingFiles || FileTransfer.Receiving)) return; // a file is on its way: move over once it's done
        var pair = PairStore.Find(phoneId);
        if (pair == null) return;
        // already on Bluetooth: move over to the faster Wi-Fi link
        _connecting = true;
        try
        {
            if (!_client.IsConnected) SetConn("busy", pair.Name, "Found your phone on Wi-Fi. Linking...");
            // the Bluetooth link (if any) stays up until the Wi-Fi link has proved itself
            bool wanted = !_userDisconnected;
            await _client.ConnectLanAsync(at, pair);
            CutFiles();
            if (_autoPaused || _closing || (wanted && _userDisconnected)) { _client.Close(); LinkGone(); SetConn("off", "No phone connected", "Disconnected."); return; } // you pressed Disconnect meanwhile
            _linkKind = "Wi-Fi";
            _userDisconnected = false;
            _lanBackoff.Remove(backoffKey);
            if (_unpairedOnPhone.Remove(pair.Id)) SetEmptyText();
            SetConn("on", pair.Name, "Connected over Wi-Fi, encrypted.");
        }
        catch (Exception ex)
        {
            // unpaired on the phone: trying every 15 s can't help, so try now and then (it may be paired again)
            _lanBackoff[backoffKey] = DateTime.UtcNow.AddSeconds(ex is NotPairedException ? 300 : 15);
            if (ex is NotPairedException && _unpairedOnPhone.Add(pair.Id)) SetEmptyText();
            _linkKind = _client.Kind;
            if (!_client.IsConnected)
                SetConn("off", "No phone connected", ex is NotPairedException ? ex.Message
                    : "Saw your phone on Wi-Fi but could not link: " + ErrorText.Plain(ex) + ". Nyx tries again by itself.");
        }
        finally
        {
            _connecting = false;
        }
    }

    /// <summary>The link ended, whoever ended it: nothing that needed it keeps running.</summary>
    void LinkGone()
    {
        CutFiles();
        NotListening(); // the phone forgets it, too
        _soundBack = false;
        _sound?.Stop();
        if (!_closing) RefreshLaptopSound();
        // (only what runs: what the phone was just asked for can still begin, if the link is back in a moment)
        if (_screen?.Running == true) _screen.Stop(); // touches would have no way back
        if (_cam?.Running == true) _cam.Stop();
        if (_mic?.Running == true) _mic.Stop();
        if (_mirror?.Running == true) _mirror.Stop();
        if (_audio?.Running == true) _audio.Stop();
        _mirrorAsked = DateTime.MinValue;
        RemoteGone();
        _ringing = false;
        if (_closing) return;
        FindPhoneText.Text = "Find phone";
        PhoneExtrasGone();
    }

    int _redial;

    /// <summary>
    /// Calls the phone at its last Wi-Fi address until a link is back: soon at first, then every
    /// ten seconds, then every half minute. A new link replaces one the phone still thinks is up.
    /// </summary>
    async void Redial()
    {
        int me = ++_redial;
        var started = DateTime.UtcNow;
        for (int n = 0; ; n++)
        {
            var gone = DateTime.UtcNow - started;
            await Task.Delay(n < 3 ? 2000 : gone < TimeSpan.FromMinutes(10) ? 10_000 : 30_000);
            if (me != _redial || _userDisconnected || _closing || _client.IsConnected) return;
            if (_connecting || _autoPaused) continue;
            var pair = PairStore.Find(_phoneId) ?? PairStore.Phones.FirstOrDefault();
            string ip = PhoneIpBox.Text.Trim();
            if (pair == null || !InputCheck.IsIPv4(ip)) return; // nowhere to call: the beacon brings it back
            _connecting = true;
            try
            {
                await _client.ConnectLanAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Parse(ip), 47823), pair);
                if (_autoPaused || _closing || _userDisconnected) { _client.Close(); LinkGone(); SetConn("off", "No phone connected", "Disconnected."); return; } // you pressed Disconnect meanwhile
                _linkKind = "Wi-Fi";
                SetConn("on", pair.Name, "Connected over Wi-Fi, encrypted.");
                Diag.Log("link: back over Wi-Fi by calling the phone, after " + (int)(DateTime.UtcNow - started).TotalSeconds + " s");
                return;
            }
            catch { } // not reachable yet
            finally { _connecting = false; }
        }
    }

    async void OnDisconnected()
    {
        Diag.Log("link: " + (_linkKind.Length > 0 ? _linkKind : "the") + " link ended, " + _client.LastEnd);
        LinkGone();
        if (_closing) return;
        if (!_userDisconnected) _away.PhoneLost();
        CloseCallWindow();
        SetCall("idle", "", "");
        if (_linkKind == "USB" && !_userDisconnected)
        {
            SetConn("off", "No phone connected", LinkPrefer == "usb"
                ? "The USB cable link dropped. Nyx relinks through the cable when it's plugged in, or over Wi-Fi."
                : "The USB cable link dropped. Nyx reconnects over Wi-Fi.");
            return;
        }
        if (_linkKind == "Wi-Fi" && !_userDisconnected)
        {
            SetConn("off", "No phone connected", "Your phone left Wi-Fi or went to sleep. Nyx reconnects the moment it is back.");
            // The phone only announces itself while it thinks it's unlinked, and asleep it can go on
            // thinking it's linked for a long time. So call it at its last address as well.
            Redial();
            return;
        }
        if (_userDisconnected || AutoReconnect.IsChecked != true)
        {
            _userDisconnected = true;
            SetConn("off", "No phone connected", "The link dropped. Connect again when the phone is nearby.");
            return;
        }

        while (!_userDisconnected && !_closing && !_client.IsConnected)
        {
            SetConn("busy", _device?.Name ?? "Phone", "Link dropped. Trying again in a few seconds.");
            await Task.Delay(5000);
            if (_userDisconnected || _closing || _client.IsConnected) break;
            if (AutoReconnect.IsChecked != true)
            {
                _userDisconnected = true;
                SetConn("off", "No phone connected", "Pick your phone below, then connect.");
                break;
            }
            if (await TryConnectAsync()) break;
        }
    }

    /// <summary>
    /// 1366x768 at 125% leaves about 1093x575 to work with: the window (and its minimum size) must
    /// fit what this screen really has, or its bottom sits under the taskbar for good.
    /// </summary>
    void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, Math.Max(640, area.Width - 16));
        MinHeight = Math.Min(MinHeight, Math.Max(480, area.Height - 16));
        Width = Math.Min(Width, area.Width - 16);
        Height = Math.Min(Height, area.Height - 16);
    }

    /// <summary>The install offer: only for a downloaded copy, and never over the update banner.</summary>
    void RefreshInstallOffer() =>
        InstallNotice.Visibility = Installer.ShouldOffer && !_installHidden && UpdateNotice.Visibility != Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;

    bool _installHidden;

    void InstallLater_Click(object sender, RoutedEventArgs e) { _installHidden = true; RefreshInstallOffer(); }

    void InstallNever_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Set("installDeclined", true);
        RefreshInstallOffer();
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        InstallBtn.IsEnabled = false;
        InstallSub.Text = "Installing…";
        // away from the window: before a new program starts, Windows checks all of it for viruses, and that can take a while
        string? problem = await Task.Run(Installer.Install);
        if (problem != null) { InstallSub.Text = problem; InstallBtn.IsEnabled = true; return; }
        InstallSub.Text = "Installed. Nyx restarts from the Start menu copy in a moment.";
        try { await Task.Run(Installer.SwitchToInstalled); }
        catch (Exception ex)
        {
            InstallSub.Text = "Installed, but Windows didn't start it (" + ErrorText.Plain(ex) + "). Open Nyx from the Start menu.";
            InstallBtn.IsEnabled = true;
            return;
        }
        QuitFromTray();
    }

    /// <summary>Shows the firewall fix only while Windows is actually keeping the phone out.</summary>
    async void CheckFirewall()
    {
        if (_demo) return;
        bool blocked = await Task.Run(() => Firewall.Blocked() == true); // reading the rules takes a moment
        if (_client.IsConnected) blocked = false; // linked anyway: don't nag
        bool was = FirewallPanel.Visibility == Visibility.Visible;
        FirewallPanel.Visibility = blocked ? Visibility.Visible : Visibility.Collapsed;
        if (blocked && !was) Diag.Log("firewall: Nyx can't hear the phone (blocked or not allowed on this network)");
    }

    async void FirewallBtn_Click(object sender, RoutedEventArgs e)
    {
        FirewallBtn.IsEnabled = false;
        string? problem = await Firewall.AllowAsync();
        FirewallBtn.IsEnabled = true;
        CheckFirewall();
        if (problem != null) StatusText.Text = problem;
        else if (!_client.IsConnected) StatusText.Text = "Nyx is allowed in now. Open Nyx on your phone, on this Wi-Fi: it shows up here.";
        Diag.Log("firewall: allow " + (problem ?? "done"));
    }

    /// <summary>Brings the window back if less than a strip of it is on any screen.</summary>
    void KeepOnScreen()
    {
        if (WindowState != WindowState.Normal) return; // maximised: Windows places it
        double l = SystemParameters.VirtualScreenLeft, t = SystemParameters.VirtualScreenTop;
        double r = l + SystemParameters.VirtualScreenWidth, b = t + SystemParameters.VirtualScreenHeight;
        bool visible = Left + Width - 120 > l && Left + 120 < r && Top >= t - 10 && Top + 40 < b;
        if (visible) return;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width - 16);
        Height = Math.Min(Height, area.Height - 16);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
        Diag.Log("window: was off screen, brought back");
    }

    // -------------------------------------------------------------- messages

    static string S(JsonObject o, string key) => o[key]?.ToString() ?? "";

    /// <summary>When the phone says it was; now, when what it says is no time at all.</summary>
    internal static DateTime TimeOf(JsonObject o)
    {
        try
        {
            long ms = o["time"]?.GetValue<long>() ?? 0;
            return ms > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : DateTime.Now;
        }
        catch
        {
            return DateTime.Now;
        }
    }

    static bool B(JsonObject o, string key)
    {
        try { return o[key]?.GetValue<bool>() ?? false; } catch { return false; }
    }

    /// <summary>The port in the phone's "ready" for a mirror, a microphone and so on.</summary>
    static int? PortIn(JsonObject o) => int.TryParse(S(o, "port"), out int port) ? port : null;

    async void OnMessage(JsonObject m)
    {
        if (OnPhoneExtraMessage(S(m, "t"), m)) return; // now playing, photos, remote
        switch (S(m, "t"))
        {
            case "hello":
                Diag.Log("hello over " + _client.Kind + ": android " + S(m, "android") + ", notifAccess " + (m["notifAccess"]?.ToString() ?? "?") +
                         ", wallAccess " + (m["wallAccess"]?.ToString() ?? "?") + ", app " + S(m, "app"));
                _phoneId = S(m, "phone");
                _phoneKnowsCalls = !Version.TryParse(S(m, "app"), out var its) || its >= new Version(1, 15);
                SetConn("on", S(m, "device"), _client.Kind switch
                {
                    "Wi-Fi" => "Connected over Wi-Fi, encrypted · Android " + S(m, "android"),
                    "USB" => "Connected over the USB cable, encrypted · Android " + S(m, "android"),
                    _ => "Connected over Bluetooth · Android " + S(m, "android")
                });
                string phoneIp = InputCheck.IsIPv4(_client.Address) ? _client.Address : InputCheck.IsIPv4(S(m, "ip")) ? S(m, "ip") : "";
                if (phoneIp.Length > 0) { PhoneIpBox.Text = phoneIp; AppPrefs.SetText("lastPhoneIp", phoneIp); } // Connect can call it there after a restart
                if (m["notifAccess"] != null) ShowNotifAccess(B(m, "notifAccess"));
                _phoneProto = m["proto"] is JsonNode pn && int.TryParse(pn.ToString(), out int pv) ? pv : 0;
                _phoneHasScreen = B(m, "screen");
                _phoneCanListen = B(m, "listen");
                _soundTold = ""; // it may have missed something meanwhile
                TellSound();
                _phoneHasCamera = B(m, "camera");
                _phoneHasMic = B(m, "mic");
                _phoneHasMirror = B(m, "mirror");
                _phoneHasAudio = B(m, "audio");
                PayFixBtn.Visibility = B(m, "controlAuto") ? Visibility.Collapsed : Visibility.Visible; // already done
                // your app choices go to the phone first, then ask for its app list
                _ = SyncNotifAppsAsync();
                _ = AskPhoneForCallViewAsync(); // (says it's off too, so the phone can offer to turn it on)
                if (CallSoundOn) { TakePhoneForCalls(); _callSound.Look(); } // it's near: try the hands-free link
                if (_phoneProto < PhoneProto)
                {
                    UpdateBanner.Visibility = Visibility.Visible;
                    ToastWindow.Show("Update Nyx on your phone",
                        "Your phone has an older Nyx, so notifications and Find phone won't work. On the phone, open Nyx and tap Update.", null, 12);
                }
                else UpdateBanner.Visibility = Visibility.Collapsed;

                // first Bluetooth link with this phone (or the phone lost its pairing):
                // hand it a fresh secret over the encrypted Bluetooth channel
                bool phoneKnowsUs = m["paired"] is JsonArray known && known.Any(n => n?.ToString() == PairStore.LaptopId);
                if (_client.Kind == "Bluetooth" && _phoneId.Length > 0 && (PairStore.Find(_phoneId) == null || !phoneKnowsUs))
                {
                    var pair = PairStore.Pair(_phoneId, S(m, "device"));
                    bool told = await _client.TrySendAsync(new JsonObject
                    {
                        ["t"] = "pair", ["laptop"] = PairStore.LaptopId,
                        ["name"] = Environment.MachineName, ["secret"] = pair.Secret
                    });
                    if (!told) PairStore.Forget(pair.Id); // it never heard: start over next time
                    RefreshPaired();
                }
                var (macs, bcasts) = LanDiscovery.WakeInfo();
                await _client.SendAsync(new JsonObject
                {
                    ["t"] = "laptop_info", ["laptop"] = PairStore.LaptopId, ["name"] = Environment.MachineName,
                    ["macs"] = new JsonArray(macs.Select(x => (JsonNode)x).ToArray()),
                    ["bcast"] = new JsonArray(bcasts.Select(x => (JsonNode)x).ToArray()),
                    ["control"] = AllowControlBox.IsChecked == true,
                    ["clip"] = ClipSyncBox.IsChecked == true
                });
                await _client.SendAsync("get_contacts");
                if (WhatsAppEnabled) await _client.SendAsync("get_wa");
                await _client.SendAsync("get_notifs"); // what's in the phone's shade right now
                await _client.SendAsync(new JsonObject { ["t"] = "get_calls", ["limit"] = 60 });
                await _client.SendAsync(new JsonObject { ["t"] = "get_sms", ["limit"] = 400 });
                SendQueuedFiles(); // files that waited for the phone
                await RequestPhoneExtras();
                break;

            case "open_url": // a link shared to Nyx on the phone
            {
                var host = LinkOpen.Open(S(m, "url"));
                if (host != null) ToastWindow.Show("Opened from your phone", host);
                break;
            }

            case "clip": // the phone copied text
                if (ClipSyncBox.IsChecked == true) _clip.FromPhone(S(m, "text"));
                break;

            case "paired":
                StatusText.Text = "Paired. From now on your phone links up by itself whenever both are on the same Wi-Fi.";
                ToastWindow.Show("Phone paired", "Nyx will now connect over Wi-Fi automatically.");
                break;

            case "pc":
                await OnPowerCommandAsync(S(m, "action"));
                break;
            case "link_prefer": // the phone's pill: Wi-Fi or the USB cable
                if (S(m, "kind") is "usb" or "wifi") await SwitchLink(S(m, "kind"), fromPhone: true);
                break;

            case "status":
                ShowStatus(m);
                break;

            case "control_auto_done":
                if (B(m, "ok")) { PayFixBtn.Visibility = Visibility.Collapsed; _controlReady = true; }
                break;

            case "calls":
                _calls.Clear();
                if (m["items"] is JsonArray calls)
                    foreach (var c in calls.OfType<JsonObject>())
                        _calls.Add((S(c, "number"), S(c, "name"), S(c, "kind"), TimeOf(c)));
                FilterContacts();
                break;

            case "wallpaper":
                Diag.Log("wallpaper: picture " + S(m, "jpg").Length + " chars, colour " + S(m, "color") + ", why '" + S(m, "why") + "'");
                ShowWallpaper(S(m, "jpg"), S(m, "color"));
                ShowWallHint(S(m, "jpg").Length > 0, S(m, "why"));
                break;

            case "get_power_log":
                var log = await Task.Run(() => PowerControl.ReadLog());
                await _client.SendAsync(new JsonObject { ["t"] = "power_log", ["items"] = log });
                break;

            case "contacts":
                _contactHelp = null;
                _contactsHere = true;
                _contacts.Clear();
                _names.Clear();
                if (m["items"] is JsonArray contacts)
                    foreach (var c in contacts.OfType<JsonObject>())
                    {
                        _contacts.Add(new ContactItem(S(c, "name"), S(c, "number")));
                        _names.TryAdd(KeyOf(S(c, "number")), S(c, "name")); // two people with one number: the first in the list
                    }
                FilterContacts();
                foreach (var conv in _convs) conv.Display = NameFor(conv.Address);
                break;

            case "sms_list":
                _smsHelp = "";
                // the phone sends newest first; threads read oldest first
                LoadTexts((m["items"] as JsonArray)?.OfType<JsonObject>().Reverse().Select(ToSms).ToList() ?? new());
                FilterContacts();
                break;

            case "sms":
                var sms = ToSms(m);
                var into = AddSms(sms, true);
                string sender = NameFor(sms.Address);
                // asked even when it won't pop up: then the notification about it shouldn't either
                bool again = _repeats.Again(sms, sender, DateTime.UtcNow);
                if (!(Watching(PageSms) && ReferenceEquals(ConvList.SelectedItem, into)))
                {
                    into.Unread++;
                    var who = PopSource.Text(sender);
                    // the phone's texting app switched off in Settings: its texts don't pop up either
                    bool off = NotifApps.Muted.Any(p => PopSource.IsTextApp(p));
                    if (!off && !again && !KeptQuiet(who, "Messages") && !HeldForFocus("Messages")) PopUp(who, sender, sms.Body, "Messages");
                }
                RefreshEmptyStates();
                break;

            case "wa_chat":
                if (WhatsAppEnabled) OnWhatsAppChat(m);
                break;

            case "wa_gone":
                var gone = _waConvs.FirstOrDefault(c => c.Key == S(m, "chat"));
                if (gone != null)
                {
                    gone.CanReply = false;
                    if (ReferenceEquals(ConvList.SelectedItem, gone)) RefreshThreadHeader(gone);
                }
                break;

            case "wa_sent":
                if (!B(m, "ok")) ToastWindow.Show("WhatsApp message not sent", S(m, "msg"));
                break;

            case "sms_sent":
                OnTextAnswer(S(m, "id"), S(m, "to"), B(m, "ok"));
                if (!B(m, "ok"))
                {
                    StatusText.Text = "The phone could not send your text to " + S(m, "to") + ". " + S(m, "msg");
                    ToastWindow.Show("Text not sent", "To " + NameFor(S(m, "to")) + ". " + S(m, "msg"));
                }
                break;

            case "notif":
                var item = new NotifItem
                {
                    // no real notification is longer than this, and laying out a huge one would freeze the window
                    Id = S(m, "id"), App = Short(S(m, "app"), 100), Pkg = S(m, "pkg"), Title = Short(S(m, "title"), 400), Text = Short(S(m, "text"), 4000), Full = Short(S(m, "full"), 20000), Time = TimeOf(m),
                    CanRead = B(m, "canRead"), Conversation = B(m, "conv"), AlertOnce = B(m, "once"), SilentThere = B(m, "silent")
                };
                if (NotifApps.IsMuted(item.Pkg)) break; // switched off in Settings (an older phone app may still send it)
                // "old": already in the phone's shade when the laptop connected. List it, but no pop-up
                AddNotification(item, B(m, "old"));
                break;

            case "notif_apps":
                if (m["items"] is JsonArray appItems) ShowNotifApps(appItems);
                break;

            case "notif_removed":
                RemoveNotif(S(m, "id"));
                RefreshEmptyStates();
                break;

            case "notif_today": // how many arrived on the phone today
                if (m["count"] is JsonNode tc && int.TryParse(tc.ToString(), out int todayCount))
                {
                    _phoneToday = Math.Clamp(todayCount, 0, 100000);
                    _phoneTodayDay = S(m, "day");
                    if (m["times"] is JsonArray ta)
                    {
                        // the phone's clock may be a little off from this one: line them up
                        var skew = long.TryParse(m["now"]?.ToString(), out long pnow)
                            ? DateTimeOffset.Now.ToUnixTimeMilliseconds() - pnow : 0;
                        if (Math.Abs(skew) > 3_600_000) skew = 0;
                        _phoneTimes = ta.Take(5000)
                            .Select(x => long.TryParse(x?.ToString(), out long ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms + skew).LocalDateTime : DateTime.MinValue)
                            .Where(t => t != DateTime.MinValue).ToList();
                    }
                    RefreshToday();
                }
                break;

            case "notif_sync":
            {
                // the phone's whole shade: anything else from the phone left it while we were away
                if (m["ids"] is not JsonArray ids) break;
                var inShade = ids.Select(x => x?.ToString() ?? "").ToHashSet();
                for (int i = _notifs.Count - 1; i >= 0; i--)
                    if (!_notifs[i].Id.StartsWith("ios:") && !inShade.Contains(_notifs[i].Id)) _notifs.RemoveAt(i);
                RefreshEmptyStates();
                RefreshToday();
                break;
            }

            case "call_sound":
                OnPhoneCallView(m);
                break;

            case "call_sound_on":
                CallSoundFromPhone();
                break;

            case "call_wire_ready" or "call_wire_note" or "call_wire_end":
                _callSound.Wire!.Said(S(m, "t"), m);
                break;

            case "call":
                SetCall(S(m, "state"), S(m, "number"), S(m, "name"));
                break;

            case "file_start":
            case "file_part":
            case "file_end":
            case "file_cancel":
            {
                // (a picture you clicked on the Photos page says there how it's going)
                if (S(m, "t") == "file_start" && S(m, "req").Length == 0) StatusText.Text = "Receiving " + FileTransfer.SafeName(S(m, "name")) + " from your phone…";
                var (reply, got) = FileTransfer.OnMessage(m);
                if (reply != null) await _client.SendAsync(reply);
                if (got != null) OnFileReceived(got);
                // big files: show how far it's got, a few times a second at most
                if (S(m, "t") == "file_part" && FileTransfer.Progress(S(m, "id")) is { } p && p.Size > 4_000_000
                    && DateTime.UtcNow - _recvShown > TimeSpan.FromMilliseconds(400) && StatusText.Text.StartsWith("Receiving " + p.Name))
                {
                    _recvShown = DateTime.UtcNow;
                    StatusText.Text = FileTransfer.ReceivingLine(p.Name, p.Got, p.Size);
                }
                break;
            }

            case "file_done":
            {
                string name = _unconfirmed.Remove(S(m, "id"), out var sentPath) ? System.IO.Path.GetFileName(sentPath) : "Your file";
                if (!B(m, "ok")) StatusText.Text = "Couldn't send " + name + ".";
                ToastWindow.Show(B(m, "ok") ? "Sent " + name : "Couldn't send " + name, S(m, "msg"));
                break;
            }

            case "ring_done":
                _ringing = false;
                FindPhoneText.Text = "Find phone";
                break;

            // ---- phone audio on the laptop
            case "audio_request": // the phone's Play phone audio on laptop button
                if ((_audio?.Running == true ? "Your phone's sound is on the laptop already." : await OfferAudio()) is { } no) await _client.TrySendAsync(new JsonObject { ["t"] = "audio_error", ["msg"] = no });
                break;
            case "audio_ready":
                if (PortIn(m) is int aport) _ = StartAudio(aport);
                break;
            case "audio_stop":
                _audio?.Stop();
                RefreshAudio();
                break;
            case "audio_note": // something playing on the phone won't let Android share its sound
                bool blocked = B(m, "blocked");
                const string blockedText = "Android can't pass this app's sound along over Wi-Fi (Spotify plays its sound in a way only the phone hears), so it stays on the phone. For Spotify here, pick this laptop in Spotify's Connect to a device, or use Mirror over USB with sound.";
                _mirrorWin?.Hint(blocked ? blockedText : null);
                if (_audio?.Running == true) AudioShareState.Text = blocked ? blockedText : "Playing your phone's sound here.";
                break;

            // ---- mirroring over Wi-Fi
            case "mirror_request": // the phone's Show screen on laptop button
                if (_mirror?.Running == true) break;
                if (await TryScrcpyWifi()) await _client.TrySendAsync(new JsonObject { ["t"] = "mirror_stop" }); // no question will come: the phone needn't wait for one
                else await OfferMirror();
                break;
            case "mirror_control_on":
                // switched on mid-mirror (from the phone's prompt): clicks work now
                if (_mirrorWin != null)
                {
                    _mirrorWin.ControlOn();
                    MirrorStatus.Text = "Mirroring. Click to tap, drag to swipe, wheel to scroll, right-click for Back.";
                }
                break;

            case "mirror_no_control":
                // a click didn't reach the phone: say why, in the mirror window itself
                _mirrorWin?.Hint(B(m, "canFix")
                    ? "That click didn't reach the phone: its control switch was off. Nyx switched it on again; click once more."
                    : "Clicks can't reach the phone yet. " + MirrorWindow.NoControl);
                break;

            case "mirror_ready":
                _mirrorAsked = DateTime.MinValue;
                if (_mirror != null) _mirror.Codec = m["codec"]?.ToString() == "h264" ? "h264" : "jpeg";
                if (PortIn(m) is int rport) _ = StartMirror(rport, B(m, "control"));
                break;
            case "ask_blocked": // the phone's notifications are off, so its question can't be seen there
                const string openIt = "Nyx's notifications are off on the phone, so it can't ask you there. Open Nyx on the phone and try again, or turn its notifications on.";
                SayFor(S(m, "what"), openIt);
                if (S(m, "what") == "mirror") _mirrorAsked = DateTime.MinValue; // it isn't asking
                ToastWindow.Show("Open Nyx on your phone", openIt);
                break;
            case "ask_locked": // the phone is locked or dark: its question waits behind the lock screen
                SayFor(S(m, "what"), "Your phone is locked. Unlock it, then tap Nyx's notification there (it waits for a minute).");
                break;

            case "mirror_stop":
                _mirrorAsked = DateTime.MinValue; // answered (or given up): a new request may go out
                bool showed = _mirrorWin != null;
                _mirror?.Stop();
                _mirrorWin?.Close();
                if (_mirror?.Problem != null) break; // already said why
                MirrorStatus.Text = S(m, "why") switch
                {
                    "locked" => "Mirroring stopped because the phone's screen went off or it locked. Unlock it, then press Mirror over Wi-Fi again.",
                    "no" => "The phone said no. Press Mirror over Wi-Fi to ask again.",
                    "failed" => "The phone couldn't start sharing its screen. Press Mirror over Wi-Fi again; if it keeps happening, close and reopen Nyx on the phone.",
                    "expired" => "That request ran out of time on the phone. Press Mirror over Wi-Fi again and tap Start on the phone.",
                    _ => "Mirroring stopped.",
                };
                if (showed && S(m, "why") == "locked") ToastWindow.Show("Mirroring stopped", "The phone's screen went off or it locked.");
                break;

            // ---- microphone
            case "mic_request": // the phone's Use as microphone button
                if (_mic?.Running != true) await OfferMic();
                break;
            case "mic_ready":
                if (PortIn(m) is int mport) _ = StartMic(mport);
                break;
            case "mic_stop":
                _mic?.Stop();
                RefreshMic();
                break;

            // ---- webcam
            case "cam_request": // the phone's Use as webcam button
                if (_cam?.Running != true) await OfferWebcam();
                break;
            case "cam_ready":
                if (PortIn(m) is int cport) _ = StartWebcam(cport);
                break;
            case "cam_stop":
                _cam?.Stop();
                RefreshWebcam();
                switch (S(m, "why"))
                {
                    case "busy": WebcamState.Text = "Another app on the phone took the camera (a call?). Start the webcam again when it's free."; break;
                    case "locked": WebcamState.Text = "The webcam stopped because the phone locked. Start it again with the phone unlocked."; break;
                    case "denied": WebcamState.Text = "The phone said no to the camera. To use it: on the phone, Settings > Apps > Nyx > Permissions > Camera > Allow, then start again."; break;
                    case "none": WebcamState.Text = "The phone has no camera Nyx can use."; break;
                }
                break;

            // ---- second screen
            case "screen_request": // the phone asked (its Second screen button)
                await OfferSecondScreen(); // (it isn't showing one, whatever this side still thinks)
                break;
            case "screen_ready":
                if (PortIn(m) is int sport) _ = StartSecondScreen(sport, S(m, "video") == "h264");
                break;
            case "screen_audio": // the phone wants this laptop's sound too
                if (PortIn(m) is int lport) _ = StartScreenSound(lport, S(m, "key"), B(m, "listen"));
                break;
            case "screen_audio_stop":
                _soundBack = false; // turned off there during a call: off afterwards, too
                NotListening();
                _sound?.Stop();
                RefreshLaptopSound();
                break;
            case "listen": // the phone becomes this laptop's speaker while its sound is there already, or no longer is
                OnListen(B(m, "on"));
                break;
            case "screen_sound_set": // chosen on the phone: with the window, all there, all here, or one program
                OnSoundChoice(m);
                break;
            case "screen_touch":
                _screen?.Touch(S(m, "a"), D(m, "x"), D(m, "y"), D(m, "d"));
                break;
            case "screen_windows": // the phone's Windows button: what can be brought over
                if (_screen?.Running == true && _screenTarget != null)
                {
                    var wins = SecondScreen.ListWindows(_screenTarget.Bounds);
                    _offeredWindows = wins.Select(w => w.Id).ToHashSet();
                    await _client.SendAsync(new JsonObject
                    {
                        ["t"] = "screen_windows",
                        ["items"] = new JsonArray(wins.Select(w => (JsonNode)new JsonObject
                            { ["id"] = w.Id, ["title"] = w.Title, ["here"] = w.OnPhone, ["icon"] = w.Exe.Length > 0 ? LaptopApps.IconForExe(w.Exe) : "" }).ToArray())
                    });
                }
                break;
            case "screen_apps": // the phone's Apps: what can be opened straight onto it
                if (_screen?.Running == true && ShotsTrusted)
                {
                    var apps = await Task.Run(LaptopApps.List);
                    await _client.SendAsync(new JsonObject
                    {
                        ["t"] = "screen_apps",
                        ["items"] = new JsonArray(apps.Select(a => (JsonNode)new JsonObject { ["id"] = a.Id, ["name"] = a.Name, ["icon"] = a.Icon }).ToArray())
                    });
                }
                break;
            case "screen_launch":
                // only an app from the list Nyx made: the phone can't name anything else to run
                if (_screen?.Running == true && ShotsTrusted && m["id"] is JsonNode aid && int.TryParse(aid.ToString(), out int appId) && LaptopApps.Find(appId) is { } app)
                {
                    _screen.Expect(TimeSpan.FromSeconds(15)); // its window comes over when it opens
                    bool opened = await Task.Run(() => LaptopApps.Launch(app));
                    await _client.TrySendAsync(new JsonObject { ["t"] = "screen_launched", ["id"] = appId, ["ok"] = opened, ["name"] = app.Name });
                }
                break;
            case "screen_move":
                // only a window from the list just sent: the phone can't name any other handle
                if (_screen is { Running: true } moving && m["id"] is JsonNode wid &&
                    long.TryParse(wid.ToString(), out long hwnd) && _offeredWindows.Contains(hwnd))
                {
                    bool back = B(m, "back");
                    bool went = await Task.Run(() => moving.Carry(hwnd, toPhone: !back));
                    await _client.TrySendAsync(new JsonObject { ["t"] = "screen_moved", ["ok"] = went, ["back"] = back });
                }
                break;
            case "screen_stop":
                if (_screen?.Running == true) _screen.Stop();
                TakeScreenBack();
                RefreshSecondScreen();
                break;

            case "error":
                Diag.Log("phone error: " + S(m, "code") + " " + S(m, "what") + " " + S(m, "msg"));
                if (S(m, "what") == "send_sms") // none of them went
                    foreach (var waiting in _sending.ToList()) OnTextAnswer(waiting.SendId, "", false);
                if (S(m, "code") == "permission") // the answer to something you just pressed (Call, Hang up, Send) is always shown
                    ShowPermissionHelp(S(m, "what"), B(m, "restricted"), S(m, "what") == "send_sms" || (S(m, "what") == "calls" && (_dial != null || _callState != "idle")));
                else ToastWindow.Show("Your phone reported a problem", S(m, "msg"));
                if (_dial is { Sent: true } && S(m, "what") is "calls" or "") DialFailed(); // it couldn't place the call
                break;
        }
    }

    /// <summary>Says it on the card of what you were starting.</summary>
    void SayFor(string what, string text)
    {
        var card = what switch { "mirror" => MirrorStatus, "mic" => MicState, "camera" => WebcamState, "audio" => AudioShareState, "screen" => SecondScreenState, _ => null };
        if (card != null) card.Text = text;
    }

    /// <summary>
    /// The phone asked to lock, sleep, restart or shut down this laptop. Only a paired phone
    /// may: on Wi-Fi the handshake proved it, on Bluetooth its id must be in the pair list.
    /// </summary>
    async Task OnPowerCommandAsync(string action)
    {
        async Task Reply(bool ok, string msg) =>
            await _client.SendAsync(new JsonObject { ["t"] = "pc_result", ["action"] = action, ["ok"] = ok, ["msg"] = msg });

        bool trusted = _client.IsVerified || (_client.Kind == "Bluetooth" && PairStore.Find(_phoneId) != null);
        if (!trusted) { await Reply(false, "This phone is not paired with the laptop."); return; }
        if (AllowControlBox.IsChecked != true) { await Reply(false, "Phone control is turned off in Nyx settings on the laptop."); return; }

        string? msg = await Task.Run(() => PowerControl.Run(action)); // Windows can take seconds over it
        if (msg == null) { await Reply(false, "Unknown action."); return; }
        await Reply(true, msg);

        if (action is "restart" or "shutdown")
        {
            string what = action == "restart" ? "Restarting" : "Shutting down";
            ToastWindow.Show($"{what} in {PowerControl.GraceSeconds} seconds",
                "Your phone asked for this. Click here to cancel.",
                () => { PowerControl.Run("cancel"); ToastWindow.Show("Cancelled", "The laptop stays on.", always: true); },
                PowerControl.GraceSeconds, always: true, keep: true); // even over a game: you must be able to cancel
        }
    }

    // ------------------------------------------------------------- settings

    /// <summary>Shows whether the phone's Wake can reach this laptop while it sleeps, with the fix if not.</summary>
    async Task RefreshWakeSetup()
    {
        var adapter = WakeSetup.WifiAdapter();
        if (adapter == null) { WakeState.Text = "No Wi-Fi card found, so the phone can't wake this laptop over Wi-Fi."; WakeSetupBtn.Visibility = Visibility.Collapsed; return; }
        var on = await WakeSetup.IsOnAsync(adapter);
        WakeState.Text = on switch
        {
            true => "On: the phone's Wake reaches this laptop's Wi-Fi while it sleeps. (On battery, Windows may switch the Wi-Fi off during long sleeps; plugged in, it stays reachable.)",
            false => "Off: Windows ignores the phone's Wake while this laptop sleeps. Turn it on below (Windows asks for permission).",
            _ => "Windows didn't say whether the Wi-Fi can wake this laptop."
        };
        WakeSetupBtn.Visibility = on == false ? Visibility.Visible : Visibility.Collapsed;
    }

    async void WakeSetup_Click(object sender, RoutedEventArgs e)
    {
        var adapter = WakeSetup.WifiAdapter();
        if (adapter == null) return;
        WakeSetupBtn.IsEnabled = false;
        WakeState.Text = "Approve Windows' question. The Wi-Fi drops for a few seconds while the card restarts…";
        var problem = await WakeSetup.TurnOnAsync(adapter);
        if (problem != null && await WakeSetup.IsOnAsync(adapter) == true) problem = null; // the part that matters worked
        Diag.Log("wake setup: " + (problem ?? "turned on"));
        WakeSetupBtn.IsEnabled = true;
        if (problem != null) { WakeState.Text = problem; return; }
        await Task.Delay(3000);
        await RefreshWakeSetup();
    }

    public sealed record PairedRow(PairedPhone Phone, string Name, string Now)
    {
        public override string ToString() => Now.Length > 0 ? Name + ", " + Now : Name; // never the pairing secret
    }

    void RefreshPaired()
    {
        var phones = PairStore.Phones;
        // two can share a name (the app installed again pairs anew): say which one is here now
        PairedList.ItemsSource = phones.Select(p => new PairedRow(p, p.Name, _client.IsConnected && p.Id == _phoneId ? "Linked now" : "")).ToList();
        PairedEmpty.Visibility = phones.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void ForgetPhone_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PairedRow { Phone: var p }) return;
        PairStore.Forget(p.Id);
        if (_phoneId == p.Id && _client.IsConnected) // whatever it's linked over, cable and Bluetooth included
        {
            _userDisconnected = true;
            _autoPaused = true;
            _away.Cancel();
            _client.Close();
            LinkGone();
            SetConn("off", "No phone connected", "That phone is forgotten. Pair it again to link.");
            CloseCallWindow();
            SetCall("idle", "", "");
        }
        _unpairedOnPhone.Remove(p.Id);
        SetEmptyText();
        RefreshPaired();
    }

    void AllowControl_Click(object sender, RoutedEventArgs e)
    {
        AllowControlChanged();
        AppPrefs.Set("allowControl", AllowControlBox.IsChecked == true);
    }

    void TodayWholeDay_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Set("todayWholeDay", TodayWholeDayBox.IsChecked == true);
        RefreshToday();
    }

    void PopupsInGames_Click(object sender, RoutedEventArgs e) =>
        AppPrefs.Set("popupsInGames", PopupsInGamesBox.IsChecked == true);

    void ClipSync_Click(object sender, RoutedEventArgs e)
    {
        bool on = ClipSyncBox.IsChecked == true;
        AppPrefs.Set("clipSync", on);
        _ = _client.SendAsync(new JsonObject { ["t"] = "clip_on", ["on"] = on });
    }

    /// <summary>
    /// Automatic phone -> laptop clipboard: one adb grant (READ_LOGS) over USB, then Nyx on the
    /// phone restarts so the grant takes effect. Nothing changes until you press this.
    /// </summary>
    async void ClipAuto_Click(object sender, RoutedEventArgs e)
    {
        void Say(string s) { ClipAutoStatus.Text = s; ClipAutoStatus.Visibility = Visibility.Visible; }
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (adb == null) { Say("This needs adb, which comes with scrcpy: download scrcpy first (Screen mirror page)."); return; }
        const string pkg = "com.amak.phonebridge";
        Say("Allowing it over USB…");
        ClipAutoBtn.IsEnabled = false;
        try
        {
            var r = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(10), "-d", "shell", "pm", "grant", pkg, "android.permission.READ_LOGS");
            bool ok = r.Started && r.Exited && r.Code == 0 && r.Output.Trim().Length == 0;
            Diag.Log("clipauto: " + (ok ? "granted" : "failed: " + r.Output.Trim()));
            if (!ok)
            {
                Say(r.Output.Contains("no devices", StringComparison.OrdinalIgnoreCase) || r.Output.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                    ? "Plug the phone in by USB with USB debugging on (and tap Allow on the phone), then press this again."
                    : r.Output.Contains("Unknown permission", StringComparison.OrdinalIgnoreCase) || r.Output.Contains("not a changeable", StringComparison.OrdinalIgnoreCase)
                    ? "Update Nyx on the phone first, then press this again."
                    : Mirror.Explain(r.Output));
                return;
            }
            // the grant only counts for a fresh start of the app: restart Nyx on the phone and open it
            await Mirror.RunAsync(adb, TimeSpan.FromSeconds(10), "-d", "shell", "am", "force-stop", pkg);
            await Mirror.RunAsync(adb, TimeSpan.FromSeconds(10), "-d", "shell", "am", "start", "-n", pkg + "/.MainActivity");
            Say("Done. On the phone, Nyx opened: tap Settings, then Auto clipboard, allow Display over other apps, then tap it again. If Android asks to allow access to device logs, tap Allow.");
        }
        finally { ClipAutoBtn.IsEnabled = true; }
    }

    void AwayLock_Click(object sender, RoutedEventArgs e)
    {
        _away.Enabled = AwayLockBox.IsChecked == true;
        AppPrefs.Set("awayLock", _away.Enabled);
        if (!_away.Enabled) _away.Cancel();
    }

    void SendTo_Click(object sender, RoutedEventArgs e)
    {
        bool on = SendToBox.IsChecked == true;
        AppPrefs.Set("sendTo", on);
        if (!on) SendToMenu.Remove();
        else if (!SendToMenu.Add()) { SendToBox.IsChecked = false; AppPrefs.Set("sendTo", false); }
    }

    /// <summary>Sets up the "open on phone" extension and shows how to add it to the browser.</summary>
    void BrowserExt_Click(object sender, RoutedEventArgs e)
    {
        if (!NativeHost.Register())
        {
            BrowserExtStatus.Text = "Couldn't set it up. Try again, or restart Nyx first.";
            BrowserExtStatus.Visibility = Visibility.Visible;
            return;
        }
        AppPrefs.Set("browserExt", true);
        try { Process.Start(new ProcessStartInfo(Sys.Explorer) { ArgumentList = { NativeHost.ExtensionDir } }); } catch { }
        BrowserExtStatus.Text = "The extension's folder just opened. In Chrome or Vivaldi, go to chrome://extensions " +
            "(Vivaldi: vivaldi://extensions), switch on Developer mode, click Load unpacked and pick that folder. " +
            "Then right-click any link: Open link on phone (Nyx).";
        BrowserExtStatus.Visibility = Visibility.Visible;
    }

    void StreamHide_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("streamHide", StreamHideBox.IsChecked == true);
    void StreamHideAlways_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("streamHideAlways", StreamHideAlwaysBox.IsChecked == true);

    void StartWithWindows_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.StartWithWindows = StartWithWindowsBox.IsChecked == true;
        AppPrefs.Set("startChosen", true); // your choice stands: installing again won't switch it back on
    }

    readonly HashSet<string> _permissionToasted = new();
    string? _contactHelp;

    /// <summary>
    /// The phone is connected but one feature isn't allowed yet. Say exactly what to tap, on
    /// the page that feature lives on (and once as a notice), not as an error on the phone card.
    /// </summary>
    void ShowPermissionHelp(string what, bool restricted, bool pressed)
    {
        string feature = what switch { "sms" or "send_sms" => "texts", "contacts" => "contacts", _ => "calls" };
        string steps = restricted
            ? "On your phone: Settings > Apps > Nyx > ⋮ (top right) > Allow restricted settings. Then in Nyx, open Settings > What Nyx may use and tap Allow. " +
              "Android asks for this extra step for any app installed outside an app store."
            : "On your phone: in Nyx, open Settings > What Nyx may use and tap Allow. Or Android's Settings > Apps > Nyx > Permissions.";
        string text = "Nyx on your phone isn't allowed to read your " + feature + " yet. " + steps;
        switch (feature)
        {
            case "texts":
                _smsHelp = text;
                RefreshEmptyStates();
                break;
            case "contacts":
                _contactHelp = text;
                RefreshEmptyStates();
                break;
        }
        if ((pressed || Quiet.PopUpsAllowed()) && (_permissionToasted.Add(feature) || pressed)) // (once: not used up during a game)
            ToastWindow.Show("Allow " + feature + " on your phone", steps, null, 12, always: pressed);
    }

    /// <summary>A new row slides down into the list instead of popping in.</summary>
    void AnimateIn(ItemsControl list, object item)
    {
        if (!Theme.Motion) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (list.ItemContainerGenerator.ContainerFromItem(item) is UIElement row) Rise(row, 0, -14);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ---------------------------------------------------------- notifications

    bool RemoveNotif(string id)
    {
        bool any = false;
        for (int i = _notifs.Count - 1; i >= 0; i--)
            if (_notifs[i].Id == id) { _notifs.RemoveAt(i); any = true; }
        return any;
    }

    // ------------------------------------------------- notifications from apps (on / off)

    readonly System.Collections.ObjectModel.ObservableCollection<NotifAppRow> _appRows = new();
    System.ComponentModel.ICollectionView? _appView;

    void SetupNotifApps()
    {
        NotifAppList.ItemsSource = _appRows;
        _appView = System.Windows.Data.CollectionViewSource.GetDefaultView(_appRows);
        _appView.Filter = o => o is NotifAppRow r &&
            (NotifAppSearch.Text.Trim().Length == 0 || r.Name.Contains(NotifAppSearch.Text.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The phone's apps arrived: one switch each, off for the ones you muted.</summary>
    void ShowNotifApps(JsonArray items)
    {
        _appRows.Clear();
        foreach (var o in items.OfType<JsonObject>().Take(2000))
        {
            string pkg = S(o, "pkg"), name = S(o, "name");
            if (!NotifApps.Valid(pkg)) continue;
            var row = new NotifAppRow { Pkg = pkg, Name = name.Length > 0 ? name : pkg };
            SetLevel(row);
            _appRows.Add(row);
        }
        _notifAppsAt = DateTime.UtcNow;
        RefreshNotifAppsText();
    }

    void RefreshNotifAppsText()
    {
        NotifAppsEmpty.Visibility = _appRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        int off = _appRows.Count(r => r.IsOff), quiet = _appRows.Count(r => r.IsQuiet);
        var set = new[] { quiet > 0 ? quiet + " quiet" : "", off > 0 ? off + " off" : "" }.Where(x => x.Length > 0).ToList();
        NotifAppsSub.Text = "Pop up: on your screen. Quiet: no pop-up, but in Notifications as usual. Off: it stays on your phone and isn't counted in Today." +
                            (set.Count > 0 ? " Now " + string.Join(", ", set) + "." : "") +
                            (_notifAppsAt != default ? $" Updated {_notifAppsAt.ToLocalTime():d MMM, HH:mm}." : "");
    }

    async Task SyncNotifAppsAsync()
    {
        await SendNotifMuteAsync();
        await AskNotifAppsAsync();
    }

    DateTime _notifAppsAsked, _notifAppsAt; // UTC

    Task AskNotifAppsAsync()
    {
        _notifAppsAsked = DateTime.UtcNow;
        return _client.TrySendAsync(new JsonObject { ["t"] = "get_notif_apps" });
    }

    /// <summary>Connecting loads the list; a link that stays up gets a new one once a day.</summary>
    void RefreshNotifAppsDaily()
    {
        if (_client.IsConnected && DateTime.UtcNow - _notifAppsAsked >= TimeSpan.FromDays(1)) _ = AskNotifAppsAsync();
    }

    async void NotifAppsRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (!_client.IsConnected) { ToastWindow.Show("No phone connected", "Connect your phone to refresh its apps."); return; }
        NotifAppsRefreshBtn.IsEnabled = false;
        var asked = DateTime.UtcNow;
        await AskNotifAppsAsync();
        for (int i = 0; i < 50 && _notifAppsAt < asked; i++) await Task.Delay(100); // a moment for the phone to answer
        NotifAppsRefreshBtn.IsEnabled = true;
        if (_notifAppsAt < asked) ToastWindow.Show("Couldn't refresh", "Your phone didn't answer. Try again in a moment.");
    }

    Task SendNotifMuteAsync() =>
        _client.TrySendAsync(new JsonObject { ["t"] = "notif_mute", ["pkgs"] = new JsonArray(NotifApps.Muted.Select(p => (JsonNode)p!).ToArray()) });

    static NotifLevel LevelOf(object sender) =>
        ((sender as FrameworkElement)?.Tag as string) switch { "1" => NotifLevel.Quiet, "2" => NotifLevel.Off, _ => NotifLevel.PopUp };

    /// <summary>Chosen by mouse, keyboard or a screen reader (a row coming into view, or following the list, changes nothing).</summary>
    async void NotifLevel_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NotifAppRow row } && row.Level != LevelOf(sender)) await SetLevels(new() { row }, LevelOf(sender));
    }

    async void NotifAppsAll_Click(object sender, RoutedEventArgs e) =>
        await SetLevels(_appView?.Cast<NotifAppRow>().ToList() ?? new(), LevelOf(sender)); // only the ones the search shows

    /// <summary>Pop up, quiet or off, for one app or all the shown ones. Saved once, not once per app.</summary>
    async Task SetLevels(List<NotifAppRow> rows, NotifLevel level)
    {
        var pkgs = rows.Select(r => r.Pkg).ToHashSet();
        NotifApps.Set(pkgs, level != NotifLevel.Off);
        foreach (var r in rows)
        {
            var app = PopSource.ForApp(r.Pkg, r.Name);
            if (level == NotifLevel.Quiet) _quietList.SetApp(app, null); else _quietList.Remove(app.AppKey);
        }
        if (level == NotifLevel.Off) DropNotifsFrom(pkgs);
        QuietChanged();
        await SendNotifMuteAsync();
    }

    void NotifAppSearch_TextChanged(object sender, TextChangedEventArgs e) => _appView?.Refresh();

    /// <summary>Takes switched-off apps' notifications out of the lists right away.</summary>
    void DropNotifsFrom(HashSet<string> pkgs)
    {
        for (int i = _notifs.Count - 1; i >= 0; i--)
            if (pkgs.Contains(_notifs[i].Pkg)) _notifs.RemoveAt(i);
        RefreshEmptyStates();
        RefreshToday();
    }

    void SettingsTab_Checked(object sender, RoutedEventArgs e) => SettingsScroll?.ScrollToTop();

    async void ChooseNotifApps_Click(object sender, RoutedEventArgs e)
    {
        NavList.SelectedIndex = PageSetup;
        TabNotifs.IsChecked = true;
        await Dispatcher.InvokeAsync(() => NotifAppsCard.BringIntoView(new Rect(0, 0, 1, 1)), System.Windows.Threading.DispatcherPriority.Loaded); // its title at the top
        if (_client.IsConnected) await AskNotifAppsAsync(); // fresh list
    }

    async void ClearNotifs_Click(object sender, RoutedEventArgs e)
    {
        _nav[PageNotifications].Count = 0;
        await ClearNotifs(_notifs.ToList());
    }

    /// <summary>The list mirrors the phone's shade, so clearing here clears them on the phone too.</summary>
    async Task ClearNotifs(List<NotifItem> items)
    {
        foreach (var n in items) _notifs.Remove(n);
        RefreshEmptyStates();
        foreach (var n in items)
        {
            if (n.Id.StartsWith("ios:")) await _iphone.DismissAsync(n.Id);
            else await _client.SendAsync(new JsonObject { ["t"] = "dismiss_notif", ["id"] = n.Id });
        }
    }

    /// <summary>Overview's Clear all: everything that list is for. Texts have their own tile.</summary>
    async void ClearUnread_Click(object sender, RoutedEventArgs e) =>
        await ClearNotifs(_notifs.Where(n => !MessageRow.IsText(n)).ToList());

    async void ClearOne_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // don't open it as well
        if ((sender as FrameworkElement)?.DataContext is MessageRow { Notif: { } n }) await ClearNotifs(new() { n });
    }

    // ---- reading a whole one

    void NotifMore_Click(object sender, RoutedEventArgs e) => ToggleNotif(sender);

    void NotifCard_Click(object sender, MouseButtonEventArgs e) => ToggleNotif(sender);

    static void ToggleNotif(object sender)
    {
        if ((sender as FrameworkElement)?.DataContext is NotifItem { Long: true } n) n.Expanded = !n.Expanded;
    }

    /// <summary>Read more shows only on a card that has more: measured at the width it has now.</summary>
    void NotifText_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (sender is not StackPanel { DataContext: NotifItem n } p || p.ActualWidth <= 0) return;
        var head = (TextBlock)p.Children[0];
        var body = (TextBlock)p.Children[1];
        Size Full(TextBlock like, double width, TextWrapping wrap, string? text = null)
        {
            var t = new TextBlock
            {
                Text = text ?? like.Text, FontFamily = like.FontFamily, FontSize = like.FontSize, FontWeight = like.FontWeight,
                LineHeight = like.LineHeight, TextWrapping = wrap
            };
            t.Measure(new Size(width, double.PositiveInfinity));
            return t.DesiredSize;
        }
        n.Long = Full(head, double.PositiveInfinity, TextWrapping.NoWrap).Width > p.ActualWidth + 0.5 ||
                 (n.Full.Length > 0 && n.Full != n.Text) || Full(body, p.ActualWidth, TextWrapping.Wrap, n.Text).Height > 42.5;
    }

    /// <summary>Presses the notification's own "Mark as read" on the phone; the phone then clears it.</summary>
    async Task MarkNotifRead(NotifItem n)
    {
        if (!n.CanRead || n.Id.StartsWith("ios:")) return;
        RemoveNotif(n.Id); // the app clears it on the phone once it's read
        RefreshEmptyStates();
        await _client.TrySendAsync(new JsonObject { ["t"] = "notif_read", ["id"] = n.Id });
    }

    async void MarkNotifRead_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NotifItem n) await MarkNotifRead(n);
    }

    async void MarkAllNotifsRead_Click(object sender, RoutedEventArgs e)
    {
        foreach (var n in _notifs.Where(n => n.CanRead).ToList()) await MarkNotifRead(n);
    }

    /// <summary>A text marked read here: also mark it read on the phone, through its Messages notification.</summary>
    async Task MarkTextReadOnPhone(Conversation c)
    {
        foreach (var n in _notifs.Where(n => n.CanRead && MessageRow.IsText(n) &&
                                             (n.Title == c.Display || n.Title == c.Address)).ToList())
            await MarkNotifRead(n);
    }

    async void DismissNotif_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is NotifItem n)
        {
            _notifs.Remove(n);
            RefreshEmptyStates();
            if (n.Id.StartsWith("ios:")) await _iphone.DismissAsync(n.Id);
            else await _client.SendAsync(new JsonObject { ["t"] = "dismiss_notif", ["id"] = n.Id });
        }
    }

    static string Short(string s, int most) => s.Length <= most ? s : s[..(char.IsHighSurrogate(s[most - 1]) ? most - 1 : most)] + "…";

    /// <summary>Adds one notification (from the Android phone or the iPhone) to the list.</summary>
    void AddNotification(NotifItem item, bool old)
    {
        if (!old) Diag.Log("notification from " + item.App); // the app only, never the text
        var was = _notifs.FirstOrDefault(n => n.Id == item.Id);
        item.Expanded = was?.Expanded == true; // updated while you were reading it
        bool had = RemoveNotif(item.Id);
        _notifs.Insert(0, item);
        while (_notifs.Count > 200) _notifs.RemoveAt(_notifs.Count - 1);
        if (_notifAccessOff && !item.Id.StartsWith("ios:")) ShowNotifAccess(true);
        if (!old && !had) // a download's progress is one notification, however often it changes
        {
            var arrivals = item.Id.StartsWith("ios:") ? _iosArrivals : _arrivals;
            arrivals.Add(item.Time);
            if (arrivals.Count > 2000) arrivals.RemoveAll(t => t < DateTime.Now.AddDays(-1)); // today and the last 12 hours are all that's shown
        }
        if (!old && !had && !Watching(PageNotifications)) _nav[PageNotifications].Count++;
        RefreshEmptyStates();
        RefreshToday();
        if (!old) AnimateIn(NotifList, item);
        var from = PopSource.Of(item);
        item.Quiet = _quietList.Holds(from, DateTime.UtcNow) != null;
        // no pop-up when that app is open in front of you (you're already reading it there), or when the
        // phone made no sound for it either, or when you keep it quiet
        if (!old && !Watching(PageNotifications) && !Watching(PageHome) && !Quiet.AppInFront(item.App)
            && !PopRules.SameAgain(was, item) && !KeptQuiet(from, item.App)
            && !PopRules.SilentThere(had, item.AlertOnce, PopSource.IsConversation(item), item.SilentThere, FollowSilentBox.IsChecked == true))
        {
            // Focus: no pop-up; a new one is counted for the summary (an update to one isn't)
            if (_focus.On && had) return;
            if (!_repeats.Again(item, DateTime.UtcNow) && !HeldForFocus(item.App)) PopUp(from, item.Title, item.Text, item.App);
        }
    }

    readonly Repeats _repeats = new();

    // ------------------------------------------------------------ iPhone (beta)

    readonly IphoneLink _iphone = new();

    void SetUpIphone()
    {
        _iphone.Posted += (n, old) => Dispatcher.BeginInvoke(() => AddNotification(n, old));
        _iphone.Removed += id => Dispatcher.BeginInvoke(() => { RemoveNotif(id); RefreshEmptyStates(); });
        _iphone.Status += s => Dispatcher.BeginInvoke(() => IphoneState.Text = s);
        _iphone.ConnectedChanged += on => Dispatcher.BeginInvoke(() =>
        {
            IphoneBtn.Content = on ? "Reconnect" : "Connect iPhone";
            RefreshPill();
        });
        // used before: try again quietly at start-up
        if (AppPrefs.Get("iphone", false) && !_demo) _ = _iphone.ConnectAsync();
    }

    async void IphoneConnect_Click(object sender, RoutedEventArgs e) => await ConnectIphoneAsync(quiet: true);

    /// <summary>Connects (or reconnects) the iPhone; from the pill, a failure says why in a toast.</summary>
    async Task ConnectIphoneAsync(bool quiet)
    {
        if (!IphoneBtn.IsEnabled) return; // already connecting
        IphoneBtn.IsEnabled = false;
        try
        {
            bool ok = await _iphone.ConnectAsync();
            Diag.Log("iphone: connect " + (ok ? "ok" : "failed"));
            if (ok) AppPrefs.Set("iphone", true);
            else if (!quiet) ToastWindow.Show("Couldn't link the iPhone", _iphone.LastStatus, always: true);
        }
        finally { IphoneBtn.IsEnabled = true; RefreshPill(); }
    }

    // -------------------------------------------------------------------- SMS

    internal static string KeyOf(string address)
    {
        string digits = new string(address.Where(char.IsDigit).ToArray());
        if (digits.Length >= 7) return digits.Length > 10 ? digits[^10..] : digits;
        return address.Trim().ToLowerInvariant();
    }

    string NameFor(string address) => _names.GetValueOrDefault(KeyOf(address), address);

    static SmsItem ToSms(JsonObject o) => new()
    {
        Address = S(o, "address"), Body = S(o, "body"), Time = TimeOf(o), Inbox = B(o, "inbox"),
        Read = o["read"] != null ? B(o, "read") : null
    };

    // when each conversation was last read here, so a reload from the phone doesn't bring it back
    readonly Dictionary<string, DateTime> _readUpTo = new();

    /// <summary>
    /// Unread texts in a conversation: unread on the phone, from the last two days (old unread
    /// bank texts aren't news), and newer than when you last opened it here.
    /// </summary>
    public static int UnreadIn(IEnumerable<SmsItem> items, DateTime readHereUpTo, DateTime now) =>
        items.Count(i => i.Inbox && i.Read == false && i.Time > now.AddDays(-2) && i.Time > readHereUpTo);

    Conversation AddSms(SmsItem sms, bool appendToOpenThread)
    {
        string key = KeyOf(sms.Address);
        var conv = _convs.FirstOrDefault(c => c.Key == key);
        if (conv == null)
        {
            conv = new Conversation { Key = key, Address = sms.Address, Display = NameFor(sms.Address) };
            _convs.Insert(0, conv);
        }
        else
        {
            int idx = _convs.IndexOf(conv);
            if (idx > 0) _convs.Move(idx, 0);
        }
        conv.Items.Add(sms);
        conv.Last = sms.Body;
        conv.LastTime = sms.Time;

        if (appendToOpenThread && ReferenceEquals(ConvList.SelectedItem, conv))
        {
            _thread.Add(sms);
            ThreadList.ScrollIntoView(sms);
            AnimateIn(ThreadList, sms);
        }
        return conv;
    }

    /// <summary>
    /// Every text conversation read, here. (Only the phone's own texting app may change what's
    /// read on the phone itself, so the phone keeps its own unread marks.)
    /// </summary>
    void MarkAllRead_Click(object sender, RoutedEventArgs e)
    {
        foreach (var c in _convs.Concat(_waConvs).Where(c => c.Unread > 0).ToList()) MarkRead(c);
        RefreshEmptyStates();
    }

    /// <summary>The ✓ on one conversation (Messages list or the Overview's Texts tile).</summary>
    void MarkOneRead_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true; // don't open the conversation as well
        var conv = (sender as FrameworkElement)?.DataContext switch
        {
            Conversation c => c,
            MessageRow r => r.Conv,
            _ => null
        };
        if (conv != null) MarkRead(conv);
        RefreshEmptyStates();
    }

    void MarkRead(Conversation c)
    {
        if (!c.IsWhatsApp) _readUpTo[c.Key] = c.LastTime > DateTime.Now ? c.LastTime : DateTime.Now;
        _ = MarkTextReadOnPhone(c);
        if (c.Unread == 0) return;
        c.Unread = 0;
        RefreshEmptyStates();
    }

    // ------------------------------------------------------------- WhatsApp

    readonly ObservableCollection<Conversation> _waConvs = new();
    // what we sent, so WhatsApp's echo of our own reply isn't shown twice
    readonly List<(string Chat, string Text, DateTime At)> _waSent = new();

    /// <summary>WhatsApp is switched off for now: the Messages page shows texts only. Set true to bring it back.</summary>
    static readonly bool WhatsAppEnabled = false;

    bool ShowingWhatsApp => WhatsAppEnabled && ModeWhatsApp?.IsChecked == true;

    void MsgSource_Checked(object sender, RoutedEventArgs e)
    {
        if (ConvList == null) return;
        ConvList.ItemsSource = ShowingWhatsApp ? _waConvs : _convs;
        NewMessageBtn.Visibility = ShowingWhatsApp ? Visibility.Collapsed : Visibility.Visible;
        ConvList.SelectedItem = null;
        ResetThread();
        RefreshEmptyStates();
    }

    /// <summary>One WhatsApp chat from the phone: its recent messages and whether it can be answered.</summary>
    void OnWhatsAppChat(JsonObject m)
    {
        string id = S(m, "chat");
        if (id.Length == 0) return;
        var conv = _waConvs.FirstOrDefault(c => c.Key == id);
        if (conv == null)
        {
            conv = new Conversation { Key = id, IsWhatsApp = true };
            _waConvs.Insert(0, conv);
        }
        conv.Display = S(m, "name").Length > 0 ? S(m, "name") : "WhatsApp chat";
        conv.Address = "WhatsApp";
        conv.IsGroup = B(m, "group");
        conv.CanReply = B(m, "canReply");

        bool added = false, fromThem = false;
        if (m["messages"] is JsonArray msgs)
            foreach (var x in msgs.OfType<JsonObject>())
            {
                bool me = B(x, "me");
                string text = S(x, "text"), sender = S(x, "sender");
                var time = TimeOf(x);
                if (text.Length == 0) continue;
                string body = conv.IsGroup && !me && sender.Length > 0 ? sender + ": " + text : text;
                // already have it?
                if (conv.Items.Any(i => i.Inbox == !me && i.Body == body && Math.Abs((i.Time - time).TotalSeconds) < 90)) continue;
                // our own reply coming back from WhatsApp: already shown when we sent it
                if (me && _waSent.Any(w => w.Chat == id && w.Text == text && Math.Abs((w.At - time).TotalMinutes) < 5)) continue;
                var item = new SmsItem { Address = sender, Body = body, Time = time, Inbox = !me };
                int at = conv.Items.FindLastIndex(i => i.Time <= time) + 1;
                conv.Items.Insert(at, item);
                added = true;
                fromThem |= !me;
                if (ReferenceEquals(ConvList.SelectedItem, conv))
                {
                    _thread.Insert(Math.Min(at, _thread.Count), item);
                    ThreadList.ScrollIntoView(item);
                    AnimateIn(ThreadList, item);
                }
            }
        if (conv.Items.Count > 0)
        {
            var last = conv.Items[^1];
            conv.Last = (last.Inbox ? "" : "You: ") + last.Body;
            conv.LastTime = last.Time;
        }
        // newest chat first
        int idx = _waConvs.IndexOf(conv);
        int target = _waConvs.Count(c => !ReferenceEquals(c, conv) && c.LastTime > conv.LastTime);
        if (idx != target) _waConvs.Move(idx, target);
        if (added && fromThem && !(Watching(PageSms) && ShowingWhatsApp && ReferenceEquals(ConvList.SelectedItem, conv)))
            conv.Unread++;
        if (ReferenceEquals(ConvList.SelectedItem, conv)) RefreshThreadHeader(conv);
        RefreshEmptyStates();
    }

    void RefreshThreadHeader(Conversation conv)
    {
        ThreadSub.Text = (conv.IsGroup ? "WhatsApp group" : "WhatsApp") + (conv.CanReply ? "" : " · open WhatsApp on your phone to reply");
        MsgBox.IsEnabled = conv.CanReply;
        MsgBox.Tag = conv.CanReply ? "WhatsApp message" : "Reply from your phone";
    }

    async Task SendWhatsAppAsync(Conversation conv)
    {
        string text = MsgBox.Text.Trim();
        if (text.Length == 0) return;
        if (!conv.CanReply)
        {
            ToastWindow.Show("Reply from your phone", "WhatsApp only lets Nyx reply while this chat's notification is on your phone.");
            return;
        }
        if (!_client.IsConnected)
        {
            ToastWindow.Show("Not sent", "Connect your phone first.");
            return;
        }
        MsgBox.Clear(); // before any wait: another chat may be open after it
        await _client.SendAsync(new JsonObject { ["t"] = "wa_reply", ["chat"] = conv.Key, ["text"] = text });
        _waSent.Add((conv.Key, text, DateTime.Now));
        if (_waSent.Count > 50) _waSent.RemoveAt(0);
        var item = new SmsItem { Body = text, Time = DateTime.Now, Inbox = false };
        conv.Items.Add(item);
        conv.Last = "You: " + text;
        conv.LastTime = item.Time;
        _thread.Add(item);
        ThreadList.ScrollIntoView(item);
        AnimateIn(ThreadList, item);
        MsgBox.Focus();
    }

    /// <summary>On the Calls page the keyboard dials, wherever you clicked last (not while typing in a box).</summary>
    bool KeyboardDials => NavList.SelectedIndex == PageCall && Keyboard.FocusedElement is not TextBox && Keyboard.FocusedElement is not PasswordBox;
    IInputElement? _typedOn; // what had the focus while you typed the number

    static readonly System.Reflection.PropertyInfo? ExtendedKeyInfo =
        typeof(KeyEventArgs).GetProperty("IsExtendedKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

    /// <summary>True for the separate arrow and page keys (WPF knows, it just doesn't say so publicly).</summary>
    static bool IsExtendedKey(KeyEventArgs e)
    {
        if (ExtendedKeyInfo == null) return true; // can't tell: leave the key alone
        try { return ExtendedKeyInfo.GetValue(e) is true; } catch { return true; }
    }

    void Window_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        // characters, not keys: the top row, the number pad and any keyboard layout all work
        if (!KeyboardDials || e.Text.Length != 1 || !Dialer.IsDialChar(e.Text[0])) return;
        DialBox.Text += e.Text;
        DialBox.CaretIndex = DialBox.Text.Length;
        _typedOn = Keyboard.FocusedElement;
        e.Handled = true;
    }

    /// <summary>Dialling, and Esc: on Messages it closes the open conversation and goes back to the empty view.</summary>
    async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (KeyboardDials && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (e.Key == Key.Back) { Backspace_Click(this, e); e.Handled = true; return; }
            // the number pad with Num Lock off sends End, Down and so on: still digits here (the arrow
            // keys themselves are "extended" keys, so they keep moving around the page)
            if (!IsExtendedKey(e) && Dialer.NumPadWithoutNumLock(e.Key) is char d)
            {
                DialBox.Text += d;
                DialBox.CaretIndex = DialBox.Text.Length;
                _typedOn = Keyboard.FocusedElement;
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Delete) { DialBox.Text = ""; e.Handled = true; return; }
            // Enter on another button (Hang up, say) presses that one, unless you clicked it before typing the number
            bool other = Keyboard.FocusedElement is ButtonBase b && b != _typedOn && !DialPad.IsAncestorOf(b);
            if (e.Key == Key.Enter && !other && DialBox.Text.Trim().Length > 0) { e.Handled = true; _typedOn = null; await DialAsync(); return; }
        }
        if (e.Key == Key.Escape && Home.Editing && !Home.Holding) { EditHome(false); e.Handled = true; return; }
        if (e.Key != Key.Escape || NavList.SelectedIndex != PageSms) return;
        if (ConvList.SelectedItem == null && !_composing) return;
        ConvList.SelectedItem = null;
        ResetThread();
        RefreshEmptyStates();
        ConvList.Focus();
        e.Handled = true;
    }

    // what's half-typed in each conversation, so it can't end up in another one
    readonly Dictionary<string, string> _drafts = new();
    string _draftOf = ""; // whose text the box holds now
    string _draftTo = "";
    const string NewDraft = "new";

    static string DraftKey(Conversation c) => (c.IsWhatsApp ? "wa:" : "sms:") + c.Key;

    /// <summary>Puts away what's in the box and takes out what was typed for this conversation ("" for none).</summary>
    void OpenDraft(string key)
    {
        if (key == _draftOf) return;
        if (_draftOf == NewDraft) _draftTo = ToBox.Text;
        if (_draftOf.Length > 0)
            if (MsgBox.Text.Length > 0) _drafts[_draftOf] = MsgBox.Text; else _drafts.Remove(_draftOf);
        _draftOf = key;
        MsgBox.Text = _drafts.GetValueOrDefault(key, "");
        MsgBox.CaretIndex = MsgBox.Text.Length;
        if (key == NewDraft) ToBox.Text = _draftTo;
    }

    void ResetThread()
    {
        _composing = false;
        OpenDraft("");
        _thread.Clear();
        ThreadTitle.Text = "";
        ThreadSub.Text = "";
        ToRow.Visibility = Visibility.Collapsed;
    }

    void ConvList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ConvList.SelectedItem is not Conversation conv)
        {
            if (!_composing) ResetThread();
            RefreshEmptyStates();
            return;
        }
        _composing = false;
        OpenDraft(DraftKey(conv));
        ToRow.Visibility = Visibility.Collapsed;
        ThreadTitle.Text = conv.Display;
        ThreadSub.Text = conv.IsWhatsApp
            ? (conv.IsGroup ? "WhatsApp group" : "WhatsApp") + (conv.CanReply ? "" : " · open WhatsApp on your phone to reply")
            : conv.Display == conv.Address ? "" : conv.Address;
        MsgBox.IsEnabled = !conv.IsWhatsApp || conv.CanReply;
        MsgBox.Tag = MsgBox.IsEnabled ? (conv.IsWhatsApp ? "WhatsApp message" : "Text message") : "Reply from your phone";
        _thread.Clear();
        foreach (var s in conv.Items) _thread.Add(s);
        if (_thread.Count > 0) ThreadList.ScrollIntoView(_thread[^1]);
        if (NavList.SelectedIndex == PageSms) MarkRead(conv);
        RefreshEmptyStates();
    }

    /// <summary>A list inside a page scrolls itself; with nowhere further to go, the page scrolls instead.</summary>
    void InnerList_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ListBox list || Scroller(list) is not { } inner) return;
        bool more = e.Delta > 0 ? inner.VerticalOffset > 0.5 : inner.VerticalOffset < inner.ScrollableHeight - 0.5;
        if (more) return;
        e.Handled = true;
        PageOverview.ScrollToVerticalOffset(PageOverview.VerticalOffset - e.Delta);
    }

    static ScrollViewer? Scroller(DependencyObject d)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = VisualTreeHelper.GetChild(d, i);
            if ((c as ScrollViewer ?? Scroller(c)) is { } s) return s;
        }
        return null;
    }

    void UnreadList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // a notification: read and dismiss it on the Notifications page
        if (UnreadList.SelectedItem is not MessageRow { Notif: { } n }) return;
        UnreadList.SelectedItem = null;
        Go(PageNotifications);
        n.Expanded = true; // it was picked to be read: all of it
        Dispatcher.InvokeAsync(() =>
            (NotifList.ItemContainerGenerator.ContainerFromItem(n) as FrameworkElement)?.BringIntoView(),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    void RecentList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // an unread text: open its conversation
        if (RecentList.SelectedItem is not MessageRow { Conv: { } conv }) return;
        RecentList.SelectedItem = null;
        ConvList.SelectedItem = conv;
        Go(PageSms);
    }

    void NewMessage_Click(object sender, RoutedEventArgs e)
    {
        _composing = true;
        ConvList.SelectedItem = null;
        _thread.Clear();
        ThreadTitle.Text = "New message";
        ThreadSub.Text = "";
        ToRow.Visibility = Visibility.Visible;
        MsgBox.IsEnabled = true;
        MsgBox.Tag = "Text message";
        OpenDraft(NewDraft);
        RefreshEmptyStates();
        ToBox.Focus();
    }

    void QuickText_Click(object sender, RoutedEventArgs e)
    {
        Go(PageSms);
        NewMessage_Click(sender, e);
    }

    void QuickCall_Click(object sender, RoutedEventArgs e)
    {
        Go(PageCall);
        DialBox.Focus();
    }

    /// <summary>Rings the phone loudly, even on silent, until it's found (or 30 seconds pass).</summary>
    void FindPhone_Click(object sender, RoutedEventArgs e) => ToggleRing();

    /// <returns>False when it couldn't (it said why).</returns>
    bool ToggleRing()
    {
        if (!_client.IsConnected) { ToastWindow.Show("Phone not connected", "Nyx can ring your phone once it's connected."); return false; }
        if (_phoneProto < PhoneProto) { ToastWindow.Show("Update Nyx on your phone", "Find phone needs the newest Nyx on the phone: open Nyx there and tap Update."); return false; }
        _ringing = !_ringing;
        _ = _client.SendAsync(_ringing ? "ring" : "ring_stop");
        FindPhoneText.Text = _ringing ? "Stop ringing" : "Find phone";
        return true;
    }

    bool _ringing;

    async void ReloadSms_Click(object sender, RoutedEventArgs e)
    {
        if (ShowingWhatsApp) await _client.SendAsync("get_wa");
        else await _client.SendAsync(new JsonObject { ["t"] = "get_sms", ["limit"] = 400 });
    }

    async void MsgBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SendSmsAsync();
        }
    }

    async void SendSms_Click(object sender, RoutedEventArgs e) => await SendSmsAsync();

    async Task SendSmsAsync()
    {
        if (!_composing && ConvList.SelectedItem is Conversation wa && wa.IsWhatsApp)
        {
            await SendWhatsAppAsync(wa);
            return;
        }
        string to = _composing ? ToBox.Text.Trim() : (ConvList.SelectedItem as Conversation)?.Address ?? "";
        string body = MsgBox.Text;
        if (to.Length == 0)
        {
            if (_composing) ToBox.Focus();
            return;
        }
        if (body.Trim().Length == 0) return;
        if (!_client.IsConnected)
        {
            StatusText.Text = "Not connected, so the text was not sent.";
            ToastWindow.Show("Text not sent", "Connect your phone first.");
            return;
        }
        // all of this before the first wait: after it, another chat may be open
        MsgBox.Clear();
        if (_composing) ToBox.Clear();
        var sms = NewText(to, body);
        var conv = AddSms(sms, true);
        if (!ReferenceEquals(ConvList.SelectedItem, conv))
            ConvList.SelectedItem = conv; // loads the thread, including the new text
        MsgBox.Focus();
        await SendTextAsync(sms);
    }

    readonly List<SmsItem> _sending = new(); // waiting for the phone's answer

    static SmsItem NewText(string to, string body) => new()
    {
        Address = to, Body = body, Time = DateTime.Now, Inbox = false,
        FromHere = true, SendId = Guid.NewGuid().ToString("N"), State = TextState.Sending
    };

    async Task SendTextAsync(SmsItem sms)
    {
        _sending.Add(sms);
        bool went = await _client.TrySendAsync(new JsonObject
        {
            ["t"] = "send_sms", ["id"] = sms.SendId, ["to"] = sms.Address, ["body"] = sms.Body
        });
        if (!went)
        {
            OnTextAnswer(sms.SendId, "", false);
            ToastWindow.Show("Text not sent", "The phone's link dropped. Open the chat to send it again.");
            return;
        }
        await Task.Delay(TimeSpan.FromSeconds(60));
        if (sms.State == TextState.Sending) sms.State = TextState.Unsure; // a late answer still counts
    }

    /// <summary>The phone says whether a text went out (an older Nyx there answers without the id).</summary>
    void OnTextAnswer(string id, string to, bool ok)
    {
        var sms = id.Length > 0 ? _sending.FirstOrDefault(s => s.SendId == id) : _sending.FirstOrDefault(s => s.Address == to);
        if (sms == null) return;
        _sending.Remove(sms);
        sms.State = ok ? TextState.Done : TextState.Failed;
    }

    async void RetryText_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not SmsItem { CanRetry: true } old) return;
        if (!_client.IsConnected) { ToastWindow.Show("Text not sent", "Connect your phone first."); return; }
        _sending.Remove(old);
        _convs.FirstOrDefault(c => c.Key == KeyOf(old.Address))?.Items.Remove(old);
        _thread.Remove(old);
        var sms = NewText(old.Address, old.Body);
        AddSms(sms, true);
        await SendTextAsync(sms);
    }

    string _textsOf = ""; // the phone the list came from

    /// <summary>
    /// The phone's texts, loaded again (it does on every link). The open conversation, a new
    /// message being written and texts still going out all stay as they are.
    /// </summary>
    void LoadTexts(List<SmsItem> texts)
    {
        if (_textsOf != _phoneId)
        {
            if (_textsOf.Length > 0) // another phone: nothing of the last one's stays
            {
                ConvList.SelectedItem = null;
                ResetThread();
                _drafts.Clear();
                _draftTo = "";
                _convs.Clear();
                _sending.Clear();
                _readUpTo.Clear();
            }
            _textsOf = _phoneId;
        }
        var now = DateTime.Now;
        var open = ConvList.SelectedItem as Conversation;
        var fromPhone = texts.GroupBy(t => KeyOf(t.Address)).ToDictionary(g => g.Key, g => g.ToList());
        var known = _convs.ToDictionary(c => c.Key);

        foreach (var (key, items) in fromPhone)
        {
            if (!known.TryGetValue(key, out var conv)) _convs.Add(conv = new Conversation { Key = key });
            conv.Address = items[^1].Address;
            conv.Display = NameFor(conv.Address);
            SetTexts(conv, items);
            // a reload must not forget what's unread
            if (conv.Items.Any(i => i.Read != null))
                conv.Unread = UnreadIn(conv.Items, _readUpTo.GetValueOrDefault(key), now);
        }
        foreach (var conv in known.Values.Where(c => !fromPhone.ContainsKey(c.Key)))
        {
            SetTexts(conv, new());
            if (conv.Items.Count == 0) _convs.Remove(conv); // gone from the phone
        }
        // newest first, moved in place so the open one stays picked
        var order = _convs.OrderByDescending(c => c.LastTime).ToList();
        for (int i = 0; i < order.Count; i++)
            if (_convs.IndexOf(order[i]) is var at && at != i) _convs.Move(at, i);

        if (open != null && _convs.Contains(open))
        {
            if (!ReferenceEquals(ConvList.SelectedItem, open)) ConvList.SelectedItem = open;
            ThreadTitle.Text = open.Display;
            ThreadSub.Text = open.Display == open.Address ? "" : open.Address;
            if (!TextsOut.Same(_thread, open.Items))
            {
                _thread.Clear();
                foreach (var s in open.Items) _thread.Add(s);
                if (_thread.Count > 0) ThreadList.ScrollIntoView(_thread[^1]);
            }
            if (Watching(PageSms)) MarkRead(open);
        }
        RefreshEmptyStates();

        void SetTexts(Conversation conv, List<SmsItem> items)
        {
            var merged = TextsOut.Merge(items, conv.Items, now);
            if (TextsOut.Same(merged, conv.Items))
            {
                for (int i = 0; i < merged.Count; i++) conv.Items[i].Read = merged[i].Read;
            }
            else
            {
                conv.Items.Clear();
                conv.Items.AddRange(merged);
            }
            if (conv.Items.Count == 0) return;
            conv.Last = conv.Items[^1].Body;
            conv.LastTime = conv.Items[^1].Time;
        }
    }

    // ------------------------------------------------------------------ calls

    void SetCall(string state, string number, string name)
    {
        string who = name.Length > 0 ? name : (number.Length > 0 ? number : "Unknown number");
        _callState = state;
        (_callWho, _callNumber, _callName) = (who, number, name);
        if (state == "ringing" || _dial is { Sent: true }) // the phone says how your dial went (while it rings it can't dial)
        {
            bool second = state == "offhook" && _dial!.Second;
            _dial = null;
            if (second) WantCallHere();
        }
        switch (state)
        {
            case "ringing":
                _callHereNext = false; // (a dial before it never got through)
                ShowCallBanner();
                CallStatus.Text = who + " is calling";
                CallDetail.Text = name.Length > 0 ? number : "Incoming call";
                AnswerBtn.Visibility = Visibility.Visible;
                HangupBtn.Content = "Decline";
                Pulse(null, CallDot, true);
                // the caller's name or number can arrive in a second "ringing" message;
                // rebuild the panel so it never sticks on "Unknown number"
                if (_callWindow != null && (_callWindowWho != number + "|" + name))
                    CloseCallWindow();
                if (_callWindow == null)
                {
                    _callWindowWho = number + "|" + name;
                    var w = new CallWindow(name, number,
                        AnswerCall, async () => await EndCallAsync(decline: true), _callSound.Step == CallSoundStep.Ready);
                    w.Closed += (_, _) => { if (ReferenceEquals(_callWindow, w)) _callWindow = null; };
                    _callWindow = w;
                    w.Show();
                }
                break;

            case "offhook":
                CloseCallWindow();
                ShowCallBanner();
                CallStatus.Text = number.Length > 0 || name.Length > 0 ? "On a call with " + who : "On a call";
                CallDetail.Text = CallWhere();
                AnswerBtn.Visibility = Visibility.Collapsed;
                HangupBtn.Content = "Hang up";
                Pulse(null, CallDot, false);
                if (_callHereNext) SoundOnItsWay(true);
                _callHereNext = false;
                break;

            default:
                CloseCallWindow();
                Pulse(null, CallDot, false);
                CallBanner.Visibility = Visibility.Collapsed;
                CallOver();
                break;
        }
        if (CallSoundOn && state is "ringing" or "offhook") _callSound.Look(); // be ready by the time you answer
        RefreshCallSound();
    }

    void ShowCallBanner()
    {
        if (CallBanner.Visibility == Visibility.Visible) return;
        CallBanner.Visibility = Visibility.Visible;
        FitCallBanner();
        if (!Theme.Motion) return;
        var s = new ScaleTransform(0.9, 0.9);
        CallBanner.RenderTransformOrigin = new Point(1, 0.5);
        CallBanner.RenderTransform = s;
        var a = new DoubleAnimation(0.9, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { Amplitude = 0.4, EasingMode = EasingMode.EaseOut } };
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        CallBanner.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
    }

    void CloseCallWindow()
    {
        var w = _callWindow;
        _callWindow = null;
        try { w?.Dismiss(); } catch { }
    }

    void Key_Click(object sender, RoutedEventArgs e)
    {
        DialBox.Text += (sender as Button)?.Content as string;
        DialBox.CaretIndex = DialBox.Text.Length;
    }

    void Backspace_Click(object sender, RoutedEventArgs e)
    {
        if (DialBox.Text.Length > 0) DialBox.Text = DialBox.Text[..^1];
        DialBox.CaretIndex = DialBox.Text.Length;
    }

    async void DialBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await DialAsync();
        }
    }

    async void Dial_Click(object sender, RoutedEventArgs e) => await DialAsync();

    (string Number, DateTime At) _dialled;

    /// <summary>A number dialled here, until the phone says how it went.</summary>
    sealed class Dial { public bool Second, Held, Sent; } // in the middle of a call; that one went on hold for it; the phone has been told
    Dial? _dial;

    async Task DialAsync()
    {
        string number = DialBox.Text.Trim();
        if (number.Length == 0)
        {
            DialBox.Focus();
            return;
        }
        if (!InputCheck.IsTypedNumber(number))
        {
            ToastWindow.Show("That isn't a phone number", "Type the digits to call, or pick someone from Contacts.", always: true);
            DialBox.Focus();
            return;
        }
        if (!_client.IsConnected)
        {
            StatusText.Text = "Connect your phone before placing a call.";
            ToastWindow.Show("Not connected", "Connect your phone before placing a call.");
            return;
        }
        if (_dial is { Sent: false } || (_dialled.Number == number && DateTime.UtcNow - _dialled.At < TimeSpan.FromSeconds(3))) return; // a double-click
        var dial = _dial = new Dial { Second = _callState == "offhook" };
        ShowCallBanner();
        CallStatus.Text = "Calling " + NameFor(number);
        CallDetail.Text = Dialling;
        AnswerBtn.Visibility = Visibility.Collapsed;
        HangupBtn.Content = "Hang up";
        RefreshCallSound();
        dial.Held = await HoldForNextAsync(); // (can take a few seconds)
        if (_dial != dial) // you pressed Hang up meanwhile, or somebody rings
        {
            // (never while it rings: to the phone, taking a call off hold and answering are the same thing)
            if (dial.Held && _dial == null && _callState == "offhook") _callSound.Resume();
            return;
        }
        dial.Sent = true;
        _dialled = (number, DateTime.UtcNow);
        if (!dial.Second) WantCallHere(); // (else once it's placed: the call you're in stays where it is if this one fails)
        await _client.SendAsync(new JsonObject { ["t"] = "dial", ["number"] = number });
        await Task.Delay(15_000);
        if (_dial == dial) DialFailed();
    }

    const string Dialling = "Dialling from your phone";

    /// <summary>The call you dialled didn't come about: back to how it was, also for whoever went on hold for it.</summary>
    void DialFailed()
    {
        bool held = _dial?.Held == true;
        _dial = null;
        if (_callState == "offhook")
        {
            if (held) _callSound.Resume();
            SetCall(_callState, _callNumber, _callName);
        }
        else if (_callState == "idle")
        {
            CallBanner.Visibility = Visibility.Collapsed;
            FitCallBanner();
            CallOver();
        }
    }

    void Answer_Click(object sender, RoutedEventArgs e) => AnswerCall();

    /// <summary>The phone is told which button it was: a second caller can ring in the middle of a call, and Decline mustn't end that one.</summary>
    Task EndCallAsync(bool decline) => _client.SendAsync(new JsonObject { ["t"] = "hangup", ["decline"] = decline });

    async void Hangup_Click(object sender, RoutedEventArgs e)
    {
        if (_dial is { Sent: false }) // not placed yet: all the phone could end is the call that's going on hold for it
        {
            DialFailed();
            return;
        }
        await EndCallAsync(decline: _callState == "ringing");
        if (_callState == "idle") DialFailed(); // it never connected
    }

    void ContactSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _contactView.Clear(); // another search: from its top again
        Scroller(ContactList)?.ScrollToTop();
        FilterContacts();
    }

    readonly List<(string Number, string Name, string Kind, DateTime Time)> _calls = new();

    /// <summary>
    /// With the search box empty: the people you most recently called or texted, newest first.
    /// While searching: every contact whose name or number matches (spaces in numbers ignored).
    /// </summary>
    void FilterContacts()
    {
        string q = ContactSearch.Text.Trim();
        int had = _contactView.Count;
        _contactView.Clear();
        _moreContacts.Clear();
        if (q.Length == 0)
        {
            var recent = RecentPeople(30);
            ContactsTitle.Text = recent.Count > 0 ? "Recent" : "Contacts";
            foreach (var c in recent.Count > 0 ? recent : _contacts) _contactView.Add(c);
        }
        else
        {
            ContactsTitle.Text = "Contacts";
            string digits = new string(q.Where(char.IsDigit).ToArray());
            foreach (var c in _contacts)
                if (c.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (digits.Length >= 3 && new string(c.Number.Where(char.IsDigit).ToArray()).Contains(digits)))
                    _moreContacts.Enqueue(c);
            MoreContacts(Math.Max(had, 60)); // the same search again (the phone sent its list) keeps your place
        }
        RefreshEmptyStates();
    }

    // found by the search, not in the list yet
    readonly Queue<ContactItem> _moreContacts = new();

    /// <summary>
    /// This list makes a row for everybody in it (WPF recycles rows only in a single column), and
    /// hundreds of new ones on every key would make typing stutter. So a search shows its first
    /// people at once, and the others as you scroll to them.
    /// </summary>
    void MoreContacts(int howMany)
    {
        for (; howMany > 0 && _moreContacts.TryDequeue(out var c); howMany--) _contactView.Add(c);
    }

    void ContactList_Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalOffset + e.ViewportHeight * 2 >= e.ExtentHeight) MoreContacts(60);
    }

    List<ContactItem> RecentPeople(int max)
    {
        var latest = new Dictionary<string, (string Number, string Name, string What, DateTime Time)>();
        void Note(string number, string name, string what, DateTime time)
        {
            if (number.Length == 0) return;
            string key = KeyOf(number);
            if (!latest.TryGetValue(key, out var cur) || time > cur.Time) latest[key] = (number, name, what, time);
        }
        foreach (var c in _calls)
            Note(c.Number, c.Name, c.Kind switch { "missed" => "Missed call", "out" => "You called", _ => "Called you" }, c.Time);
        foreach (var conv in _convs)
            if (conv.Items.Count > 0)
            {
                var last = conv.Items[^1];
                if (InputCheck.IsDialable(conv.Address)) // not "AD-SBIUPI-S" and other text-only senders
                    Note(conv.Address, "", last.Inbox ? "Texted you" : "You texted", last.Time);
            }
        return latest.Values.OrderByDescending(v => v.Time).Take(max).Select(v =>
        {
            string name = NameFor(v.Number);
            if (name == v.Number && v.Name.Length > 0) name = v.Name;
            return new ContactItem(name, v.Number, v.What + " · " + Ago(v.Time));
        }).ToList();
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "just now";
        if (d.TotalHours < 1) return (int)d.TotalMinutes + " min ago";
        if (d.TotalDays < 1 && t.Date == DateTime.Today) return (int)d.TotalHours + " h ago";
        if (t.Date == DateTime.Today.AddDays(-1)) return "yesterday " + t.ToString("HH:mm");
        return t.ToString("d MMM");
    }

    void ContactList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ContactList.SelectedItem is ContactItem c) DialBox.Text = c.Number;
    }

    async void ContactList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        // only on a person: WPF raises this for the list's scroll bar as well, and that mustn't call anybody
        if (ItemsControl.ContainerFromElement(ContactList, (DependencyObject)e.OriginalSource) is not ListBoxItem { Content: ContactItem c }) return;
        DialBox.Text = c.Number;
        await DialAsync();
    }

    // ----------------------------------------------------------------- mirror

    void BrowseScrcpy_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "scrcpy.exe|scrcpy.exe|Programs|*.exe" };
        if (Mirror.LooseScrcpy() is { } loose) { dlg.InitialDirectory = System.IO.Path.GetDirectoryName(loose); dlg.FileName = "scrcpy.exe"; }
        if (dlg.ShowDialog(this) == true) { ScrcpyPath.Text = dlg.FileName; AppPrefs.SetText("scrcpyPath", dlg.FileName); }
        RefreshMirror();
    }

    void ScrcpyPath_LostFocus(object sender, RoutedEventArgs e)
    {
        var typed = ScrcpyPath.Text.Trim().Trim('"');
        if (typed.Length > 0 && System.IO.Path.IsPathFullyQualified(typed) && System.IO.File.Exists(typed)) AppPrefs.SetText("scrcpyPath", typed);
        RefreshMirror();
    }

    bool _changingScrcpy;

    void ScrcpyChange_Click(object sender, RoutedEventArgs e)
    {
        _changingScrcpy = true;
        RefreshMirror();
        ScrcpyPath.Focus();
    }

    /// <summary>Shows where scrcpy was found, or offers to install it.</summary>
    void RefreshMirror()
    {
        RefreshSecondScreen();
        RefreshWebcam();
        RefreshMic();
        RefreshAudio();
        var found = Mirror.FindScrcpy(ScrcpyPath.Text);
        if (found != null)
        {
            ScrcpyPath.Text = found;
            InstallScrcpyBtn.Visibility = Visibility.Collapsed;
            ScrcpyPick.Visibility = _changingScrcpy ? Visibility.Visible : Visibility.Collapsed;
            ScrcpyChange.Visibility = _changingScrcpy ? Visibility.Collapsed : Visibility.Visible;
            ScrcpyState.Text = "scrcpy is ready. Pick USB or Wi-Fi below.";
        }
        else
        {
            InstallScrcpyBtn.Visibility = Visibility.Visible;
            ScrcpyPick.Visibility = Visibility.Visible;
            ScrcpyChange.Visibility = Visibility.Collapsed;
            if (!_gettingScrcpy)
                ScrcpyState.Text = Mirror.LooseScrcpy() is { } loose
                    ? "Found a scrcpy you downloaded, in " + System.IO.Path.GetDirectoryName(loose) + ". To use it, press Browse and pick its scrcpy.exe " +
                      "(Nyx doesn't run programs from Downloads on its own). Or press Download for Nyx's own checked copy."
                    : "scrcpy isn't on this laptop yet. It's free and open source: Download gets it from its official " +
                      "GitHub page (11 MB), checks it and sets it up. Or Browse to a scrcpy.exe you already have.";
        }
    }

    // ----------------------------------------------------------- second screen

    SecondScreen? _screen;
    SecondScreen.Display? _screenTarget;
    HashSet<long> _offeredWindows = new();
    bool _phoneHasScreen;

    void RefreshSecondScreen()
    {
        if (_screen?.Running == true) { ExtendBtn.Content = "Stop"; GetDisplayBtn.Visibility = Visibility.Collapsed; return; }
        ExtendBtn.Content = "Extend to phone";
        var t = SecondScreen.FindTarget();
        bool driver = t != null || SecondScreen.HasDriver();
        GetDisplayBtn.Visibility = driver ? Visibility.Collapsed : Visibility.Visible;
        SecondScreenState.Text = t == null && driver
            ? "Ready. Extend to phone switches the extra display on."
            : t == null
            ? "Windows needs an extra display to extend onto. Press Get the virtual display: Nyx downloads the free, open-source " +
              "Virtual Display Driver from its official page and installs it (Windows asks you once)."
            : "Ready: " + t.Name + " (" + t.Bounds.Width + "×" + t.Bounds.Height + ") goes to your phone. Arrange displays sets where it sits next to this screen.";
    }

    bool _gettingDisplay;

    /// <summary>Downloads the official Virtual Display Driver, checks it, and installs it (one Windows prompt).</summary>
    async void GetVirtualDisplay_Click(object sender, RoutedEventArgs e)
    {
        if (_gettingDisplay) return;
        _gettingDisplay = true;
        GetDisplayBtn.IsEnabled = false;
        try
        {
            var problem = await VirtualDisplay.SetUpAsync(new Progress<string>(s => SecondScreenState.Text = s));
            if (problem != null) { Diag.Log("vdd: " + problem); SecondScreenState.Text = problem; return; }
            SecondScreenState.Text = "Installed. Waiting for Windows to show the new display…";
            SecondScreen.Display? t = null;
            for (int i = 0; i < 30 && t == null; i++)
            {
                t = await Task.Run(SecondScreen.ExtendAndFind); // a new display can start as a copy of this one
                if (t == null) await Task.Delay(1000);
            }
            if (t == null)
            {
                _ = PutScreenAway();
                SecondScreenState.Text = "The driver is installed, but Windows hasn't shown the display yet. Restart the laptop, then press Extend to phone.";
                return;
            }
            if (!_screenWanted && _screen?.Running != true) await PutScreenAway(); // on again when the phone is there for it: until then windows would get lost on it
            RefreshSecondScreen();
            SecondScreenState.Text = "Ready. Press Extend to phone (or Tools > Second screen on the phone).";
        }
        catch (Exception ex) { Diag.Log("vdd: " + ex); SecondScreenState.Text = "Something went wrong: " + ErrorText.Plain(ex); }
        finally
        {
            _gettingDisplay = false;
            GetDisplayBtn.IsEnabled = true;
        }
    }

    void ArrangeDisplays_Click(object sender, RoutedEventArgs e) => OpenLink("ms-settings:display");

    static void OpenLink(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    async void Extend_Click(object sender, RoutedEventArgs e)
    {
        if (_screen?.Running == true) { await StopSecondScreen(tellPhone: true); return; }
        await OfferSecondScreen();
    }

    /// <summary>Sends the phone a fresh key; the phone opens its viewer and answers screen_ready.</summary>
    async Task OfferSecondScreen()
    {
        string? problem = NoWayToPhone();
        if (problem == null)
        {
            int ask = ++_screenAsk;
            _screenWanted = true;
            await _screenTurn.WaitAsync(); // one display, one at a time
            try
            {
                if (_screen?.Running == true) _screen.Stop(); // the phone asks again: it isn't showing that one any more
                // the last one is still switching its display off: a new one now would lose its own to that
                await ScreenTidied();
                SecondScreen.Display? target = null;
                if (ask == _screenAsk)
                {
                    var preparing = Task.Run(SecondScreen.PrepareTarget); // phone-friendly size, if it had an odd one
                    _screenPreparing = preparing;
                    target = await preparing;
                }
                if (_screen?.Running == true) return; // pressed twice, and the phone opened the first one meanwhile
                if (ask != _screenAsk) // taken back while Windows was at it, or asked once more (that one goes on from here)
                {
                    if (!_screenWanted)
                    {
                        _ = PutScreenAway();
                        await _client.TrySendAsync(new JsonObject { ["t"] = "screen_stop" }); // no offer comes for that request any more
                    }
                    return;
                }
                problem = target == null ? "There's no extra display yet. On the laptop, open Nyx > Mirror and press Get the virtual display." : NoWayToPhone();
                if (problem == null)
                {
                    _screenTarget = target;
                    await SendScreenOffer(ask);
                    if (_screenWanted || ask == _screenAsk) return;
                    _screen?.Dispose(); // taken back while it was being sent
                    _screen = null;
                    _ = PutScreenAway();
                    return;
                }
                _screenWanted = false;
                _ = PutScreenAway();
            }
            finally { _screenTurn.Release(); }
        }
        SecondScreenState.Text = problem;
        await _client.TrySendAsync(new JsonObject { ["t"] = "screen_error", ["msg"] = problem });
    }

    /// <summary>Why the phone can't be a second screen right now, before anything is switched on for it.</summary>
    string? NoWayToPhone() =>
            !_client.IsConnected ? "Connect your phone first."
            : _client.Kind == "Bluetooth" ? "The second screen needs the Wi-Fi link; Bluetooth is too slow for video."
            : !_phoneHasScreen ? "Update Nyx on your phone: this version can't show a second screen yet."
            : !InputCheck.IsIPv4(PhoneIpBox.Text.Trim()) ? "The phone's Wi-Fi address isn't known yet. Reconnect the phone."
            : null;

    readonly SemaphoreSlim _screenTurn = new(1);
    Task _screenPreparing = Task.CompletedTask;
    int _screenAsk;     // counts the requests: only the newest goes on
    bool _screenWanted; // asked for, not started yet: its display may be on already

    /// <summary>
    /// A second screen that never began (nobody answered, the phone's user left again): its display goes off, or
    /// windows and the pointer would get lost on a screen nobody can see.
    /// </summary>
    void TakeScreenBack()
    {
        if (!_screenWanted) return;
        _screenWanted = false;
        _screenAsk++;
        if (_screenTurn.CurrentCount == 0) return; // still being switched on: whoever does that sees to it
        _screen?.Dispose();
        _screen = null; // a late answer finds nothing
        _ = PutScreenAway();
    }

    Task PutScreenAway()
    {
        var before = _screenTidied;
        return _screenTidied = Task.Run(async () =>
        {
            try { await before; } catch { }
            if (SecondScreen.FindTargetAnyway() is { } on) SecondScreen.Tidy(on);
            else DisplayLayout.PutBack(); // it never came, but Windows may have extended the others
        });
    }

    async void ForgetScreenOffer(int ask)
    {
        await Task.Delay(TimeSpan.FromSeconds(65)); // the phone's notification goes after a minute
        if (_closing || ask != _screenAsk || !_screenWanted) return;
        Diag.Log("second screen: nobody answered on the phone");
        TakeScreenBack();
        await _client.TrySendAsync(new JsonObject { ["t"] = "screen_stop" });
    }

    async Task SendScreenOffer(int ask)
    {
        _screen?.Dispose();
        _screen = new SecondScreen();
        ForgetScreenOffer(ask);
        SecondScreenState.Text = "Starting on your phone… If it doesn't open by itself, tap Nyx's notification there.";
        GiveUp(SecondScreenState, "Extend to phone");
        var offer = new JsonObject
        {
            ["t"] = "screen_offer", ["key"] = Convert.ToBase64String(_screen.Key),
            ["w"] = _screenTarget!.Bounds.Width, ["h"] = _screenTarget.Bounds.Height,
            // smooth video when this PC can make it; the phone says whether it can play it
            ["video"] = H264Encoder.Available ? "h264" : "jpeg"
        };
        AddSound(offer);
        await _client.SendAsync(offer);
    }

    /// <summary>Real touch: every finger on the phone's glass. On the link's own thread.</summary>
    void ScreenFingers(JsonObject m)
    {
        var screen = _screen;
        if (screen == null || m["p"] is not JsonArray pts) return;
        var fingers = new List<(int, double, double)>();
        foreach (var pt in pts.OfType<JsonArray>().Take(10))
            try { fingers.Add((pt[0]!.GetValue<int>(), pt[1]!.GetValue<double>(), pt[2]!.GetValue<double>())); } catch { }
        int changed = m["i"] is JsonNode ci && int.TryParse(ci.ToString(), out int cv) ? cv : -1;
        try { screen.Fingers(S(m, "a"), changed, fingers); } catch (Exception ex) { Diag.Log("second screen: touch: " + ex.Message); }
    }

    Task _screenTidied = Task.CompletedTask;

    /// <summary>The last second screen is all put away (Windows can take seconds), or isn't getting there.</summary>
    Task ScreenTidied() => Task.WhenAny(_screenTidied, Task.Delay(8000));

    async Task StartSecondScreen(int port, bool video)
    {
        var s = _screen;
        if (s != null) s.Video = video && H264Encoder.Available;
        string ip = PhoneIpBox.Text.Trim();
        if (s == null) // it had stopped waiting
        {
            await _client.TrySendAsync(new JsonObject { ["t"] = "screen_error", ["msg"] = "That took too long, so the laptop had stopped waiting. Go back and open Second screen again." });
            return;
        }
        if (s.Running || _screenTarget == null || port is <= 0 or > 65535 || !InputCheck.IsIPv4(ip)) return;
        _screenWanted = false; // from here on its end does the tidying
        var target = _screenTarget;
        bool told = false;
        s.Status += text => Dispatcher.BeginInvoke(() =>
        {
            SecondScreenState.Text = text;
            if (told || !text.StartsWith("On your phone")) return;
            told = true;
            FollowSound(); // (the phone may be this laptop's speaker already)
            TellSound();
            var b = target.Bounds; // relative to this screen, which starts at 0,0
            string edge = b.X > 0 ? "right" : b.Right <= 0 ? "left" : b.Y < 0 ? "top" : "bottom";
            ToastWindow.Show("Your phone is now a second screen",
                "It starts empty, like any new monitor. On the phone, tap Windows to bring one over. Or drag a window past the " + edge +
                " edge of this screen, or press Win+Shift+→ on the window you're using.",
                () => OpenLink("ms-settings:display"), 10);
        });
        var tidied = new TaskCompletionSource();
        _screenTidied = tidied.Task;
        s.Ended += () =>
        {
            Dispatcher.BeginInvoke(EndScreenSound);
            if (s.Problem is { } why) _ = _client.TrySendAsync(new JsonObject { ["t"] = "screen_error", ["msg"] = why });
            // windows and pointer back on the laptop, virtual screen off: nothing lost out of sight
            // (off this thread: Windows can take seconds to switch a screen off)
            _ = Task.Run(() =>
            {
                SecondScreen.Tidy(target);
                AppPrefs.Set("screenOn", false);
                Diag.Log("second screen: ended");
                Dispatcher.BeginInvoke(RefreshSecondScreenAfterEnd);
                tidied.TrySetResult();
            });
        };
        ExtendBtn.Content = "Stop";
        Diag.Log("second screen: started (" + (s.Video ? "video" : "pictures") + ")");
        AppPrefs.Set("screenOn", true); // cleared when it ends; still set at the next start means it never did
        _ = Task.Run(LaptopApps.List); // ready before the phone's Apps is opened
        await s.RunAsync(ip, port, target);
    }

    void RefreshSecondScreenAfterEnd()
    {
        string said = SecondScreenState.Text;
        RefreshSecondScreen();
        if (said.Length > 0 && !said.StartsWith("On your phone")) SecondScreenState.Text = said;
    }

    async Task StopSecondScreen(bool tellPhone)
    {
        _screen?.Stop(); // (its sound goes with it)
        if (tellPhone) await _client.TrySendAsync(new JsonObject { ["t"] = "screen_stop" });
        RefreshSecondScreen();
    }

    // ----------------------------------------------------------- webcam

    PhoneCamera? _cam;
    bool _phoneHasCamera;

    void RefreshWebcam()
    {
        if (_cam?.Running == true) { WebcamBtn.Content = "Stop"; return; }
        WebcamBtn.Content = "Use phone camera";
        if (!VirtualCam.Installed)
            WebcamState.Text = "Meet, Zoom and Teams need a camera they can see: Nyx uses the free OBS Virtual Camera. Press Get OBS: Nyx installs OBS Studio with Windows' winget (Windows asks once).";
        else if (WebcamState.Text.Length == 0 || WebcamState.Text.StartsWith("Meet, Zoom"))
            WebcamState.Text = "Ready. Start it here or on the phone (Tools > Webcam), then pick \"OBS Virtual Camera\" in the call.";
        GetObsBtn.Visibility = VirtualCam.Installed ? Visibility.Collapsed : Visibility.Visible;
    }

    void WebcamFill_Click(object sender, RoutedEventArgs e)
    {
        VirtualCam.FillFrame = WebcamFillBox.IsChecked == true;
        AppPrefs.Set("webcamFill", VirtualCam.FillFrame);
    }

    /// <summary>Installs OBS Studio (with winget) for its virtual camera, then the webcam is ready.</summary>
    async void GetObs_Click(object sender, RoutedEventArgs e)
    {
        GetObsBtn.IsEnabled = false;
        try
        {
            var problem = await CallDrivers.SetUpObsAsync(new Progress<string>(s => WebcamState.Text = s));
            if (problem != null) { Diag.Log("obs: " + problem); WebcamState.Text = problem; return; }
            WebcamState.Text = "";
            RefreshWebcam();
        }
        catch (Exception ex) { Diag.Log("obs: " + ex); WebcamState.Text = "Something went wrong: " + ErrorText.Plain(ex); }
        finally { GetObsBtn.IsEnabled = true; }
    }

    async void Webcam_Click(object sender, RoutedEventArgs e)
    {
        if (_cam?.Running == true) { await StopWebcam(tellPhone: true); return; }
        await OfferWebcam();
    }

    async Task OfferWebcam()
    {
        string? problem =
            !VirtualCam.Installed ? "Install OBS Studio first: its free virtual camera is how the call sees your phone."
            : !_client.IsConnected ? "Connect your phone first."
            : _client.Kind == "Bluetooth" ? "The webcam needs the Wi-Fi link; Bluetooth is too slow for video."
            : !_phoneHasCamera ? "Update Nyx on your phone: this version can't be a webcam yet."
            : !InputCheck.IsIPv4(PhoneIpBox.Text.Trim()) ? "The phone's Wi-Fi address isn't known yet. Reconnect the phone."
            : null;
        if (problem != null)
        {
            WebcamState.Text = problem;
            await _client.TrySendAsync(new JsonObject { ["t"] = "cam_error", ["msg"] = problem });
            return;
        }
        _cam?.Dispose();
        _cam = new PhoneCamera();
        WebcamState.Text = "Starting on your phone… If it doesn't open by itself, tap Nyx's notification there.";
        GiveUp(WebcamState, "Use phone camera");
        await _client.SendAsync(new JsonObject { ["t"] = "cam_offer", ["key"] = Convert.ToBase64String(_cam.Key) });
    }

    async Task StartWebcam(int port)
    {
        var c = _cam;
        string ip = PhoneIpBox.Text.Trim();
        if (c == null || c.Running || port is <= 0 or > 65535 || !InputCheck.IsIPv4(ip)) return;
        c.Status += text => Dispatcher.BeginInvoke(() => WebcamState.Text = text);
        c.Ended += () => Dispatcher.BeginInvoke(() => { Diag.Log("webcam: ended"); RefreshWebcam(); });
        WebcamBtn.Content = "Stop";
        Diag.Log("webcam: started");
        await c.RunAsync(ip, port);
    }

    async Task StopWebcam(bool tellPhone)
    {
        _cam?.Stop();
        if (tellPhone) await _client.TrySendAsync(new JsonObject { ["t"] = "cam_stop" });
        RefreshWebcam();
    }

    // ----------------------------------------------------------- phone audio on the laptop

    PhoneAudio? _audio;
    bool _phoneHasAudio;

    void RefreshAudio()
    {
        AudioShareBtn.Content = _audio?.Running == true ? "Stop" : "Play phone audio";
        if (_audio?.Running != true && (AudioShareState.Text.Length == 0))
            AudioShareState.Text = "Start it here or on the phone (Play phone audio on laptop). The phone asks to share first.";
    }

    async void AudioShare_Click(object sender, RoutedEventArgs e)
    {
        if (_audio?.Running == true)
        {
            _audio.Stop();
            await _client.TrySendAsync(new JsonObject { ["t"] = "audio_stop" });
            RefreshAudio();
            return;
        }
        await OfferAudio();
    }

    /// <summary>Asks the phone for its sound. Says why not, when it can't.</summary>
    async Task<string?> OfferAudio()
    {
        string? problem =
            !_client.IsConnected ? "Connect your phone first."
            : _client.Kind == "Bluetooth" ? "Phone audio needs the Wi-Fi link."
            : !_phoneHasAudio ? "Update Nyx on your phone (and it needs Android 10 or newer)."
            : !InputCheck.IsIPv4(PhoneIpBox.Text.Trim()) ? "The phone's Wi-Fi address isn't known yet. Reconnect the phone."
            // one sharing session at a time on the phone: a second one would end the mirror
            : _mirrorWin != null ? "The phone is mirroring, and Android lets it share one thing at a time. Close the mirror, or mirror with sound."
            : WouldEcho ? "This laptop's sound plays on your phone, and this Windows can't tell programs apart: it would echo. Stop that first."
            : null;
        if (problem != null) { AudioShareState.Text = problem; return problem; }
        _audio?.Dispose();
        _audio = new PhoneAudio();
        AudioShareState.Text = "Tap Start on your phone.";
        GiveUp(AudioShareState, "Play phone audio");
        await _client.SendAsync(new JsonObject { ["t"] = "audio_offer", ["key"] = Convert.ToBase64String(_audio.Key) });
        return null;
    }

    /// <summary>Everything that plays here goes to the phone, Nyx itself included.</summary>
    bool WouldEcho => _sound?.Running == true && !_sound.CanSplit;

    async Task StartAudio(int port)
    {
        var a = _audio;
        string ip = PhoneIpBox.Text.Trim();
        if (a == null || a.Running || port is <= 0 or > 65535 || !InputCheck.IsIPv4(ip)) return;
        if (WouldEcho)
        {
            await _client.TrySendAsync(new JsonObject { ["t"] = "audio_stop" });
            RefreshAudio();
            return;
        }
        a.Status += text => Dispatcher.BeginInvoke(() => AudioShareState.Text = text);
        a.Ended += () => Dispatcher.BeginInvoke(() => { Diag.Log("phone audio: ended"); RefreshAudio(); _mirrorWin?.ShowSound(false); });
        AudioShareBtn.Content = "Stop";
        // mirroring with sound: the window's speaker button controls it
        _mirrorWin?.ShowSound(true);
        Diag.Log("phone audio: started");
        await a.RunAsync(ip, port);
    }

    // ----------------------------------------------------------- microphone

    PhoneMic? _mic;
    PhoneMic.Cable? _cable;
    bool _phoneHasMic;

    void RefreshMic()
    {
        if (_mic?.Running == true) { MicBtn.Content = "Stop"; return; }
        MicBtn.Content = "Use phone mic";
        _cable = PhoneMic.FindCable();
        GetCableBtn.Visibility = _cable == null ? Visibility.Visible : Visibility.Collapsed;
        if (_cable == null)
            MicState.Text = "Calls need a microphone they can pick: Nyx plays the phone's voice into the free VB-Audio Virtual Cable. " +
                            "Press Get VB-Cable: Nyx downloads it from vb-audio.com and installs it (Windows asks once).";
        else if (MicState.Text.Length == 0 || MicState.Text.StartsWith("Calls need"))
            MicState.Text = "Ready. Start it here or on the phone, then pick \"" + _cable.PickInCall + "\" as the microphone in the call.";
    }

    bool _cableTried;

    /// <summary>Downloads VB-Audio Virtual Cable from its maker, checks its signature, and installs it.</summary>
    async void GetCable_Click(object sender, RoutedEventArgs e)
    {
        GetCableBtn.IsEnabled = false;
        try
        {
            var problem = await CallDrivers.SetUpCableAsync(new Progress<string>(s => MicState.Text = s), quiet: !_cableTried);
            _cableTried = true;
            if (problem != null) { Diag.Log("vbcable: " + problem); MicState.Text = problem; return; }
            MicState.Text = "Installed. Waiting for Windows to show the new microphone…";
            for (int i = 0; i < 15 && PhoneMic.FindCable() == null; i++) await Task.Delay(1000);
            if (PhoneMic.FindCable() == null)
            {
                MicState.Text = "VB-Cable's installer finished, but Windows doesn't show its microphone yet. Restart the laptop, then come back. " +
                                "Still missing? Press Get VB-Cable again: if its own window opens, press Install Driver there.";
                return;
            }
            MicState.Text = "";
            RefreshMic();
        }
        catch (Exception ex) { Diag.Log("vbcable: " + ex); MicState.Text = "Something went wrong: " + ErrorText.Plain(ex); }
        finally { GetCableBtn.IsEnabled = true; }
    }

    async void Mic_Click(object sender, RoutedEventArgs e)
    {
        if (_mic?.Running == true) { await StopMic(tellPhone: true); return; }
        await OfferMic();
    }

    async Task OfferMic()
    {
        _cable = PhoneMic.FindCable();
        string? problem =
            _cable == null ? "Install VB-Audio Virtual Cable first: it's the microphone the call picks."
            : !_client.IsConnected ? "Connect your phone first."
            : _client.Kind == "Bluetooth" ? "The microphone needs the Wi-Fi link."
            : !_phoneHasMic ? "Update Nyx on your phone: this version can't be a microphone yet."
            : !InputCheck.IsIPv4(PhoneIpBox.Text.Trim()) ? "The phone's Wi-Fi address isn't known yet. Reconnect the phone."
            : null;
        if (problem != null)
        {
            MicState.Text = problem;
            await _client.TrySendAsync(new JsonObject { ["t"] = "mic_error", ["msg"] = problem });
            return;
        }
        _mic?.Dispose();
        _mic = new PhoneMic();
        MicState.Text = "Starting on your phone… If it doesn't start by itself, tap Nyx's notification there.";
        GiveUp(MicState, "Use phone mic");
        await _client.SendAsync(new JsonObject { ["t"] = "mic_offer", ["key"] = Convert.ToBase64String(_mic.Key) });
    }

    async Task StartMic(int port)
    {
        var m = _mic;
        var cable = _cable;
        string ip = PhoneIpBox.Text.Trim();
        if (m == null || cable == null || m.Running || port is <= 0 or > 65535 || !InputCheck.IsIPv4(ip)) return;
        m.Status += text => Dispatcher.BeginInvoke(() => MicState.Text = text);
        m.Ended += () => Dispatcher.BeginInvoke(() => { Diag.Log("microphone: ended"); RefreshMic(); });
        MicBtn.Content = "Stop";
        Diag.Log("microphone: started");
        await m.RunAsync(ip, port, cable);
    }

    async Task StopMic(bool tellPhone)
    {
        _mic?.Stop();
        if (tellPhone) await _client.TrySendAsync(new JsonObject { ["t"] = "mic_stop" });
        RefreshMic();
    }

    static double D(JsonObject m, string key)
    {
        try { return m[key]?.GetValue<double>() ?? double.NaN; } catch { return double.NaN; }
    }

    bool _gettingScrcpy;

    /// <summary>Downloads the official scrcpy release, checks it and unpacks it. Only when you press the button.</summary>
    async void InstallScrcpy_Click(object sender, RoutedEventArgs e)
    {
        if (_gettingScrcpy) return;
        _gettingScrcpy = true;
        InstallScrcpyBtn.IsEnabled = false;
        ScrcpyState.Text = "Downloading scrcpy from its official GitHub page…";
        string? problem = null;
        try
        {
            await ScrcpyDownload.InstallAsync(new Progress<double>(p =>
            {
                if (_gettingScrcpy) ScrcpyState.Text = p < 1 ? $"Downloading scrcpy… {p * 100:0}%" : "Checking and unpacking…";
            }));
            Diag.Log("scrcpy: downloaded " + ScrcpyDownload.Version);
        }
        catch (System.Net.Http.HttpRequestException) { problem = "Couldn't reach GitHub. Check the internet connection, then press Download again."; }
        catch (OperationCanceledException) { problem = "The download took too long. Press Download to try again."; }
        catch (System.IO.InvalidDataException ex) { problem = ex.Message; }
        catch (Exception ex) { Diag.Log("scrcpy download: " + ex.Message); problem = "Couldn't set up scrcpy: " + ErrorText.Plain(ex) + "."; }
        finally
        {
            _gettingScrcpy = false;
            InstallScrcpyBtn.IsEnabled = true;
        }
        if (problem != null) Diag.Log("scrcpy: " + problem);
        RefreshMirror();
        if (problem != null) ScrcpyState.Text = problem;
    }

    string? ScrcpyOrSay()
    {
        var s = Mirror.FindScrcpy(ScrcpyPath.Text);
        if (s == null)
        {
            RefreshMirror();
            MirrorStatus.Text = "scrcpy isn't set up yet: press Download scrcpy above, or Browse to your scrcpy.exe (the top card says if Nyx spotted one).";
        }
        return s;
    }

    /// <summary>What a button or link on the Mirror page does: one press at a time, and a failure is said, never swallowed.</summary>
    async Task Busy(DependencyObject pressed, Func<Task> work)
    {
        pressed.SetValue(IsEnabledProperty, false);
        try { await work(); }
        catch (Exception ex)
        {
            Diag.Log("mirror page: " + ex);
            MirrorStatus.Text = "Something went wrong: " + ErrorText.Plain(ex);
        }
        finally { pressed.SetValue(IsEnabledProperty, true); }
    }

    /// <summary>scrcpy would open a second window of the same phone, with its sound twice.</summary>
    bool MirrorIsOpen()
    {
        if (!Mirror.AnyOpen()) return false;
        MirrorStatus.Text = "The mirror is already open in its own window.";
        return true;
    }

    async void MirrorUsb_Click(object sender, RoutedEventArgs e)
    {
        var scrcpy = ScrcpyOrSay();
        if (scrcpy == null) return;
        await Busy((Button)sender, async () =>
        {
            if (MirrorIsOpen()) return;
            MirrorStatus.Text = "Opening the mirror over USB…";
            // scrcpy brings the sound along by itself (Android 11+); without sound, say so
            var args = new List<string> { "-d", "--window-title", "Nyx" };
            if (UsbSoundBox.IsChecked != true) args.Add("--no-audio");
            var r = await Mirror.RunAsync(scrcpy, TimeSpan.FromSeconds(6), args.ToArray());
            bool open = r.Started && (!r.Exited || r.Code == 0);
            MirrorStatus.Text = !r.Started ? "Windows could not start scrcpy: " + r.Output
                : open ? "The mirror is open in its own window."
                : Mirror.Explain(r.Output);
            if (open && Mirror.FindAdb(scrcpy) is { } adbHere)
            {
                // Xiaomi phones block scrcpy's clicks too, until one switch is on: the check below says so
                var list = await Mirror.RunAsync(adbHere, TimeSpan.FromSeconds(6), "devices");
                if (Mirror.UsbSerial(list.Output) is { } usb) await UnlockControl(adbHere, usb, say: true);
            }
            // scrcpy records the phone's sound after its volume: a muted phone sends silence
            if (open && UsbSoundBox.IsChecked == true) ScrcpyMute.Attach();
            if (open && UsbSoundBox.IsChecked == true && Mirror.FindAdb(scrcpy) is { } adb)
            {
                var vol = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(5), "-d", "shell", "cmd", "media_session", "volume", "--stream", "3", "--get");
                if (Mirror.MediaVolumeIsZero(vol.Output))
                    MirrorStatus.Text = "The mirror is open, but your phone's media volume is at zero, so there's no sound. " +
                                        "Turn it up on the phone: it stays quiet there while the sound plays here.";
            }
        });
    }

    async void EnableTcpip_Click(object sender, RoutedEventArgs e)
    {
        var scrcpy = ScrcpyOrSay();
        if (scrcpy == null) return;
        var adb = Mirror.FindAdb(scrcpy);
        if (adb == null) { MirrorStatus.Text = "adb.exe wasn't found next to scrcpy. Reinstall scrcpy, or Browse to scrcpy.exe in its full folder."; return; }
        await Busy((DependencyObject)sender, async () =>
        {
            MirrorStatus.Text = "Switching the phone to Wi-Fi mode…";
            var r = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(15), "-d", "tcpip", "5555");
            MirrorStatus.Text = r.Started && r.Exited && r.Code == 0 && !r.Output.Contains("error", StringComparison.OrdinalIgnoreCase)
                ? "Wi-Fi mode is on until the phone restarts. Unplug the cable and press Mirror over Wi-Fi."
                : !r.Started ? "Windows could not start adb: " + r.Output
                : !r.Exited ? "The phone didn't answer over USB. Unlock it and allow USB debugging."
                : Mirror.Explain(r.Output);
        });
    }

    /// <summary>The phone's address from the box, or null (with the reason shown) when it isn't a plain IPv4 address.</summary>
    string? PhoneIpOrSay()
    {
        string ip = PhoneIpBox.Text.Trim();
        if (ip.Length == 0)
        {
            MirrorStatus.Text = "The phone's address is not known yet. Connect the phone first, or type it in.";
            PhoneIpBox.Focus();
            return null;
        }
        // the address can come from the phone, so it must be a plain IPv4 address and nothing
        // else: no spaces, quotes or extra flags can ride along into adb's or scrcpy's command line
        if (!InputCheck.IsIPv4(ip))
        {
            MirrorStatus.Text = "That isn't a valid phone address. It should look like 192.168.1.24.";
            PhoneIpBox.Focus();
            return null;
        }
        return ip;
    }

    /// <summary>One-time pairing with Android's Wireless debugging (Android 11 and newer).</summary>
    async void PairWireless_Click(object sender, RoutedEventArgs e)
    {
        string? ip = PhoneIpOrSay();
        if (ip == null) return;
        string port = PairPortBox.Text.Trim(), code = PairCodeBox.Text.Trim();
        if (!Mirror.ValidPairing(port, code))
        {
            MirrorStatus.Text = "Type the pairing port (just the number after the colon) and the 6-digit code from the phone's Pair device with pairing code screen.";
            return;
        }
        var scrcpy = ScrcpyOrSay();
        if (scrcpy == null) return;
        var adb = Mirror.FindAdb(scrcpy);
        if (adb == null) { MirrorStatus.Text = "adb.exe wasn't found next to scrcpy. Reinstall scrcpy."; return; }
        await Busy((Button)sender, async () =>
        {
            MirrorStatus.Text = "Pairing with the phone…";
            var r = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(20), "pair", ip + ":" + port, code);
            bool ok = r.Output.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase);
            PairCodeBox.Text = ""; // single use
            MirrorStatus.Text = ok ? "Paired. From now on, Mirror over Wi-Fi works whenever Wireless debugging is on."
                : !r.Started ? "Windows could not start adb: " + r.Output
                : !r.Exited ? "The phone didn't answer. Keep the pairing screen open on the phone and try again."
                : Mirror.Explain(r.Output);
        });
    }

    // ----------------------------------------------------------- Nyx's own mirroring over Wi-Fi

    PhoneMirror? _mirror;
    MirrorWindow? _mirrorWin;
    bool _phoneHasMirror;

    async void MirrorWifi_Click(object sender, RoutedEventArgs e) =>
        await Busy((Button)sender, async () => { if (!await TryScrcpyWifi()) await OfferMirror(); });

    // ----------------------------------------------------------- USB quality over Wi-Fi (scrcpy)

    System.Windows.Threading.DispatcherTimer? _wifiAdbTimer;
    bool _arming;
    readonly HashSet<string> _armed = new(); // checked since they were plugged in

    void WifiAdb_Click(object sender, RoutedEventArgs e)
    {
        AppPrefs.Set("wifiAdb", WifiAdbBox.IsChecked == true);
        _armed.Clear();
        if (WifiAdbBox.IsChecked == true) _ = ArmWifiAdb();
    }

    /// <summary>With the phone on USB: turns on adb over Wi-Fi (port 5555) if it's off. Lasts until the phone restarts.</summary>
    async Task ArmWifiAdb()
    {
        if (_arming || WifiAdbBox.IsChecked != true || _callState != "idle") return; // (a call's sound may hang on it)
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (adb == null) return;
        _arming = true;
        try
        {
            var list = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "devices");
            _armed.IntersectWith(Mirror.UsbSerials(list.Output));
            if (await LinkedUsbAsync(adb, list.Output) is not { } usb) return;
            _ = UnlockControl(adb, usb, say: false);
            if (_armed.Contains(usb)) return;
            var port = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "-s", usb, "shell", "getprop", "service.adb.tcp.port");
            if (port.Output.Trim() == "5555") { _armed.Add(usb); return; }
            // switching restarts the phone's debugging service, which would cut a mirror running over USB
            if (Mirror.AnyOpen()) return;
            var r = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(15), "-s", usb, "tcpip", "5555");
            bool ok = r.Exited && r.Code == 0 && !r.Output.Contains("error", StringComparison.OrdinalIgnoreCase);
            if (ok) _armed.Add(usb);
            Diag.Log("wifi adb: " + (ok ? "on" : "failed: " + r.Output.Trim()));
        }
        catch (Exception ex) { Diag.Log("wifi adb: " + ex.Message); }
        finally { _arming = false; }
    }

    /// <summary>Opens scrcpy over Wi-Fi when the phone's Wi-Fi debugging is on; false = use Nyx's own mirror.</summary>
    async Task<bool> TryScrcpyWifi()
    {
        if (WifiAdbBox.IsChecked != true) return false;
        string ip = PhoneIpBox.Text.Trim();
        if (!InputCheck.IsIPv4(ip)) return false;
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (scrcpy == null || adb == null) return false;
        if (MirrorIsOpen()) return true;
        string target = ip + ":5555";
        MirrorStatus.Text = "Connecting over Wi-Fi…";
        var c = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "connect", target);
        if (!Mirror.Connected(c.Output))
        {
            Diag.Log("mirror: scrcpy wifi not available (" + c.Output.Trim() + ")");
            await Mirror.RunAsync(adb, TimeSpan.FromSeconds(4), "disconnect", target);
            return false;
        }
        var args = new List<string> { "-s", target, "--window-title", "Nyx", "--video-bit-rate=16M" };
        if (MirrorSoundBox.IsChecked != true) args.Add("--no-audio");
        // Wi-Fi delivers sound in bursts; scrcpy suggests a bigger buffer than its 50 ms default
        // for wireless links (sound plays about a tenth of a second behind the picture)
        else args.Add("--audio-buffer=150");
        var r = await Mirror.RunAsync(scrcpy, TimeSpan.FromSeconds(6), args.ToArray());
        bool open = r.Started && (!r.Exited || r.Code == 0);
        if (r.Output.Contains("audio", StringComparison.OrdinalIgnoreCase) && r.Output.Contains("ERROR", StringComparison.Ordinal))
            Diag.Log("mirror: scrcpy sound problem: " + string.Join(" | ", r.Output.Split('\n').Where(l => l.Contains("ERROR") || l.Contains("WARN")).Take(4)).Trim());
        MirrorStatus.Text = open ? "The mirror is open in its own window (USB quality, over Wi-Fi)." : Mirror.Explain(r.Output);
        if (open) await UnlockControl(adb, target, say: true);
        if (open && MirrorSoundBox.IsChecked == true) ScrcpyMute.Attach(); // scrcpy has no mute button of its own
        // scrcpy records the phone's sound after its volume: a muted phone sends silence
        if (open && MirrorSoundBox.IsChecked == true)
        {
            var vol = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(5), "-s", target, "shell", "cmd", "media_session", "volume", "--stream", "3", "--get");
            if (Mirror.MediaVolumeIsZero(vol.Output))
            {
                MirrorStatus.Text = "The mirror is open, but your phone's media volume is at zero, so there's no sound. " +
                                    "Turn it up on the phone: it stays quiet there while the sound plays here.";
                ToastWindow.Show("No sound: phone volume is at zero", "Turn up the media volume on your phone. It stays quiet there while mirroring.");
            }
        }
        Diag.Log("mirror: scrcpy over wifi " + (open ? "open" : "failed"));
        return open;
    }

    /// <summary>
    /// Payment apps refuse to run while Nyx's laptop-control (accessibility) service is on. One
    /// adb grant lets the phone switch it on only while mirroring and off right after.
    /// </summary>
    async void PayFix_Click(object sender, RoutedEventArgs e)
    {
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (adb == null) { MirrorStatus.Text = "This needs scrcpy's adb: press Download scrcpy above, or Browse to your scrcpy.exe."; return; }
        await Busy((Button)sender, async () =>
        {
            MirrorStatus.Text = "Allowing it over USB…";
            var list = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "devices");
            if (await LinkedUsbAsync(adb, list.Output) is not { } serial)
            {
                MirrorStatus.Text = Mirror.UsbSerials(list.Output).Any() ? Mirror.TooMany : Mirror.KnownProblem(list.Output) ?? "Plug the phone in by USB with USB debugging on (and tap Allow on the phone), then press this again.";
                return;
            }
            var problem = await Mirror.UnlockControlAsync(adb, serial);
            Diag.Log("payfix: " + (problem ?? "granted"));
            if (problem != null) { MirrorStatus.Text = problem; return; }
            lock (_controlDone) _controlDone.Add(serial);
            MirrorStatus.Text = "Done. Laptop control now switches on only while you mirror, so payment apps work the rest of the time.";
            await _client.TrySendAsync(new JsonObject { ["t"] = "control_auto" }); // turn it off right now
        });
    }

    /// <summary>
    /// Android's own switch that lets Nyx share the screen without the "Start?" question
    /// (appops PROJECT_MEDIA), set over USB with adb. Pressing it again puts the question back.
    /// </summary>
    async void NoAsk_Click(object sender, RoutedEventArgs e) => await Busy((Button)sender, NoAsk);

    const string AskAgain = "Ask on the phone again";

    async Task NoAsk()
    {
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (adb == null) { MirrorStatus.Text = "This needs scrcpy's adb: press Download scrcpy above, or Browse to your scrcpy.exe."; return; }
        const string pkg = "com.amak.phonebridge";
        MirrorStatus.Text = "Checking the phone over USB…";
        var now = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(10), "-d", "shell", "appops", "get", pkg, "PROJECT_MEDIA");
        if (!now.Started || !now.Exited || now.Code != 0)
        {
            MirrorStatus.Text = Mirror.KnownProblem(now.Output) ?? "Plug the phone in by USB with USB debugging on (and tap Allow on the phone), then press this again.";
            return;
        }
        bool allowed = NoAskBtn.Content as string == AskAgain; // does what it says, whatever the phone is set to by now
        var r = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(10), "-d", "shell", "appops", "set", pkg, "PROJECT_MEDIA", allowed ? "default" : "allow");
        bool ok = r.Started && r.Exited && r.Code == 0 && !r.Output.Contains("Exception") && !r.Output.Contains("rror");
        MirrorStatus.Text = !ok ? Mirror.Explain(r.Output)
            : allowed ? "Done: the phone asks Start? again each time."
            : "Done: Mirror over Wi-Fi now starts without a question on the phone. Press again to undo.";
        if (ok) NoAskBtn.Content = allowed ? "Stop asking on the phone" : AskAgain;
        Diag.Log("mirror: no-ask " + (ok ? (allowed ? "off" : "on") : "failed"));
    }

    void MirrorAdvanced_Click(object sender, RoutedEventArgs e) => ShowMirrorAdvanced(MirrorAdvanced.Visibility != Visibility.Visible);

    void ShowMirrorAdvanced(bool open)
    {
        MirrorAdvanced.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        MirrorAdvancedBtn.Content = open ? "Hide advanced options" : "Advanced options (for developer options)";
        AppPrefs.Set("mirrorAdvanced", open);
    }

    void AutoReconnect_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("autoReconnect", AutoReconnect.IsChecked == true);
    void MirrorSound_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("mirrorSound", MirrorSoundBox.IsChecked == true);
    void UsbSound_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("usbSound", UsbSoundBox.IsChecked == true);

    /// <summary>The phone's question goes away after a minute. If nobody answered it, say so instead of "Starting…" for good.</summary>
    async void GiveUp(TextBlock line, string button)
    {
        string asked = line.Text;
        int ask = _asks[line] = _asks.GetValueOrDefault(line) + 1;
        await Task.Delay(TimeSpan.FromSeconds(61));
        if (!_closing && _asks[line] == ask && line.Text == asked) line.Text = "Nobody answered on the phone. Press " + button + " again, then tap Nyx's notification there.";
    }

    readonly Dictionary<TextBlock, int> _asks = new(); // how often each was asked: a new question has its own minute

    DateTime _mirrorAsked = DateTime.MinValue;

    async Task OfferMirror()
    {
        if (_mirrorWin != null) { _mirrorWin.Activate(); return; }
        // a second request while the phone still shows the first question would put up a second
        // "Start?", and answering it would end the mirror the first one started
        if (DateTime.UtcNow - _mirrorAsked < TimeSpan.FromSeconds(60) && _mirror?.Running != true)
        {
            MirrorStatus.Text = "Your phone is already asking: tap Start there.";
            return;
        }
        string? problem =
            !_client.IsConnected ? "Connect your phone first."
            : _client.Kind == "Bluetooth" ? "Mirroring needs the Wi-Fi link (or use Mirror over USB)."
            : !_phoneHasMirror ? "Update Nyx on your phone: this version can't show its screen over Wi-Fi yet."
            : !InputCheck.IsIPv4(PhoneIpBox.Text.Trim()) ? "The phone's Wi-Fi address isn't known yet. Reconnect the phone."
            : null;
        if (problem != null) { MirrorStatus.Text = problem; return; }
        // Android lets the phone share one thing at a time: a mirror would silently end "Play phone
        // audio". So that sharing stops here, and the mirror brings the sound along instead.
        bool hadSound = _audio?.Running == true;
        if (hadSound)
        {
            _audio!.Stop();
            await _client.TrySendAsync(new JsonObject { ["t"] = "audio_stop" });
            RefreshAudio();
        }
        _mirror?.Dispose();
        _mirror = new PhoneMirror();
        var offer = new JsonObject { ["t"] = "mirror_offer", ["key"] = Convert.ToBase64String(_mirror.Key) };
        // smooth video when this PC can decode it (the phone falls back to pictures if it can't encode)
        if (H264Decoder.Available)
        {
            offer["h264"] = true;
            // about twice the window's height in pixels: sharp, and half the work of the phone's full size
            offer["size"] = 1600;
            offer["fps"] = 120; // the phone sends as many as its encoder manages (up to this)
        }
        // with sound: the same sharing session also brings the phone's audio here
        // (not while everything that plays here goes to the phone, Nyx itself included: it would go round in circles)
        if (!WouldEcho && (MirrorSoundBox.IsChecked == true || hadSound) && _phoneHasAudio)
        {
            _audio?.Dispose();
            _audio = new PhoneAudio();
            offer["audioKey"] = Convert.ToBase64String(_audio.Key);
        }
        MirrorStatus.Text = "Tap Start on your phone.";
        _mirrorAsked = DateTime.UtcNow;
        GiveUp(MirrorStatus, "Mirror over Wi-Fi");
        await _client.SendAsync(offer);
    }

    async Task StartMirror(int port, bool canControl)
    {
        var mirror = _mirror;
        string ip = PhoneIpBox.Text.Trim();
        if (mirror == null || mirror.Running || port is <= 0 or > 65535 || !InputCheck.IsIPv4(ip)) return;
        var win = _mirrorWin = new MirrorWindow(msg => _client.TrySendAsync(msg), canControl);
        win.Closed += async (_, _) =>
        {
            _mirrorWin = null;
            mirror.Stop();
            _audio?.Stop(); // its sound goes with it
            RefreshAudio();
            await _client.TrySendAsync(new JsonObject { ["t"] = "mirror_stop" });
        };
        // newest frame only: if the window falls behind, old frames are skipped, never queued up
        System.Windows.Media.Imaging.BitmapSource? next = null;
        mirror.Frame += f =>
        {
            if (Interlocked.Exchange(ref next, f) != null) return; // one is already on its way
            Dispatcher.BeginInvoke(() => { var latest = Interlocked.Exchange(ref next, null); if (latest != null) win.Show(latest); });
        };
        // video pictures: same idea, the newest one only
        (byte[] px, int w, int h)? nextPx = null;
        object pxGate = new();
        mirror.Picture += (px, w, h) =>
        {
            bool post;
            lock (pxGate) { post = nextPx == null; nextPx = (px, w, h); }
            if (!post) return;
            Dispatcher.BeginInvoke(() =>
            {
                (byte[] px, int w, int h)? pic;
                lock (pxGate) { pic = nextPx; nextPx = null; }
                if (pic is { } p) win.ShowPixels(p.px, p.w, p.h);
            });
        };
        Diag.Log("mirror: " + mirror.Codec);
        if (_audio != null) _audio.Volume = win.Sound.Level;
        win.Sound.Changed += () =>
        {
            if (_audio is not { } sound) return;
            sound.Volume = win.Sound.Level;
            if (sound.Muted == win.Sound.Muted) return;
            sound.Muted = win.Sound.Muted; // muted here = the phone plays it itself again
            _ = _client.TrySendAsync(new JsonObject { ["t"] = "audio_here", ["laptop"] = !sound.Muted });
        };
        if (_audio?.Running == true) win.ShowSound(true); // the sound got here first
        mirror.Ended += () => Dispatcher.BeginInvoke(() =>
        {
            Diag.Log("mirror: ended");
            if (mirror.Problem is { } why) MirrorStatus.Text = why + " Or plug the phone in and use Mirror over USB.";
            // (unless the phone has said why already)
            else if (MirrorStatus.Text.StartsWith("Mirroring. ") || MirrorStatus.Text.StartsWith("Mirroring (") || MirrorStatus.Text.StartsWith("Opening ")) MirrorStatus.Text = "Mirroring stopped.";
            if (_mirrorWin == win) win.Close();
        });
        mirror.Began += () => Dispatcher.BeginInvoke(() => MirrorStatus.Text = canControl || win.Control
            ? "Mirroring. Click to tap, drag to swipe, wheel to scroll, right-click for Back."
            : "Mirroring (view only). To control the phone from here: " + MirrorWindow.NoControl);
        win.Show();
        MirrorStatus.Text = "Opening your phone's screen…";
        Diag.Log("mirror: started");
        await mirror.RunAsync(ip, port);
    }

    /// <summary>scrcpy over Wi-Fi (Wireless debugging): sharper and full control, but needs developer options.</summary>
    async void ScrcpyWifi_Click(object sender, RoutedEventArgs e)
    {
        string? ip = PhoneIpOrSay();
        if (ip == null) return;
        var scrcpy = ScrcpyOrSay();
        if (scrcpy == null) return;
        var adb = Mirror.FindAdb(scrcpy);
        await Busy((Button)sender, async () =>
        {
            if (MirrorIsOpen()) return;
            // Wireless debugging (Android 11+): its port changes every time, so ask the network for it
            string? target = null;
            if (adb != null)
            {
                MirrorStatus.Text = "Looking for the phone on Wi-Fi…";
                for (int i = 0; i < 3 && target == null; i++)
                {
                    var services = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(8), "mdns", "services");
                    target = Mirror.FindWirelessPort(services.Output, ip);
                    if (target == null) await Task.Delay(1500);
                }
                if (target != null)
                {
                    var c = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(10), "connect", target);
                    if (!c.Output.Contains("connected to", StringComparison.OrdinalIgnoreCase))
                    {
                        MirrorStatus.Text = c.Output.Contains("failed to authenticate", StringComparison.OrdinalIgnoreCase)
                            ? "This laptop isn't paired with the phone's Wireless debugging yet. Pair once below."
                            : Mirror.Explain(c.Output);
                        return;
                    }
                }
            }
            MirrorStatus.Text = "Opening the mirror over Wi-Fi…";
            var r = target != null
                ? await Mirror.RunAsync(scrcpy, TimeSpan.FromSeconds(10), "-s", target, "--window-title", "Nyx")
                // older phones: the classic port the cable switched on
                : await Mirror.RunAsync(scrcpy, TimeSpan.FromSeconds(10), "--tcpip=" + ip + ":5555", "--window-title", "Nyx");
            bool open = r.Started && (!r.Exited || r.Code == 0);
            MirrorStatus.Text = !r.Started ? "Windows could not start scrcpy: " + r.Output
                : open ? "The mirror is open in its own window."
                : Mirror.KnownProblem(r.Output) is string known ? known
                : target == null ? "Couldn't find the phone on Wi-Fi. On the phone, turn on Developer options > Wireless debugging (and pair once below), then try again."
                : Mirror.Explain(r.Output);
            if (open) ScrcpyMute.Attach();
            if (adb != null && target != null && open) await UnlockControl(adb, target, say: true);
        });
    }

    // ------------------------------------------------------------------- demo

    /// <summary>
    /// "dotnet run -- --demo" fills the app with made-up sample data, so the interface
    /// can be looked over before a phone is set up. Nothing is sent anywhere, and the
    /// phone tile says it is sample data.
    /// </summary>
    void LoadDemo()
    {
        long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        long Min(int minutes) => now - minutes * 60_000L;

        JsonObject Contact(string name, string number) => new() { ["name"] = name, ["number"] = number };
        JsonObject Sms(string address, string body, int minutesAgo, bool inbox) => new()
        {
            ["address"] = address, ["body"] = body, ["time"] = Min(minutesAgo), ["inbox"] = inbox
        };
        JsonObject Notif(string id, string app, string title, string text, int minutesAgo) => new()
        {
            ["t"] = "notif", ["id"] = id, ["app"] = app, ["title"] = title, ["text"] = text, ["time"] = Min(minutesAgo)
        };

        OnMessage(new JsonObject
        {
            ["t"] = "contacts",
            ["items"] = new JsonArray(
                Contact("Meera Iyer", "+91 55501 00101"),
                Contact("Rohan Kulkarni", "+91 55501 00102"),
                Contact("Landlord", "+91 55501 00103"),
                Contact("Mum", "+91 55501 00104"),
                Contact("Pizza Corner", "+91 55501 00105"),
                Contact("Dr. Shah's clinic", "+91 55501 00106"))
        });
        OnMessage(new JsonObject
        {
            ["t"] = "sms_list",
            ["items"] = new JsonArray(
                Sms("+91 55501 00104", "Call when you are free, it is about Sunday", 6, true),
                Sms("+91 55501 00104", "Yes, Saturday evening. Train gets in at 7.", 50, false),
                Sms("+91 55501 00104", "Are you coming home this weekend?", 55, true),
                Sms("+91 55501 00102", "Works. Bring the breadboard.", 64, true),
                Sms("+91 55501 00102", "Lab at 3 instead of 2?", 69, false),
                Sms("+91 55501 00101", "Sent you 450 for lunch", 190, true),
                Sms("+91 55501 00103", "Paid, thanks.", 1500, false),
                Sms("+91 55501 00103", "Reminder: rent is due on the 5th.", 1560, true))
        });
        foreach (var c in _convs.Take(2))
            if (!ReferenceEquals(ConvList.SelectedItem, c)) c.Unread = 1;
        RefreshEmptyStates();

        var feed = new (string App, string Title, string Text, int Ago)[]
        {
            ("Gmail", "Timetable updated", "Thursday's lecture moves to room 204.", 655),
            ("Swiggy", "Order delivered", "Enjoy your meal.", 540),
            ("Calendar", "Standup in 10 minutes", "Library, group room 3.", 470),
            ("WhatsApp", "Lab group", "Rohan: who has the oscilloscope probes?", 300),
            ("Google Pay", "Rs 450 received", "From Meera Iyer.", 190),
            ("Instagram", "meera.iyer liked your photo", "", 150),
            ("Gmail", "Your parcel is out for delivery", "Expected today by 6 pm.\n\nYour order has left the Pune hub and is with the delivery partner. Someone needs to be at home to take it.\n\nOrder summary\n1 x USB-C cable, 2 m\n1 x Breadboard, 830 points\n2 x Jumper wire set\n\nTotal paid: Rs 1,245. Not at home? Pick another day or a pickup point until 2 pm.", 95),
            ("WhatsApp", "Mum", "Call when you are free", 40),
            ("Calendar", "Project review in 30 minutes", "Seminar hall, second floor.", 12),
            ("WhatsApp", "Lab group", "Priya: I have two, bringing them.", 2),
        };
        for (int i = 0; i < feed.Length; i++)
            OnMessage(Notif("demo-" + i, feed[i].App, feed[i].Title, feed[i].Text, feed[i].Ago));

        JsonObject Wa(string chat, string name, bool group, params (string Sender, string Text, int Ago, bool Me)[] msgs) => new()
        {
            ["t"] = "wa_chat", ["chat"] = chat, ["name"] = name, ["group"] = group, ["canReply"] = true,
            ["messages"] = new JsonArray(msgs.Select(x => (JsonNode)new JsonObject
            {
                ["text"] = x.Text, ["time"] = Min(x.Ago), ["sender"] = x.Sender, ["me"] = x.Me
            }).ToArray())
        };
        OnMessage(Wa("wa-lab", "Lab group", true,
            ("Rohan", "who has the oscilloscope probes?", 18, false),
            ("Priya", "I have two, bringing them", 9, false),
            ("", "Great, see you at 3", 7, true),
            ("Rohan", "Room 204 right?", 2, false)));
        OnMessage(Wa("wa-mum", "Mum", false,
            ("Mum", "Did you eat?", 45, false),
            ("", "Yes, at the canteen", 40, true),
            ("Mum", "Call when you are free", 6, false)));
        SetConn("on", "Sample phone", "Demo mode: this is made-up sample data and nothing is sent.");
        PhoneIpBox.Text = "192.168.1.24";
        ShowStatus(new JsonObject { ["battery"] = 42, ["charging"] = false, ["signal"] = 3, ["wifi"] = true, ["bt"] = true });
        ShowWallpaper("", "#E8573A");
        LoadDemoExtras();
    }
}
