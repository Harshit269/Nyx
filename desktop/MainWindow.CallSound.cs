using System.Diagnostics;
using System.Text.Json.Nodes;
using System.Windows;
using Windows.Devices.Radios;

namespace PhoneBridge;

/// <summary>Talking through this laptop: the switch, its words, and the buttons while a call is on (see <see cref="CallSound"/>).</summary>
public partial class MainWindow
{
    readonly CallSound _callSound; // (made in the constructor)
    readonly CallRoute _callRoute = new();
    bool _callSoundBusy, _laptopBtOff;
    bool? _callMoving; // where the sound is on its way to
    int _callMoves;
    bool _callHereNext; // the call that's about to begin was answered or dialled here, over the phone app
    static readonly bool CanMoveCalls = CanMove();

    static bool CanMove()
    {
        try { return Windows.Foundation.Metadata.ApiInformation.IsApiContractPresent("Windows.ApplicationModel.Calls.CallsPhoneContract", 6); }
        catch { return false; }
    }

    static bool CallSoundOn => AppPrefs.Get("callSound", false);

    void InitCallSound()
    {
        _callSound.Changed += () => Dispatcher.InvokeAsync(() =>
        {
            RefreshCallSound();
            // the laptop's Bluetooth came on: now it has an address the phone can look for
            bool off = _callSound.Step is CallSoundStep.LaptopBluetoothOff or CallSoundStep.NoBluetooth;
            if (_laptopBtOff && !off) _ = AskPhoneForCallViewAsync();
            _laptopBtOff = off;
        });
        _callRoute.Changed += () => Dispatcher.InvokeAsync(RefreshCallSound);
        InitCallWire();
        SizeChanged += (_, _) => FitCallBanner();
        if (CallSoundOn && !_demo) _ = StartCallSoundAsync();
        RefreshCallSound();
    }

    async Task StartCallSoundAsync()
    {
        _callSound.Wanted = true;
        TakePhoneForCalls();
        ChooseCallWay();
        await AskPhoneForCallViewAsync();
    }

    /// <summary>Tells the helper which phone it's for: every name and Bluetooth address known for it, the surest first.</summary>
    void TakePhoneForCalls()
    {
        string own = _callSound.Phone.Name, last = AppPrefs.GetText("callPhone", "");
        bool sure = own.Length > 0;
        if (sure) { if (last != _phoneId + "|" + own) AppPrefs.SetText("callPhone", _phoneId + "|" + own); }
        else if (last.Split('|', 2) is [var id, var said] && (_phoneId.Length == 0 || _phoneId == id)) own = said; // until it says so again: what it said last time
        var names = new List<string> { own, PhoneName.Text, DeviceTitle.Text };
        if (_device != null) names.Add(_device.Name);
        names = names.Where(n => n.Length > 0 && n != "No phone" && n != "Not connected").Distinct().ToList();
        string picked = _device?.Id ?? "", linked = _client.Kind == "Bluetooth" ? picked : "";
        var paired = (DeviceList.ItemsSource as IEnumerable<DeviceEntry> ?? Array.Empty<DeviceEntry>()).Select(d => (d.Id, d.Name)).ToList();
        _callSound.Take(HandsFree.MacsOf(sure, names, linked, picked, paired), names, sure);
    }

    /// <summary>The phone sees its side best: whether Bluetooth is on there, whether it's paired, and whether calls can reach this laptop.</summary>
    async Task AskPhoneForCallViewAsync()
    {
        if (!_client.IsConnected || _demo) return;
        string mac = "";
        if (CallSoundOn)
            try { if (await Windows.Devices.Bluetooth.BluetoothAdapter.GetDefaultAsync() is { } a) mac = a.BluetoothAddress.ToString("x12"); } catch { }
        await _client.TrySendAsync(new JsonObject { ["t"] = "call_sound_ask", ["on"] = CallSoundOn, ["mac"] = mac, ["name"] = Environment.MachineName, ["wire"] = _callSound.WantWire });
    }

