using System.Windows;
using System.Windows.Interop;

namespace PhoneBridge;

/// <summary>
/// Calls here without Bluetooth: what they take (see <see cref="CallWire"/>). Android lets only programs that were
/// started over USB debugging near a call's sound. So when the phone is plugged in, Nyx starts a small helper there,
/// a part of Nyx's own app. It stays until the phone restarts, cable or not.
/// </summary>
public partial class MainWindow
{
    /// <summary>
    /// Nyx on the phone lets the helper in by a key, which it reads from its input: other programs there can see
    /// what's on a command line. (setsid and &amp;: it must outlive the cable.)
    /// </summary>
    const string StartHelper = "read -r K; export CLASSPATH=$(pm path com.amak.phonebridge | head -1 | cut -d: -f2); " +
        "(echo \"$K\" | setsid app_process /system/bin --nice-name=nyx_calls com.amak.phonebridge.CallHelper >/dev/null 2>&1 &)";

    bool _helperBusy, _saidPlugIn;
    string _helperNote = "";   // what's in the way of it: see CallSoundWords, PlugIn
    int _helperFails, _helperLooks, _wireTries;
    DateTime _helperNext, _lastWire, _wireBroke;
    (int Call, CallWay Way) _askedIfHeard;
    int _saidNoMic;

    void InitCallWire()
    {
        var wire = _callSound.Wire!;
        wire.Changed += () => Dispatcher.InvokeAsync(() => { RefreshCallSound(); AskIfHeard(); });
        wire.Ended += (why, heard) => Dispatcher.InvokeAsync(() => WireEnded(why, heard));
        _callSound.WantWire = AppPrefs.Get("callWire", true);
        if (AppPrefs.Get("callByWire", false)) _lastWire = DateTime.UtcNow; // that's how they came last time: give it a moment
        HwndSource.FromHwnd(new WindowInteropHelper(this).EnsureHandle())?.AddHook(OnDevices);
    }

    // ------------------------------------------------------------------ one way at a time

    /// <summary>You picked Bluetooth, or it's all this phone can do.</summary>
    bool BluetoothForCalls => !_callSound.WantWire || _callSound.Phone is { Known: true, WireCan: false };

    /// <summary>
    /// While calls come without Bluetooth, that rests: Windows would take them there as well. When they haven't been
    /// able to for a minute it's back, for whoever has it set up.
    /// </summary>
    void ChooseCallWay()
    {
        if (!CallSoundOn || _demo || _callState != "idle" || _callSound.Wire!.On) return;
        if (_callSound.ByWire)
        {
            _lastWire = DateTime.UtcNow;
            _saidPlugIn = false;
            if (!AppPrefs.Get("callByWire", false)) AppPrefs.Set("callByWire", true);
            if (_callSound.Started) _callSound.Rest();
        }
        else if (!_callSound.Started && (BluetoothForCalls || DateTime.UtcNow - _lastWire > TimeSpan.FromMinutes(1))) _callSound.Start();
    }

    /// <summary>"They can't hear me" during a call; else the other way for calls to come here.</summary>
    void CallWay_Click(object sender, RoutedEventArgs e)
    {
        if (_callSound.Wire!.On) { TheyCantHear(_callSound.Wire.Way, _phoneId); return; }
        _callSound.WantWire = !_callSound.WantWire;
        AppPrefs.Set("callWire", _callSound.WantWire);
        AppPrefs.Set("callByWire", false); // the phone lets its helper go: that's no reason to ask for the cable later
        TurnCallSoundOn();
    }

    // ------------------------------------------------------------------ the helper

    bool HelperWanted => CallSoundOn && !_demo && _callSound.WantWire && _client.IsConnected && _callSound.Phone is { WireCan: true, Wire: false };

