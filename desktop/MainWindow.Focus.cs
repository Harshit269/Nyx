using System.Text.Json.Nodes;
using System.Windows;

namespace PhoneBridge;

/// <summary>Focus: nothing from the phone pops up for a while (see <see cref="FocusState"/>).</summary>
public partial class MainWindow
{
    readonly FocusState _focus = new();
    bool _focusWas;
    System.Windows.Threading.DispatcherTimer? _focusTimer;

    void InitFocus()
    {
        _focus.FollowPhone = AppPrefs.Get("focusFollowPhone", true);
        FocusFollowBox.IsChecked = _focus.FollowPhone;
        _focus.Restore(AppPrefs.GetText("focusUntil", ""));
        _focusWas = _focus.On;
        RefreshFocusQuick();
        // runs out by itself: look every few seconds (cheap, and only while it's on)
        _focusTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _focusTimer.Tick += (_, _) => { if (_focus.On) RefreshFocus(); else if (_focusWas) FocusChanged(); else TellFocusSummary(); }; // (saved, and told to the phone, only when it changes)
        FocusChanged();
    }

    /// <summary>Something from the phone would pop up now: true when Focus holds it back instead.</summary>
    bool HeldForFocus(string app)
    {
        if (!_focus.On) return false;
        _focus.Hold(app);
        Diag.Log("focus: held a pop-up from " + app); // the app only, never the text
        RefreshFocus();
        return true;
    }

    public void StartFocus(TimeSpan? span)
    {
        _focus.Start(span);
        FocusChanged();
    }

    public void EndFocus()
    {
        _focus.End();
        FocusChanged();
    }

    /// <summary>After any change (or time passing): saves it, updates every place it shows, tells the phone.</summary>
    void FocusChanged()
    {
        bool on = _focus.On;
        AppPrefs.SetText("focusUntil", _focus.Saved);
        if (_focusWas != on) Diag.Log("focus: " + (on ? "on (" + _focus.Label() + ")" : "off"));
        if (_focusWas && !on)
            _summaryWaits = true;
        if (_focusWas != on || on) SendFocus();
        _focusWas = on;
        TellFocusSummary();
        if (_focusTimer != null) _focusTimer.IsEnabled = on || _summaryWaits;
        DropTrayMenu(); // its first line follows Focus
        RefreshFocus();
    }

    bool _summaryWaits;

    /// <summary>Focus is over: one pop-up with what came in, instead of each of them. After the game, if there's one on.</summary>
    void TellFocusSummary()
    {
        if (_focus.On || (_summaryWaits && !Quiet.PopUpsAllowed())) return;
        if (_summaryWaits && _focus.TakeSummary() is { } sum)
            ToastWindow.Show(sum.Title, sum.Body, () => Dispatcher.InvokeAsync(() => ShowFromTray(PageNotifications)), 10, "Focus");
        _summaryWaits = false;
        if (_focusTimer != null) _focusTimer.IsEnabled = false;
    }