    /// <summary>{t:"call_sound"} from the phone.</summary>
    void OnPhoneCallView(JsonObject m)
    {
        var before = _callSound.Phone;
        _callSound.Phone = PhoneCallView.Parse(m) with { Net = _client.Kind != "Bluetooth" };
        if (!CallSoundOn) return;
        TakePhoneForCalls();
        RecallMicWay();
        ChooseCallWay();
        if (HelperWanted && (before.Wire || !before.WireCan)) LookForPhone(); // it isn't there, or not any more: is the phone plugged in?
        // it paired: look again here. Its Bluetooth came on: that too, but it's busy with itself for a moment
        // (that its hands-free link came or went is told to the helper as it is)
        if (before.Bluetooth != _callSound.Phone.Bluetooth) _callSound.Look(after: 4);
        else if (before.Paired != _callSound.Phone.Paired) _callSound.Look();
    }

    async void TurnCallSoundOn()
    {
        if (_callSoundBusy) return;
        _callSoundBusy = true;
        try
        {
            if (BluetoothForCalls && await Task.Run(CallIdentity.Aumid) == null) // (the other way needs nothing of Windows)
            {
                _callSound.SettingUp();
                if (await CallIdentity.SetUpAsync() is { } wrong) { _callSound.Fail(wrong); return; }
            }
            AppPrefs.Set("callSound", true);
            _callSound.Rest(); // whatever became of it before
            await StartCallSoundAsync();
        }
        finally { _callSoundBusy = false; RefreshCallSound(); }
    }

    void TurnCallSoundOff()
    {
        AppPrefs.Set("callSound", false);
        AppPrefs.Set("callByWire", false); // the phone lets its helper go: that's no reason to ask for the cable later
        _callSound.Stop();
        _ = AskPhoneForCallViewAsync(); // it needn't watch any more
    }

    void CallSoundBtn_Click(object sender, RoutedEventArgs e)
    {
        switch (CallSoundSays().Act)
        {
            case CallSoundAct.TurnOn: TurnCallSoundOn(); break;
            case CallSoundAct.Again: _callSound.Look(); _ = AskPhoneForCallViewAsync(); break;
            case CallSoundAct.LaptopBluetooth: _ = LaptopBluetoothOnAsync(); break;
            case CallSoundAct.RestartBluetooth: _ = RestartLaptopBluetoothAsync(); break;
            case CallSoundAct.BluetoothSettings: OpenWindowsSettings("ms-settings:bluetooth"); break;
            case CallSoundAct.PrivacySettings: OpenWindowsSettings("ms-settings:privacy-phonecalls"); break;
            case CallSoundAct.MirrorPage: Go(PageScreen); break;
            case CallSoundAct.Helper: LookForPhone(); break;
        }
    }

    void CallSoundOff_Click(object sender, RoutedEventArgs e) => TurnCallSoundOff();

    /// <summary>
    /// "Turn it on" was tapped on the phone. It lets calls use this laptop's microphone, so the switch
    /// itself is only ever pressed here: the phone just brings the page up.
    /// </summary>
    void CallSoundFromPhone()
    {
        if (CallSoundOn) _ = AskPhoneForCallViewAsync();
        else ShowFromTray(PageCall);
    }

    void CallSoundBox_Click(object sender, RoutedEventArgs e)
    {
        if (CallSoundBox.IsChecked == true) TurnCallSoundOn(); else TurnCallSoundOff();
    }

    /// <summary>
    /// Windows can stop noticing a phone's calls altogether (seen after two calls at once), and only this
    /// brings them back. A Bluetooth mouse or earphones drop out meanwhile, so it takes a press of the button.
    /// </summary>
    static async Task RestartLaptopBluetoothAsync()
    {
        if (!await SwitchBluetoothAsync(false)) { OpenWindowsSettings("ms-settings:bluetooth"); return; }
        await Task.Delay(2500);
        await LaptopBluetoothOnAsync();
    }

    static void OpenWindowsSettings(string page)
    {
        try { Process.Start(new ProcessStartInfo(page) { UseShellExecute = true }); } catch { }
    }

