using System.IO.Pipes;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Windows.ApplicationModel.Calls;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Foundation.Metadata;

namespace PhoneBridge;

/// <summary>How far call sound has got: what the words and the button on screen are about.</summary>
public enum CallSoundStep
{
    Off, NeedsSetup, SettingUp, Starting, NoBluetooth, LaptopBluetoothOff, PhoneBluetoothOff, NotPaired, WhichPhone,
    TakenByOther, PrivacyOff, NotTaken, Waiting, Ready, Deaf, Failed,
    /// <summary>Without Bluetooth: the phone has to be plugged in once; it isn't linked; it's linked, but over Bluetooth only.</summary>
    PlugIn, Unlinked, NoNetwork
}

/// <summary>
/// The small second Nyx that holds the laptop's hands-free role. Windows starts it with Nyx's
/// identity (<see cref="CallIdentity"/>); it shows nothing, does what the main Nyx says over a
/// pipe only the two of them share, and ends with it. Windows itself carries the sound: this asks
/// for the role, says when a call is there, and moves its sound to the laptop or back to the phone.
/// </summary>
public sealed class CallSoundHost
{
    public const string Arg = "--call-sound";

    /// <summary>Windows 11 can move a call's sound; Windows 10 can only hold the role (the phone then offers the laptop).</summary>
    static readonly bool CanMove = Has(6);
    static bool Has(ushort version) { try { return ApiInformation.IsApiContractPresent("Windows.ApplicationModel.Calls.CallsPhoneContract", version); } catch { return false; } }

    readonly Dispatcher _here = Dispatcher.CurrentDispatcher; // everything below runs on this one thread
    readonly CallPipe _main;
    readonly DispatcherTimer _again;
    readonly Dictionary<string, PhoneLine> _lines = new();
    List<string> _macs = new(), _names = new();
    PhoneLineTransportDevice? _device;
    BluetoothDevice? _phone; // the same phone to Windows' Bluetooth, which knows whether it's there
    bool? _phoneSays;        // "the hands-free link is up", in the phone's own words; null when it can't tell
    DeviceWatcher? _phones;
    PhoneLineWatcher? _lineWatch;
    Radio? _radio;
    bool _sure, _wanted, _looking, _lookAgain, _connecting, _linked, _moving, _leaving, _off, _watchingCalls;
    DateTime _linkedAt;
    int _tries;
    string _said = "", _saidCall = "", _loggedCall = "", _loggedLook = "";
    string _id = ""; // the phone all of this is about, as Windows calls it
    string _guess = ""; // its name, when it was only taken because Windows knows no other

    CallSoundHost(CallPipe main)
    {
        _main = main;
        _again = new DispatcherTimer(DispatcherPriority.Background, _here);
        _again.Tick += (_, _) => { _again.Stop(); Look(); };
    }