    /// <summary>Windows says that some device came or went: it may be the phone.</summary>
    IntPtr OnDevices(IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0219 /* WM_DEVICECHANGE */ && w == 7 /* DBT_DEVNODES_CHANGED */ && HelperWanted) LookForPhone();
        return IntPtr.Zero;
    }

    /// <summary>For a minute: Windows and adb need a moment to know the phone, and it may ask you there whether this laptop may.</summary>
    async void LookForPhone()
    {
        int look = ++_helperLooks;
        _helperFails = 0; _helperNext = default;
        for (int i = 0; i < 20; i++)
        {
            await Task.Delay(i == 0 ? 2500 : 3000);
            if (look != _helperLooks || _closing || !HelperWanted) return;
            await ArmWifiAdb(); // (first: it ends everything that was started over the cable)
            await StartCallHelperAsync();
        }
    }

    /// <summary>Every 30 s: ready for the next call?</summary>
    async Task KeepCallsReadyAsync()
    {
        await StartCallHelperAsync();
        ChooseCallWay();
        if (!HelperWanted || _saidPlugIn || !AppPrefs.Get("callByWire", false) || DateTime.UtcNow - _lastWire < TimeSpan.FromMinutes(2)) return;
        if (!Quiet.PopUpsAllowed()) return; // after the game
        _saidPlugIn = true;
        AppPrefs.Set("callByWire", false); // (said once, not after every start)
        ToastWindow.Show("Plug your phone in for a moment", "Nyx's helper has ended there (a restart does that, or USB debugging being off). The cable starts it again, for calls on this laptop.", () => ShowFromTray(PageCall), 20);
    }

    async Task StartCallHelperAsync()
    {
        if (_helperBusy || !HelperWanted || DateTime.UtcNow < _helperNext) return;
        _helperBusy = true;
        try { _helperNote = await StartHelperAsync(); }
        catch (Exception ex) { Diag.Log("call sound: starting the helper: " + ex.Message); _helperNote = "failed"; }
        finally { _helperBusy = false; }
        _helperNext = _helperNote == "failed" ? DateTime.UtcNow.AddSeconds(Math.Min(30 << Math.Min(_helperFails++, 5), 600)) : default;
        ChooseCallWay();
        RefreshCallSound();
    }

    /// <summary>Starts it, if adb reaches the phone. Else what's in the way: "adb" itself, that you have to "allow" it there, or "" when the phone isn't plugged in.</summary>
    async Task<string> StartHelperAsync()
    {
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        if (scrcpy == null || Mirror.FindAdb(scrcpy) is not { } adb) return "adb";
        if (PairStore.Find(_phoneId) is not { } pair) return "";
        var list = (await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "devices")).Output;
        if (await AdbPhoneAsync(adb, list) is not { } serial) return list.Contains("\tunauthorized") ? "allow" : "";
        var r = await Mirror.TellAsync(adb, TimeSpan.FromSeconds(15), PairStore.LaptopId + " " + CallWire.HelperKey(Convert.FromBase64String(pair.Secret)) + "\n",
            "-s", serial, "shell", "-T", StartHelper);
        for (int i = 0; i < 75 && HelperWanted; i++) await Task.Delay(200); // the phone says when it's there
        if (!HelperWanted) { Diag.Log("call sound: the helper is on the phone"); return ""; }
        var said = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(8), "-s", serial, "logcat", "-d", "-t", "30", "-s", "NyxCalls");
        Diag.Log("call sound: the helper didn't start. " + (r.Output.Trim() + " " + said.Output.Trim()).Trim());
        return "failed";
    }

    /// <summary>
    /// The linked phone, among all that adb reaches. Somebody else's may be on the cable: nothing is started there. Nyx
    /// tells everybody at a phone's door which one it is.
    /// </summary>
    async Task<string?> AdbPhoneAsync(string adb, string devices)
    {
        if (_client.Kind == "USB" && _usbForward is { } usb) return usb.Serial;
        foreach (var serial in Mirror.UsbSerials(devices).Append(Mirror.WifiSerial(devices, PhoneIpBox.Text.Trim())).OfType<string>())
        {
            var r = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(5), "-s", serial, "forward", "tcp:0", "tcp:47823");
            if (!int.TryParse(r.Output.Trim(), out int port) || port is <= 0 or > 65535) continue;
            string who = await BridgeClient.WhoAsync(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
            _ = Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "-s", serial, "forward", "--remove", "tcp:" + port);
            if (who.Length > 0 && who == _phoneId) return serial;
        }
        return null;
    }

    /// <summary>The way to a port on the phone for a call's sound: through the cable when that's what the link uses, else over Wi-Fi.</summary>
    async Task<CallDoor?> CallDoorAsync(int port)
    {
        if (_client.Kind != "USB" || _usbForward is not { } usb)
            return PhoneIpBox.Text.Trim() is var ip && InputCheck.IsIPv4(ip) ? new CallDoor(ip, port) : null;
        var r = await Mirror.RunAsync(usb.Adb, TimeSpan.FromSeconds(5), "-s", usb.Serial, "forward", "tcp:0", "tcp:" + port);
        if (!int.TryParse(r.Output.Trim(), out int here) || here is <= 0 or > 65535) return null;
        return new CallDoor("127.0.0.1", here, () => _ = Mirror.RunAsync(usb.Adb, TimeSpan.FromSeconds(6), "-s", usb.Serial, "forward", "--remove", "tcp:" + here));
    }

    // ------------------------------------------------------------------ during a call

    /// <summary>The sound didn't come, or went away in the middle of a call: once more, and if that doesn't help Nyx says so.</summary>
    async void WireEnded(string why, bool heard)
    {
        if (why is "laptop" or "phone" or "over" or "again") return; // somebody wanted that
        if (DateTime.UtcNow - _wireBroke > TimeSpan.FromMinutes(1)) _wireTries = 0; // it was fine for a while in between
        _wireBroke = DateTime.UtcNow;
        if (why == "unreachable" && _client.Kind == "USB") why = "cable";
        bool again = why is "silent" or "unreachable" or "cable" or "lost" or "helper" && _wireTries++ < 2;
        if (again)
        {
            await Task.Delay(1000); // (the phone says in a moment what's still there)
            if (!_callSound.ByWire) await StartCallHelperAsync(); // the helper isn't: another one, if adb reaches the phone
        }
        if (_callState != "offhook" || _callSound.Wire!.On) return; // it's over, or on its way again
        if (again && _callSound.ByWire) { SoundOnItsWay(true); return; }
        _callMoving = null;
        RefreshCallSound();
        if (why == "helper" && _callSound.Phone.Wire) why = "trouble"; // it runs, so the cable wouldn't help
        var (title, body) = CallSoundWords.WireEnded(why, heard);
        ToastWindow.Show(title, body, seconds: 12, always: true);
    }

    /// <summary>How your mic got into this phone's calls last time.</summary>
    void RecallMicWay() => _callSound.MicWay =
        AppPrefs.GetText("callWay:" + _phoneId, "").Split('|') is [var n, var sure] && int.TryParse(n, out int way) && Enum.IsDefined((CallWay)way) ? ((CallWay)way, sure == "1") : default;

    void KeepMicWay(CallWay way, bool sure, string phone)
    {
        if (phone == _phoneId) _callSound.MicWay = (way, sure);
        AppPrefs.SetText("callWay:" + phone, $"{(int)way}|{(sure ? 1 : 0)}");
    }

    const string CanTheyHear = "Can they hear you?";

    /// <summary>
    /// Which way into a call a phone's sound driver takes differs from phone to phone, and only the person on the
    /// other side can tell whether it did. So Nyx asks you, until it knows about this phone.
    /// </summary>
    async void AskIfHeard()
    {
        var wire = _callSound.Wire!;
        var now = (wire.Call, wire.Way);
        string phone = _phoneId;
        if (wire.MicRefused && wire.Way != CallWay.PhoneMic)
        {
            if (_saidNoMic == now.Call) return;
            _saidNoMic = now.Call;
            ToastWindow.Show("They can't hear you", "Windows keeps the microphone from Nyx. Switch it on there, for desktop apps too.", seconds: 40, always: true, keep: true,
                actions: new (string, Action)[] { ("Open that page", () => OpenWindowsSettings("ms-settings:privacy-microphone")) });
            return;
        }
        if (!wire.Here || !wire.Talking || _askedIfHeard == now) return;
        _askedIfHeard = now;
        if (now.Way == CallWay.PhoneMic)
        {
            ToastWindow.Show("Talk into your phone", "It doesn't let this laptop's mic into calls. You hear them here, and they hear you through the phone.", seconds: 20, always: true);
            return;
        }
        if (_callSound.MicWay == (now.Way, true)) return;
        await Task.Delay(5000);
        if ((wire.Call, wire.Way) != now || wire.MicRefused) return;
        ToastWindow.Show(CanTheyHear, "Ask them. If they can't, Nyx tries another way to get your mic into the call.", seconds: 120, always: true, keep: true,
            actions: new (string, Action)[] { ("They can", () => KeepMicWay(now.Way, true, phone)), ("They can't", () => TheyCantHear(now.Way, phone)) });
        await Task.Delay(TimeSpan.FromMinutes(2));
        if ((wire.Call, wire.Way) != now || wire.MicRefused || wire.Muted) return;
        KeepMicWay(now.Way, true, phone); // nobody talks to someone who can't hear them for two minutes
    }

    void TheyCantHear(CallWay asked, string phone)
    {
        ToastWindow.Gone(CanTheyHear);
        var wire = _callSound.Wire!;
        // (it was about a call that's over already: then the next one starts with that)
        KeepMicWay(wire.On && wire.Way == asked && phone == _phoneId ? wire.NextWay() : CallWire.After(asked), false, phone);
    }
}