    /// <summary>Button, bar, tray tip.</summary>
    void RefreshFocus()
    {
        bool on = _focus.On;
        FocusBtnText.Text = on ? "End focus" : "Focus";
        FocusBar.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on)
        {
            FocusBarTitle.Text = _focus.Label();
            var parts = new List<string>();
            if (_focus.Left() is { Length: > 0 } left) parts.Add(left);
            int held = _focus.HeldCount;
            parts.Add(held == 0 ? "Nothing has come in yet" : held == 1 ? "1 pop-up held back" : held + " pop-ups held back");
            parts.Add("calls still come through");
            FocusBarSub.Text = string.Join(" · ", parts);
            FocusBarEnd.Visibility = _focus.ByPhone ? Visibility.Collapsed : Visibility.Visible;
            FocusBarSub.Text += _focus.ByPhone ? " · ends when your phone leaves Do Not Disturb" : "";
        }
        _tray?.SetTip(on ? "Nyx · " + _focus.Label() : "Nyx");
        FocusSettingsState.Text = !on ? "Off. Nothing held back." : _focus.Label() + (_focus.Left() is { Length: > 0 } l ? " · " + l : "") + " · " + _focus.HeldCount + " held back";
        FocusSettingsBtn.Content = on && !_focus.ByPhone ? "End focus" : "Start focus…";
    }

    /// <summary>Tells the phone (its tile and Home show it).</summary>
    void SendFocus()
    {
        if (!_client.IsConnected) return;
        var o = new JsonObject { ["t"] = "focus", ["on"] = _focus.On, ["byPhone"] = _focus.ByPhone, ["held"] = _focus.HeldCount, ["follow"] = _focus.FollowPhone };
        if (_focus.Until is { } u) o["until"] = new DateTimeOffset(u).ToUnixTimeMilliseconds();
        _ = _client.TrySendAsync(o);
    }

    /// <summary>Focus messages from the phone. True when it was one.</summary>
    bool FocusMessage(string t, JsonObject m)
    {
        switch (t)
        {
            case "focus_set": // the phone's tile or Home button
                if (!ShotsTrusted) return true;
                if (!B(m, "on")) EndFocus();
                else StartFocus(m["mins"] is JsonNode n && int.TryParse(n.ToString(), out int mins) && mins > 0 ? TimeSpan.FromMinutes(Math.Min(mins, 24 * 60)) : null);
                return true;
            case "phone_dnd": // the phone went into (or out of) Do Not Disturb
                _focus.SetPhoneDnd(B(m, "on"));
                FocusChanged();
                return true;
            case "focus_follow": // the phone's Settings: quiet with its Do Not Disturb, or not
                if (!ShotsTrusted) return true;
                FocusFollowBox.IsChecked = B(m, "on");
                FocusFollow_Click(this, new RoutedEventArgs());
                SendFocus(); // the phone's switch shows the change even when Focus stays off
                return true;
            case "get_focus":
                SendFocus();
                return true;
        }
        return false;
    }

    void FocusPhoneGone()
    {
        if (!_focus.PhoneDnd) return;
        _focus.SetPhoneDnd(false); // we can't know any more; it comes back with the next link
        FocusChanged();
    }

    void Focus_Click(object sender, RoutedEventArgs e)
    {
        if (_focus.On && !_focus.ByPhone) { EndFocus(); return; }
        OpenFocusPicker();
    }

    /// <summary>The dial: any length, or until you end it (and End, while it's on).</summary>
    public void OpenFocusPicker()
    {
        string? now = !_focus.On ? null : _focus.ByPhone ? "On now, with your phone's Do Not Disturb" : _focus.Until is { } u ? "On until " + u.ToString("t") : "On until you end it";
        new FocusPicker(FocusQuick(0), m => StartFocus(m > 0 ? TimeSpan.FromMinutes(m) : null), onNow: now,
            end: _focus.On && !_focus.ByPhone ? EndFocus : null).Show();
    }

    /// <summary>The two quick lengths (tray panel and Settings): yours to change, 30 minutes and an hour to start with.</summary>
    public static int FocusQuick(int which)
    {
        int fallback = which == 0 ? 30 : 60;
        return int.TryParse(AppPrefs.GetText(which == 0 ? "focusA" : "focusB", ""), out int m) && m is >= FocusDialControl.Step and <= FocusDialControl.Max
            ? FocusDialControl.Snap(m) : fallback;
    }

    void EditFocusQuick(int which) =>
        new FocusPicker(FocusQuick(which), m =>
        {
            AppPrefs.SetText(which == 0 ? "focusA" : "focusB", m.ToString());
            RefreshFocusQuick();
            DropTrayMenu();
        }, editing: "Quick length " + (which + 1)).Show();

    void FocusQuick1_Click(object sender, RoutedEventArgs e) => EditFocusQuick(0);
    void FocusQuick2_Click(object sender, RoutedEventArgs e) => EditFocusQuick(1);

    void RefreshFocusQuick()
    {
        FocusQuick1Btn.Content = FocusDialControl.Label(FocusQuick(0));
        FocusQuick2Btn.Content = FocusDialControl.Label(FocusQuick(1));
    }

    void FocusEnd_Click(object sender, RoutedEventArgs e) => EndFocus();

    void FocusSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_focus.On && !_focus.ByPhone) EndFocus();
        else OpenFocusPicker();
    }

    void FocusFollow_Click(object sender, RoutedEventArgs e)
    {
        _focus.FollowPhone = FocusFollowBox.IsChecked == true;
        AppPrefs.Set("focusFollowPhone", _focus.FollowPhone);
        FocusChanged();
    }

    /// <summary>For the tray panel.</summary>
    public FocusState FocusNow => _focus;
}