    /// <summary>Runs until the main Nyx closes the pipe.</summary>
    public static async Task RunAsync(string pipe)
    {
        if (!Regex.IsMatch(pipe, "^NyxCall-[0-9a-f]{32}$")) return;
        using var p = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await p.ConnectAsync(10_000); } catch { return; }
        using var main = new CallPipe(p);
        var host = new CallSoundHost(main);
        try { await main.ReadAsync(host.On); }
        finally { host.Leave(); }
    }

    void On(JsonObject o)
    {
        switch (o["do"]?.ToString())
        {
            case "take":
                _macs = Strings(o["macs"]); _names = Strings(o["names"]); _sure = o["sure"]?.GetValue<bool>() == true;
                _wanted = true; _tries = 0;
                Look();
                break;
            case "look": _tries = 0; if (o["after"]?.GetValue<int>() is > 0 and var s) LookIn(s); else Look(); break;
            case "phone": PhoneSays((o["linked"] as JsonValue)?.GetValue<bool>()); break;
            case "sound": _wish.Ask(o["here"]?.GetValue<bool>() == true, DateTime.UtcNow); _ = MoveAsync(); break;
            case "answer": _wish.Ask(true, DateTime.UtcNow); _ = AnswerAsync(); break;
            case "over": _wish.Drop(); break; // that call has ended
            case "hold": _ = HoldAsync(); break;
            case "resume": _ = ResumeAsync(); break;
            case "mute": _ = MuteAsync(o["on"]?.GetValue<bool>() == true); break;
        }
    }

    static List<string> Strings(JsonNode? n) => (n as JsonArray ?? new()).Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).Take(40).ToList();

    // ------------------------------------------------------------------ telling the main Nyx

    void Send(JsonObject o) { if (!_leaving) _main.Send(o); }

    void Say(CallSoundStep step, string note = "")
    {
        string all = step + "|" + note + "|" + _guess;
        if (all == _said) return;
        _said = all;
        _linked = step == CallSoundStep.Ready;
        Send(new JsonObject { ["is"] = "step", ["step"] = step.ToString(), ["note"] = note, ["guess"] = _guess });
    }

    /// <summary>For Nyx's own log (never who is calling).</summary>
    void Log(string text) => Send(new JsonObject { ["is"] = "log", ["text"] = text });

    /// <summary>Every call and every change on the phone brings another look: only what's new goes in the log.</summary>
    void LogLook(string text) { if (text != _loggedLook) Log(_loggedLook = text); }

    // ------------------------------------------------------------------ taking the role

    /// <summary>Looks again at the radio, the phone and the role, and does what's missing. Safe to call any time.</summary>
    async void Look()
    {
        if (!_wanted || _leaving) return;
        if (_looking) { _lookAgain = true; return; }
        _looking = true;
        try { do { _lookAgain = false; await OnceAsync(); } while (_lookAgain && !_leaving); }
        catch (UnauthorizedAccessException) { Say(CallSoundStep.TakenByOther); Later(); }
        catch (Exception ex) { Log("look: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8")); Say(CallSoundStep.Failed, ErrorText.Plain(ex)); Later(); }
        finally { _looking = false; }
    }

    /// <summary>Tries again by itself: soon at first, then less and less often (each try wakes the Bluetooth radio).</summary>
    void Later() => LookIn(_tries++ switch { 0 => 4, 1 => 6, 2 => 15, 3 => 30, 4 => 60, 5 => 120, _ => 300 });

    void LookIn(int seconds)
    {
        if (_leaving) return;
        _again.Stop();
        _again.Interval = TimeSpan.FromSeconds(seconds);
        _again.Start();
    }

    /// <summary>
    /// The phone came near or went. It tries a laptop for a moment when its Bluetooth comes on, finds
    /// nothing to open there and gives up: bringing the hands-free link back is up to us, once it's
    /// done with that. (Our own tries bring it near for a moment too. Those don't count, or a phone
    /// that always refuses would be asked for ever.)
    /// </summary>
    void OnPhoneLink()
    {
        if (!_wanted || _off || _leaving) return;
        if (!PhoneThere) { if (_linked) Lost(); }
        else if (!_linked && !_connecting) { _tries = 0; LookIn(2); }
    }

    /// <summary>What the phone says about its hands-free link to this laptop.</summary>
    void PhoneSays(bool? linked)
    {
        if (linked == _phoneSays) return;
        bool isNew = _phoneSays == null;
        _phoneSays = linked;
        if (linked != false) Look();
        else if (_linked) Lost();
        else if (isNew) { _tries = 0; LookIn(4); }
    }

    /// <summary>The hands-free link ended. One that hardly lasted is tried less and less often, like one that never came.</summary>
    void Lost()
    {
        if (DateTime.UtcNow - _linkedAt > TimeSpan.FromSeconds(30)) _tries = 0;
        Say(CallSoundStep.Waiting);
        Later();
    }

    async Task OnceAsync()
    {
        _again.Stop();
        await FindRadioAsync();
        if (_radio?.State != RadioState.On)
        {
            Forget(); _off = true;
            Say(_radio == null ? CallSoundStep.NoBluetooth : CallSoundStep.LaptopBluetoothOff);
            Later(); // (OnRadio usually brings us back sooner)
            return;
        }
        if (_off) { _off = false; _tries = 0; } // the phone gets its full time to connect

        // Windows' privacy page can forbid it while the call below still says "allowed"
        if (CallsForbidden()) { Say(CallSoundStep.PrivacyOff); Later(); return; }

        // this phone, among the ones Windows is paired with for calls
        string selector = PhoneLineTransportDevice.GetDeviceSelector(PhoneLineTransport.Bluetooth);
        if (_phones == null)
        {
            _phones = DeviceInformation.CreateWatcher(selector);
            _phones.Added += (_, _) => _here.BeginInvoke(Look);
            _phones.Removed += (_, _) => _here.BeginInvoke(Look);
            _phones.Updated += (_, _) => { };
            _phones.Start();
        }
        var all = await DeviceInformation.FindAllAsync(selector);
        var info = HandsFree.Pick(all, _names, _macs, _sure, out bool guess);
        _guess = guess ? info!.Name : "";
        if (info == null)
        {
            // it was unpaired, or Nyx is linked with another phone now (only a guess: then nothing is let go, a call may be on)
            if (_sure || all.All(i => i.Id != _id)) LetGo();
            if (all.Count == 0 || _sure) Say(CallSoundStep.NotPaired); else Say(CallSoundStep.WhichPhone, string.Join(", ", all.Select(i => i.Name)));
            return; // (the watcher brings us back)
        }
        if (_id.Length > 0 && _id != info.Id) LetGo(); // another phone is Nyx's now
        _id = info.Id;
        _device = PhoneLineTransportDevice.FromId(info.Id); // (always a new handle: see Forget)
        if (_device == null) { Say(CallSoundStep.NotPaired); Later(); return; }

        // the role: ask, register, and look whether it was given (registering doesn't say)
        var access = await _device.RequestAccessAsync();
        if (access != DeviceAccessStatus.Allowed) LogLook("access: " + access);
        if (access == DeviceAccessStatus.DeniedByUser) { Say(CallSoundStep.PrivacyOff); Later(); return; }
        if (access != DeviceAccessStatus.Allowed) { Forget(); Say(CallSoundStep.TakenByOther); Later(); return; }
        if (!_device.IsRegistered()) _device.RegisterApp();
        for (int i = 0; i < 6 && !_device.IsRegistered(); i++) await Task.Delay(250);
        if (!_device.IsRegistered()) { LogLook("registered: no"); Say(CallSoundStep.NotTaken); Later(); return; }

        await WatchPhoneAsync(info.Id);
        await WatchLinesAsync();
        // Connected or not is nowhere to be read: a line goes on saying it can dial after its phone has
        // gone, and connecting can say no while calls work. So: a line, a phone that's there, and no "no" from it.
        string how = "";
        if (!LinkUp)
        {
            _connecting = true;
            try
            {
                bool answer = await _device.ConnectAsync();
                how = "connect: " + answer + ", ";
                for (int i = 0; i < 8 && !LinkUp && answer; i++) await Task.Delay(250); // (the phone says so a moment later)
            }
            finally { _connecting = false; }
        }
        LogLook("registered: yes, " + how + "line: " + HasLine + ", phone " + (PhoneThere ? "there" : "gone") + (_phoneSays is { } p ? ", it says " + (p ? "linked" : "not linked") : ""));
        if (LinkUp) { if (!_linked) _linkedAt = DateTime.UtcNow; Say(CallSoundStep.Ready); }
        else { Say(CallSoundStep.Waiting, _tries >= 4 ? "long" : ""); Later(); }
        await CallsAsync();
    }

    /// <summary>The laptop's Bluetooth. One that isn't on is looked up again: a USB adapter that was pulled out, or a laptop that slept, can come back as a new one.</summary>
    async Task FindRadioAsync()
    {
        if (_radio?.State == RadioState.On) return;
        var now = (await Radio.GetRadiosAsync()).FirstOrDefault(r => r.Kind == RadioKind.Bluetooth);
        if (_radio != null) _radio.StateChanged -= OnRadio;
        _radio = now;
        if (now != null) now.StateChanged += OnRadio;
    }

    void OnRadio(Radio radio, object _) => _here.BeginInvoke(() => { _tries = 0; Look(); });

    /// <summary>
    /// Bluetooth is off or gone, and everything known about the phone with it. Windows refuses handles
    /// from before for good ("denied by the system", as if another app had the calls), so once it's
    /// back they're all fetched anew.
    /// </summary>
    void Forget()
    {
        ForgetPhone();
        try { _phones?.Stop(); } catch { }
        _phones = null;
    }

    void ForgetPhone()
    {
        _device = null; _id = _loggedLook = "";
        if (_phone != null) { _phone.ConnectionStatusChanged -= OnPhoneLink; _phone.Dispose(); _phone = null; }
        _lines.Clear();
        try { _lineWatch?.Stop(); } catch { }
        _lineWatch = null;
        if (CanMove) NoCall();
    }

    /// <summary>That phone's calls are its own again, and nothing known about it is used for the next one.</summary>
    void LetGo()
    {
        try { if (_device?.IsRegistered() == true) _device.UnregisterApp(); } catch (Exception ex) { Log("let go: " + ex.GetType().Name); }
        ForgetPhone();
        _tries = 0;
    }

    static bool CallsForbidden()
    {
        try
        {
            return Windows.Security.Authorization.AppCapabilityAccess.AppCapability.Create("phoneCall").CheckAccess()
                is Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.DeniedByUser;
        }
        catch { return false; } // can't tell: go on and see
    }

    // ------------------------------------------------------------------ the phone's line and its call

    bool HasLine => _lines.Values.Any(l => { try { return l.CanDial; } catch { return false; } });
    bool PhoneThere { get { try { return _phone == null || _phone.ConnectionStatus == BluetoothConnectionStatus.Connected; } catch { return true; } } }
    bool LinkUp => HasLine && PhoneThere && _phoneSays != false;

    async Task WatchPhoneAsync(string id)
    {
        if (_phone != null || HandsFree.MacOf(id) is not { } mac) return;
        try { _phone = await BluetoothDevice.FromBluetoothAddressAsync(Convert.ToUInt64(mac, 16)); } catch (Exception ex) { Log("phone: " + ex.GetType().Name); }
        if (_phone != null) _phone.ConnectionStatusChanged += OnPhoneLink;
    }

    void OnPhoneLink(BluetoothDevice phone, object _) => _here.BeginInvoke(OnPhoneLink);

    async Task WatchLinesAsync()
    {
        if (_lineWatch != null) return;
        var store = await PhoneCallManager.RequestStoreAsync();
        if (store == null) { Log("no call store"); return; }
        _lineWatch = store.RequestLineWatcher();
        _lineWatch.LineAdded += (_, a) => _here.BeginInvoke(async () => await LineAsync(a.LineId));
        _lineWatch.LineUpdated += (_, a) => _here.BeginInvoke(async () => await LineAsync(a.LineId));
        _lineWatch.LineRemoved += (_, a) => _here.BeginInvoke(() => { if (_lines.Remove(a.LineId.ToString())) Look(); });
        _lineWatch.Start();
        if (CanMove && !_watchingCalls) { _watchingCalls = true; WatchCalls(); }
    }

    async Task LineAsync(Guid id)
    {
        try
        {
            var line = await PhoneLine.FromIdAsync(id);
            if (line == null || _device == null || line.Transport != PhoneLineTransport.Bluetooth ||
                !string.Equals(line.TransportDeviceId, _device.DeviceId, StringComparison.OrdinalIgnoreCase)) return;
            bool had = HasLine;
            _lines[id.ToString()] = line;
            if (HasLine != had) Look(); else await CallsAsync();
        }
        catch (Exception ex) { Log("line: " + ex.GetType().Name); }
    }

    // --- from here on: Windows 11 only (guarded by CanMove, and never touched on Windows 10)

    PhoneCall? _call;    // the one you're in
    PhoneCall? _ringing; // one that rings, maybe in the middle of another
    readonly Dictionary<string, PhoneCall> _watched = new();
    readonly SoundWish _wish = new(); // where you asked this call's sound to be
    DateTime _answeredAt; // the last call answered from here
    bool _listing, _listAgain;

    [MethodImpl(MethodImplOptions.NoInlining)]
    void WatchCalls() => PhoneCallManager.CallStateChanged += (_, _) => _here.BeginInvoke(async () => await CallsAsync());

    [MethodImpl(MethodImplOptions.NoInlining)]
    void NoCall() { _ringing = null; _watched.Clear(); if (_call != null) { _call = null; TellCall(); } }

    async Task CallsAsync()
    {
        if (!CanMove || _leaving) return;
        if (_listing) { _listAgain = true; return; }
        _listing = true;
        try { do { _listAgain = false; await CallsNowAsync(); } while (_listAgain && !_leaving); }
        catch (Exception ex) { Log("calls: " + ex.GetType().Name); }
        finally { _listing = false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    async Task CallsNowAsync()
    {
        PhoneCall? live = null, ringing = null;
        var ids = new HashSet<string>();
        foreach (var line in _lines.Values.ToList())
        {
            var r = await line.GetAllActivePhoneCallsAsync();
            foreach (var c in r.AllActivePhoneCalls ?? Array.Empty<PhoneCall>())
            {
                if (Rank(c.Status) == 0) continue;
                ids.Add(c.CallId);
                if (!_watched.TryGetValue(c.CallId, out var known) || Rank(known.Status) == 0) Watch(c);
                if (c.Status == PhoneCallStatus.Incoming) ringing = c;
                if (live == null || Rank(c.Status) > Rank(live.Status)) live = c;
            }
        }
        foreach (var id in _watched.Keys.Where(id => !ids.Contains(id)).ToList()) _watched.Remove(id);
        (_call, _ringing) = (live, ringing);
        TellCall();
        _ = MoveAsync();
    }

    /// <summary>Whatever changes about any call, they're all looked at again: one put on hold makes way for the other.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    void Watch(PhoneCall c)
    {
        _watched[c.CallId] = c;
        void Changed() => _here.BeginInvoke(async () => await CallsAsync());
        c.StatusChanged += (_, _) => Changed();
        c.AudioDeviceChanged += (_, _) => Changed();
        c.IsMutedChanged += (_, _) => Changed();
    }

    static int Rank(PhoneCallStatus s) => s switch
    {
        PhoneCallStatus.Talking => 4, PhoneCallStatus.Dialing => 3, PhoneCallStatus.Incoming => 2, PhoneCallStatus.Held => 1, _ => 0
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    void TellCall()
    {
        bool live = _call != null && Rank(_call.Status) > 0;
        bool here = live && _call!.AudioDevice == PhoneCallAudioDevice.LocalDevice, muted = live && _call!.IsMuted;
        bool held = live && _call!.Status == PhoneCallStatus.Held; // and no other one is on
        string now = live ? _call!.Status + ", sound on the " + (here ? "laptop" : "phone") + (muted ? ", mic off" : "") : "over";
        if (now != _loggedCall) { _loggedCall = now; Log("call: " + now); }
        string all = live + "|" + here + "|" + muted + "|" + held;
        if (all == _saidCall) return;
        _saidCall = all;
        Send(new JsonObject { ["is"] = "call", ["live"] = live, ["here"] = here, ["muted"] = muted, ["held"] = held });
    }

    /// <summary>
    /// Answers the way a headset's button does, so the sound is here from the first word. (When the
    /// phone app answers, Windows takes it that you picked up the phone itself and lets the sound go.)
    /// </summary>
    async Task AnswerAsync()
    {
        bool done = false;
        try { done = CanMove && await AnswerNowAsync(); } catch (Exception ex) { Log("answer: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8")); }
        Send(new JsonObject { ["is"] = "answered", ["ok"] = done });
        await MoveAsync();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    async Task<bool> AnswerNowAsync()
    {
        if (_ringing?.Status != PhoneCallStatus.Incoming) await CallsNowAsync(); // it may have only just begun to ring
        if (_ringing is not { Status: PhoneCallStatus.Incoming } c)
        {
            if (DateTime.UtcNow - _answeredAt < TimeSpan.FromSeconds(3)) return true; // pressed once more than needed
            Log("answer: no call is ringing here");
            return false;
        }
        var r = await c.AcceptIncomingAsync();
        Log("answer: " + r);
        if (r != PhoneCallOperationStatus.Succeeded) return false;
        _answeredAt = DateTime.UtcNow;
        return true;
    }

    /// <summary>Brings the call's sound where you asked, trying for a few seconds (a call just answered isn't ready at once).</summary>
    async Task MoveAsync()
    {
        if (!CanMove || _moving) return;
        _moving = true;
        try { await MoveNowAsync(); } catch (Exception ex) { Log("move: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8")); }
        finally { _moving = false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    async Task MoveNowAsync()
    {
        for (int i = 0; i < 20 && _wish.Open && _call is { } c && !_leaving; i++)
        {
            int wait = 400;
            bool begun = c.Status is PhoneCallStatus.Talking or PhoneCallStatus.Dialing or PhoneCallStatus.Held;
            if (_wish.Next(begun, c.AudioDevice == PhoneCallAudioDevice.LocalDevice, DateTime.UtcNow) is { } here)
            {
                var r = await c.ChangeAudioDeviceAsync(here ? PhoneCallAudioDevice.LocalDevice : PhoneCallAudioDevice.RemoteDevice);
                Log("sound to the " + (here ? "laptop" : "phone") + ": " + r);
                TellCall();
                if (r == PhoneCallOperationStatus.Succeeded) wait = 1500; // it takes a moment to show
            }
            await Task.Delay(wait);
        }
        TellCall();
    }

    async Task MuteAsync(bool on)
    {
        if (!CanMove) return;
        try { await MuteNowAsync(on); } catch (Exception ex) { Log("mute: " + ex.GetType().Name); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    async Task MuteNowAsync(bool on)
    {
        if (_call is not { } c) return;
        Log((on ? "mute: " : "unmute: ") + (on ? await c.MuteAsync() : await c.UnmuteAsync()));
        TellCall();
    }

    /// <summary>
    /// Puts the call you're in on hold before another one is dialled. The phone would do that too, but
    /// a moment too late: Windows then sees two calls going on at once and swaps them by itself, so
    /// that Hang up ends the wrong one, or it loses both and hears of no call again.
    /// </summary>
    async Task HoldAsync()
    {
        bool done = false;
        try { done = CanMove && await HoldNowAsync(); } catch (Exception ex) { Log("hold: " + ex.GetType().Name + " 0x" + ex.HResult.ToString("X8")); }
        Send(new JsonObject { ["is"] = "held", ["ok"] = done });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    async Task<bool> HoldNowAsync()
    {
        if (_call is not { Status: PhoneCallStatus.Talking } c) return true;
        var r = await c.HoldAsync();
        for (int i = 0; i < 12 && r == PhoneCallOperationStatus.Succeeded && c.Status == PhoneCallStatus.Talking; i++) await Task.Delay(250);
        Log("hold: " + r + ", " + c.Status);
        return c.Status == PhoneCallStatus.Held;
    }

    async Task ResumeAsync()
    {
        if (!CanMove) return;
        try { await ResumeNowAsync(); } catch (Exception ex) { Log("resume: " + ex.GetType().Name); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    async Task ResumeNowAsync()
    {
        if (_call is { Status: PhoneCallStatus.Held } c) Log("resume: " + await c.ResumeFromHoldAsync());
    }

    // ------------------------------------------------------------------ the end

    /// <summary>Nyx closed, or you switched call sound off: calls go back to being the phone's alone.</summary>
    void Leave()
    {
        _leaving = true;
        _again.Stop();
        try { _phones?.Stop(); } catch { }
        try { _lineWatch?.Stop(); } catch { }
        try { if (_device?.IsRegistered() == true) _device.UnregisterApp(); } catch { }
    }

    /// <summary>
    /// Windows starts Nyx once more for "the call's own screen", because its identity says it shows
    /// calls. The running Nyx already does, so that copy has nothing to do.
    /// </summary>
    public static bool StartedForCallScreen()
    {
        try
        {
            return HandsFree.HasCallIdentity && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
                   Windows.ApplicationModel.AppInstance.GetActivatedEventArgs()?.Kind == Windows.ApplicationModel.Activation.ActivationKind.PhoneCallActivation;
        }
        catch { return false; }
    }
}