    static async Task LaptopBluetoothOnAsync()
    {
        if (!await SwitchBluetoothAsync(true)) OpenWindowsSettings("ms-settings:bluetooth");
    }

    /// <summary>False when Windows didn't let Nyx: its Bluetooth page has the switch too.</summary>
    static async Task<bool> SwitchBluetoothAsync(bool on)
    {
        string wrong = "no Bluetooth";
        try
        {
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind != RadioKind.Bluetooth) continue;
                var answer = await r.SetStateAsync(on ? RadioState.On : RadioState.Off);
                if (answer == RadioAccessStatus.Allowed) return true;
                wrong = answer.ToString();
            }
        }
        catch (Exception ex) { wrong = ex.GetType().Name; }
        Diag.Log("bluetooth: couldn't switch it " + (on ? "on" : "off") + " (" + wrong + ")");
        return false;
    }

    (string Text, string Button, CallSoundAct Act) CallSoundSays()
    {
        string phone = _callSound.Phone.Name.Length > 0 ? _callSound.Phone.Name : PhoneName.Text is { Length: > 0 } n && n != "Not connected" ? n : "";
        var step = _callSound.Step;
        if (step == CallSoundStep.Unlinked && _client.IsConnected && !_phoneKnowsCalls)
            return ($"Calls here need the newest Nyx on {(phone.Length > 0 ? phone : "your phone")}. Open Nyx there and tap Update.", "", CallSoundAct.None);
        // (looking for who holds the calls lists every program: only when that's the question)
        string blocker = step == CallSoundStep.TakenByOther ? HandsFree.Blocker : "";
        return CallSoundWords.For(step, phone, Environment.MachineName, step == CallSoundStep.PlugIn ? _helperNote : _callSound.Note, blocker, CanMoveCalls, _callSound.Guess,
            step == CallSoundStep.Ready ? CallUses() : "", _callSound.ByWire);
    }

    /// <summary>What a call will be heard on and which mic it takes, in words.</summary>
    static string CallUses()
    {
        try
        {
            using var mic = SoundDevice.Default(mic: true, SoundDevice.Use.Normal);
            return CallSoundWords.Uses(CallRoute.Best().Best, mic?.About());
        }
        catch { return CallSoundWords.Uses(null, null); }
    }

    /// <summary>The Calls page, Settings and the banner say the same thing, from one place.</summary>
    void RefreshCallSound()
    {
        var (text, button, _) = CallSoundSays();
        var step = _callSound.Step;
        bool on = step is not (CallSoundStep.Off or CallSoundStep.NeedsSetup or CallSoundStep.SettingUp or CallSoundStep.Failed) || (step == CallSoundStep.Failed && CallSoundOn);
        CallSoundText.Text = CallSoundSub.Text = text;
        CallSoundBtn.Content = CallSoundFixBtn.Content = button;
        CallSoundBtn.Visibility = button.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        CallSoundOffBtn.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        var wire = _callSound.Wire!;
        CallWayBtn.Content = wire.On ? "They can't hear me" : _callSound.WantWire ? "Use Bluetooth instead" : "Use Wi-Fi instead";
        CallWayBtn.Visibility = on && (wire.On ? wire.Here : _callSound.Phone.WireCan && _callState == "idle") ? Visibility.Visible : Visibility.Collapsed;
        CallSoundBox.IsChecked = on || step == CallSoundStep.SettingUp;
        // in Settings the switch itself turns it on: the button is only for what's in the way
        CallSoundFixBtn.Visibility = button.Length > 0 && on ? Visibility.Visible : Visibility.Collapsed;

        string mic = "";
        if (step == CallSoundStep.Ready)
            try { using var d = SoundDevice.Default(mic: true, SoundDevice.Use.Normal); if (d != null) mic = CallSoundWords.MicNote(d.Volume, d.Muted, d.About()); } catch { }
        CallMicText.Text = mic;
        CallMicRow.Visibility = mic.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        // while a call is on
        bool talking = _callState == "offhook" && _dial == null && (wire.On || step == CallSoundStep.Ready && (CanMoveCalls || _callSound.ByWire));
        bool here = CallSoundHere, held = talking && OnHold;
        if ((here || _callSound.Here) && _sound?.Running == true) // this laptop's sound is on the phone, and the phone is busy with the call
        {
            _sound.Stop();
            _soundBack = true;
            AskPhoneToHear(false, "call");
        }
        else if (_soundBack && _callState == "idle" && !here && !_callSound.Here)
        {
            _soundBack = false;
            if (ScreenOn || _listen) AskPhoneToHear(true);
        }
        CallMoveBtn.Visibility = talking ? Visibility.Visible : Visibility.Collapsed;
        if (_callMoving == here || !talking) _callMoving = null;
        CallMoveBtn.IsEnabled = _callMoving == null;
        // (on its way to the phone: Nyx lets go of it first)
        _callRoute.Follow(CallSoundOn && (here || _callSound.Here) && _callMoving != false && (_callSound.CallLive || !_callSound.ByWire && !wire.On), _callSound.Muted);
        CallMoveBtn.Content = held ? "Resume" : _callMoving != null ? "Moving…" : here ? "To phone" : "Sound here";
        System.Windows.Automation.AutomationProperties.SetName(CallMoveBtn, held ? "Resume this call" : here ? "Move this call's sound to the phone" : "Move this call's sound here");
        CallMoveBtn.ToolTip = held ? "It's on hold: go on talking" : here ? "Go on talking on the phone itself" : "Talk through this laptop";
        CallMuteBtn.Visibility = talking && here && !held && (_callSound.CallLive || wire.On) ? Visibility.Visible : Visibility.Collapsed;
        CallMuteIcon.Data = (System.Windows.Media.Geometry)FindResource(_callSound.Muted ? "IconMicOff" : "IconMic");
        CallMuteBtn.ToolTip = _callSound.Muted ? "Your mic is off. Click to switch it on" : "Switch your mic off";
        CallMuteBtn.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, _callSound.Muted ? "Red" : "Ink");
        System.Windows.Automation.AutomationProperties.SetName(CallMuteBtn, _callSound.Muted ? "Unmute" : "Mute");
        if (_callState == "ringing") _callWindow?.AnswersHere(step == CallSoundStep.Ready);
        FitCallBanner();
    }

    /// <summary>From here on the top bar has room for a call beside everything else.</summary>
    bool CallTight => ActualWidth < 1240;

    /// <summary>
    /// During a call in a narrow window the caller's name gives way first and the phone's pill shrinks
    /// to its dot, so the buttons, the page's title and the theme button keep their places.
    /// </summary>
    void FitCallBanner()
    {
        bool tight = CallTight && CallBanner.Visibility == Visibility.Visible;
        CallWords.MaxWidth = Math.Clamp(240 + ActualWidth - 1240, 98, 240);
        DeviceTitle.Visibility = LinkKind.Visibility = tight ? Visibility.Collapsed : Visibility.Visible;
        LinkPill.ToolTip = tight ? DeviceTitle.Text + " " + LinkKind.Text : null;
        if (_callState == "offhook" && _callWho.Length > 0) CallDetail.Text = _dial != null ? Dialling : CallWhere();
    }

    string _callWho = "", _callNumber = "", _callName = "";

    /// <summary>This call's sound is on the laptop: Windows says so, or the phone does.</summary>
    bool CallSoundHere => _callState == "offhook" && (_callSound.Here || _callSound.Phone.Sound);

    /// <summary>The second of two callers has hung up, and the phone left the first one waiting.</summary>
    bool OnHold => _callSound.CallLive && _callSound.Held && DateTime.UtcNow > _nextTill;
    DateTime _nextTill; // until then it's only the pause before the next call

    /// <summary>You dial in the middle of a call: that one goes on hold first. (Without call sound the phone sees to it.) True when this is why it's on hold.</summary>
    async Task<bool> HoldForNextAsync()
    {
        if (_callState != "offhook" || !_callSound.CallLive) return false;
        bool before = _callSound.Held;
        _nextTill = DateTime.UtcNow.AddSeconds(6);
        bool held = await _callSound.HoldAsync();
        _ = Task.Delay(6100).ContinueWith(_ => Dispatcher.InvokeAsync(RefreshCallSound)); // still on hold by then: Resume is what's needed
        return held && !before;
    }

    /// <summary>The small line under who you're talking to.</summary>
    string CallWhere()
    {
        if (CallTight) return OnHold ? "On hold" : CallSoundHere ? "On this laptop" : "On your phone";
        string on = _callSound.Wire!.On ? _callSound.Wire.Speaker : _callRoute.On;
        string where = OnHold ? "On hold" : !CallSoundHere ? "Sound on your phone" : on.Length > 0 ? "On " + on : "Sound on this laptop";
        return _callNumber.Length > 0 && _callWho != _callNumber ? _callNumber + " · " + where : where;
    }

    void CallMove_Click(object sender, RoutedEventArgs e)
    {
        if (OnHold) { _callSound.Resume(); return; }
        bool to = !CallSoundHere;
        _wireTries = 0;
        _callSound.Sound(to);
        SoundOnItsWay(to);
    }

    /// <summary>Windows can take a few seconds to move the sound: until it has, the button says so. If it can't, Nyx says that too.</summary>
    async void SoundOnItsWay(bool to)
    {
        int move = ++_callMoves;
        _callMoving = to;
        bool wire = to && _callSound.ByWire && !_callSound.CallLive;
        if (wire && !_callSound.Wire!.On) _callSound.Sound(true); // (asked for before the call was there, it may have given up)
        RefreshCallSound();
        if (wire) return; // (that says itself when it can't: WireEnded)
        await Task.Delay(8000);
        if (move != _callMoves || _callState != "offhook" || CallSoundHere == to || _callSound.Step != CallSoundStep.Ready) return;
        if (_callMoving == null && _callSound.CallLive) return; // it got there, and was moved again on the phone itself
        _callMoving = null;
        RefreshCallSound();
        Diag.Log("call sound: it didn't move to the " + (to ? "laptop" : "phone") + (_callSound.CallLive ? "" : " (Windows sees no call)"));
        bool seen = _callSound.CallLive;
        var (title, body) = CallSoundWords.DidntMove(to, seen, Environment.MachineName);
        if (!to || seen) { ToastWindow.Show(title, body, seconds: 12, always: true); return; }
        _callSound.DidntNotice(); // (the Calls page says it too, for when this is gone)
        ToastWindow.Show(title, body, seconds: 40, always: true, keep: true, actions: new (string, Action)[] { ("Restart Bluetooth", () => _ = RestartLaptopBluetoothAsync()) });
    }

    /// <summary>
    /// Answering from here. With call sound ready the hands-free link answers, as a headset's button
    /// would; without it, or if that doesn't work, the phone app does.
    /// </summary>
    async void AnswerCall()
    {
        if (CallSoundOn && _callSound.Step == CallSoundStep.Ready && await _callSound.AnswerAsync()) return;
        WantCallHere();
        await _client.SendAsync("answer");
    }

    void CallMute_Click(object sender, RoutedEventArgs e) => _callSound.Mute(!_callSound.Muted);

    void CallMic_Click(object sender, RoutedEventArgs e)
    {
        try { using var d = SoundDevice.Default(mic: true, SoundDevice.Use.Normal); if (d != null) { d.Volume = 0.9f; d.Muted = false; } }
        catch (Exception ex) { Diag.Log("mic: couldn't turn it up (" + ex.GetType().Name + ")"); }
        RefreshCallSound();
    }

    /// <summary>You answered or dialled from here: this call belongs on the laptop.</summary>
    void WantCallHere()
    {
        if (!CallSoundOn) return;
        _callSound.Look();
        _callSound.Sound(true);
        _callHereNext = true;
    }

    void CallOver()
    {
        _callHereNext = false; _callMoves++; _wireTries = 0;
        _callSound.CallOver();
    }

    bool _soundBack; // the phone gets its sound again after the call
    bool _phoneKnowsCalls = true; // (its Nyx may be from before 1.15)
}
