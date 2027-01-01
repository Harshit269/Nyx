using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Effects;

namespace PhoneBridge;

/// <summary>
/// What pops up and what only lands in the list: quiet apps and people, floods, and what the
/// phone itself shows without a sound (see <see cref="QuietList"/>, <see cref="FloodGuard"/>).
/// </summary>
public partial class MainWindow
{
    QuietList _quietList = new();
    readonly FloodGuard _flood = new();
    readonly ObservableCollection<QuietChatRow> _quietRows = new();
    System.Windows.Threading.DispatcherTimer? _quietTimer;
    Popup? _quietPopup;

    void InitQuiet()
    {
        _quietList = QuietList.Parse(AppPrefs.GetText("quiet", ""));
        CalmFloodsBox.IsChecked = AppPrefs.Get("calmFloods", true);
        FollowSilentBox.IsChecked = AppPrefs.Get("followSilent", true);
        QuietChatList.ItemsSource = _quietRows;
        ToastWindow.QuietNow = _quietList;
        ToastWindow.OnQuiet = (from, app, span) => SetQuiet(from, app, span);
        ToastWindow.OnWake = WakeQuiet;
        // an hour's quiet runs out by itself: look again when the next one ends
        _quietTimer = new System.Windows.Threading.DispatcherTimer();
        _quietTimer.Tick += (_, _) => RefreshQuiet();
        RefreshQuiet();
    }

    /// <summary>True when this one stays off the screen because you, or the phone, keep it quiet.</summary>
    bool KeptQuiet(PopSource from, string app)
    {
        if (_quietList.Holds(from, DateTime.UtcNow) == null) return false;
        Diag.Log("quiet: no pop-up for " + app); // the app only, never who or what
        return true;
    }

    /// <summary>One pop-up from the phone, unless its chat or app is flooding.</summary>
    void PopUp(PopSource from, string title, string text, string app)
    {
        if (Quiet.HeldFor() is { Length: > 0 } why) { Diag.Log("pop-up held: " + why); return; } // (before the flood guard: it counts what popped up)
        var answer = CalmFloodsBox.IsChecked == true ? _flood.Ask(from.Key, DateTime.UtcNow) : FloodGuard.Answer.Show;
        if (answer == FloodGuard.Answer.Hold) return;
        if (answer == FloodGuard.Answer.Show)
        {
            ToastWindow.Show(title, text, from: app, personal: true, source: from);
            return;
        }
        Diag.Log("flood: calming " + app);
        ToastWindow.Gone(title, app);
        ToastWindow.Show(PopRules.FloodTitle(from), PopRules.FloodBody(from), seconds: 10, from: app, personal: true, source: from, actions: new (string, Action)[]
        {
            ("Quiet for an hour", () => SetQuiet(from, from.Chat.Length == 0, TimeSpan.FromHours(1))),
            ("Keep showing", () => _flood.Free(from.Key, DateTime.UtcNow.AddHours(1)))
        });
    }

    /// <summary>No pop-ups from this app or chat, for a while or always (null).</summary>
    void SetQuiet(PopSource from, bool wholeApp, TimeSpan? span)
    {
        DateTime? until = span is { } s ? DateTime.UtcNow + s : null;
        if (wholeApp || from.Chat.Length == 0) _quietList.SetApp(from, until); else _quietList.SetChat(from, until);
        QuietChanged();
    }

    void WakeQuiet(string key)
    {
        if (_quietList.Remove(key)) QuietChanged();
    }

    void QuietChanged()
    {
        AppPrefs.SetText("quiet", _quietList.Save());
        RefreshQuiet();
    }

    /// <summary>Settings, the cards' bells and the app rows follow the list; the ones whose time is up go.</summary>
    void RefreshQuiet()
    {
        var now = DateTime.UtcNow;
        if (_quietList.Prune(now)) AppPrefs.SetText("quiet", _quietList.Save());
        foreach (var n in _notifs) n.Quiet = _quietList.Holds(PopSource.Of(n), now) != null;
        foreach (var r in _appRows) SetLevel(r);

        // rebuilt only when it changed: a list made anew under a screen reader loses its place
        var rows = _quietList.Chats(now).Select(e => new QuietChatRow(e.Key, e.Name, (e.App.Length > 0 ? e.App + " · " : "") + QuietList.Say(e.Until, DateTime.Now))).ToList();
        if (!rows.Select(r => (r.Key, r.Sub)).SequenceEqual(_quietRows.Select(r => (r.Key, r.Sub))))
        {
            _quietRows.Clear();
            foreach (var row in rows) _quietRows.Add(row);
        }
        QuietChatsHead.Visibility = QuietChatList.Visibility = _quietRows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshNotifAppsText();

        _quietTimer?.Stop();
        if (_quietTimer != null && _quietList.NextEnd is { } next)
        {
            // (at most an hour ahead: the laptop may sleep or change its clock)
            var wait = next - now;
            _quietTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(wait.TotalSeconds + 1, 1, 3600));
            _quietTimer.Start();
        }
    }

    /// <summary>An app's row: Off (stays on the phone), Quiet, or Pop up.</summary>
    void SetLevel(NotifAppRow r)
    {
        var quiet = _quietList.Find(PopSource.ForApp(r.Pkg, r.Name).AppKey, DateTime.UtcNow);
        r.Level = NotifApps.IsMuted(r.Pkg) ? NotifLevel.Off : quiet != null ? NotifLevel.Quiet : NotifLevel.PopUp;
        r.Note = r.Level == NotifLevel.Quiet && quiet!.Until is { } u ? QuietList.Until(u, DateTime.Now) : "";
    }

    void QuietWake_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is QuietChatRow r) WakeQuiet(r.Key);
    }

    void CalmFloods_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("calmFloods", CalmFloodsBox.IsChecked == true);

    void FollowSilent_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("followSilent", FollowSilentBox.IsChecked == true);

    /// <summary>The bell on a notification's card: who to keep off the screen, and for how long.</summary>
    void NotifQuiet_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not Button { DataContext: NotifItem n } btn) return;
        var from = PopSource.Of(n);
        _quietPopup?.SetCurrentValue(Popup.IsOpenProperty, false);
        var card = new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(16, 13, 10, 13), Margin = new Thickness(14), Width = 330,
                                Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Opacity = 0.35, Direction = 270 } };
        card.SetResourceReference(Border.BackgroundProperty, "Tile");
        card.SetResourceReference(Border.BorderBrushProperty, "Line");
        var pop = new Popup { PlacementTarget = btn, Placement = PlacementMode.Bottom, HorizontalOffset = -300, VerticalOffset = -8, StaysOpen = false, AllowsTransparency = true, Child = card,
                              PopupAnimation = Theme.Motion ? PopupAnimation.Fade : PopupAnimation.None };
        card.Child = QuietChooser.Build(from, _quietList,
            (app, span) => { pop.IsOpen = false; SetQuiet(from, app, span); },
            key => { pop.IsOpen = false; WakeQuiet(key); });
        _quietPopup = pop;
        pop.IsOpen = true;
    }
}

/// <summary>A quiet person or group in Settings. (Not a record: two rows are never "the same", or Windows mixes up their buttons.)</summary>
public sealed class QuietChatRow(string key, string name, string sub)
{
    public string Key { get; } = key;
    public string Name { get; } = name;
    public string Sub { get; } = sub;
    public string WakeName => "Show pop-ups from " + Name + " again";
    public override string ToString() => Name + ", " + Sub;
}
