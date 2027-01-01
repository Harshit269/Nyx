using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>What the phone itself says about how its calls can reach this laptop.</summary>
/// <param name="Known">False until the phone said something (an older Nyx there never does).</param>
/// <param name="Allowed">Nyx may use Bluetooth on the phone (Android's "Nearby devices").</param>
/// <param name="WireCan">It can do it without Bluetooth (<see cref="CallWire"/>), once Nyx's helper runs there.</param>
/// <param name="Wire">And that's running.</param>
/// <param name="Net">The link isn't over Bluetooth itself, which has no room for a call.</param>
public sealed record PhoneCallView(bool Known, bool Bluetooth, bool Allowed, bool Paired, bool Linked, bool Sound, string Name, bool WireCan = false, bool Wire = false, bool Net = true)
{
    /// <summary>The next call can come without Bluetooth.</summary>
    public bool ByWire => Wire && Net;

    public static readonly PhoneCallView Unknown = new(false, true, true, true, false, false, "");

    /// <summary>Whether its hands-free link to this laptop is up; null when it can't tell (it may not look, or doesn't recognise this laptop).</summary>
    public bool? HandsFree => Known && Bluetooth && Allowed && Paired ? Linked : null;

    public static PhoneCallView Parse(JsonObject m)
    {
        bool B(string k) => m[k] is JsonValue v && v.TryGetValue(out bool b) && b;
        string name = m["name"]?.ToString() ?? "";
        return new(true, B("bt"), B("allowed"), B("paired"), B("linked"), B("sound"), name.Length > 100 ? name[..100] : name, B("wireCan"), B("wire"));
    }
}

/// <summary>
/// Talking through this laptop. The sound comes over the cable or Wi-Fi (<see cref="CallWire"/>), or over Bluetooth:
/// for that this starts the small second Nyx that holds the hands-free role (<see cref="CallSoundHost"/>), keeps it
/// going, and puts what it says together with what the phone says.
/// </summary>
/// <param name="wire">The way without Bluetooth.</param>
public sealed class CallSound(CallWire? wire = null)
{
    public event Action? Changed;

    CallSoundStep _step = CallSoundStep.Off;
    PhoneCallView _phone = PhoneCallView.Unknown;
    NamedPipeServerStream? _pipe;
    CallPipe? _helper;
    List<string> _macs = new(), _names = new();
    DateTime _started;
    int _run, _quickEnds;
    bool _sure, _deaf;
    TaskCompletionSource<bool>? _answered, _held;

    /// <summary>"Talk through this laptop" is switched on.</summary>
    public bool Wanted { get; set; }
    /// <summary>Without Bluetooth, wherever the phone can do that: unless you picked Bluetooth.</summary>
    public bool WantWire { get; set; } = true;
    /// <summary>How your mic gets into this phone's calls that way, and whether somebody has said it works.</summary>
    public (CallWay Way, bool Sure) MicWay { get; set; }
    public CallWire? Wire => wire;
    /// <summary>The next call comes without Bluetooth.</summary>
    public bool ByWire => wire != null && WantWire && _phone.ByWire;
    /// <summary>The second Nyx was started, whatever has become of it.</summary>
    public bool Started { get; private set; }

    public string Note { get; private set; } = "";
    /// <summary>The phone Windows knows, by name, when it's only a guess that it's this one; else empty.</summary>
    public string Guess { get; private set; } = "";
    /// <summary>Windows sees a call it can move (over Bluetooth, that is).</summary>
    public bool CallLive { get; private set; }
    bool _here, _muted;
    /// <summary>A call's sound is on this laptop, and whether your mic is off for it.</summary>
    public bool Here => _here || wire is { Here: true };
    public bool Muted => wire is { On: true } ? wire.Muted : _muted;
    /// <summary>That call is on hold and no other one is on: nobody hears anybody.</summary>
    public bool Held { get; private set; }

    public PhoneCallView Phone { get => _phone; set { _phone = value; SendPhone(); Changed?.Invoke(); } }

    /// <summary>(A call Windows can see came over the hands-free link, whatever anybody says about it.)</summary>
    public CallSoundStep Step
    {
        get
        {
            var step = CallLive && _step == CallSoundStep.Waiting ? CallSoundStep.Ready : Settle(_step, _phone);
            if (_deaf && step == CallSoundStep.Ready) step = CallSoundStep.Deaf;
            return Wanted ? Choose(step, _phone, WantWire) : step;
        }
    }

    /// <summary>
    /// The way without Bluetooth comes first, if this phone can do it and you haven't picked the other one.
    /// Until it's there (that takes the cable once) Bluetooth will do, where it works.
    /// </summary>
    internal static CallSoundStep Choose(CallSoundStep bluetooth, PhoneCallView phone, bool wire)
    {
        if (!wire || phone is { Known: true, WireCan: false } || bluetooth == CallSoundStep.Ready || bluetooth == CallSoundStep.Deaf && !phone.ByWire) return bluetooth;
        if (!phone.Known) return bluetooth is CallSoundStep.Off or CallSoundStep.NeedsSetup ? CallSoundStep.Unlinked : bluetooth;
        return phone.ByWire ? CallSoundStep.Ready : phone.Wire ? CallSoundStep.NoNetwork : CallSoundStep.PlugIn;
    }

    /// <summary>
    /// A call is on that Windows hasn't noticed, though the link is up. It won't notice the next one
    /// either: that takes a restart of the laptop's Bluetooth (or a call it does see after all).
    /// </summary>
    public void DidntNotice() { if (Step == CallSoundStep.Ready && !CallLive && !ByWire) { _deaf = true; Changed?.Invoke(); } }

    /// <summary>
    /// Both sides together. When the phone says calls can't reach this laptop they can't, because Windows
    /// goes on offering its line after the phone has gone. (That they can is the helper's to say: the phone
    /// may be linked while Windows has no line for it.) And only the phone can say its own Bluetooth is off.
    /// </summary>
    internal static CallSoundStep Settle(CallSoundStep laptop, PhoneCallView phone)
    {
        if (!phone.Known) return laptop;
        if (laptop is CallSoundStep.Waiting or CallSoundStep.Ready or CallSoundStep.NotPaired && !phone.Bluetooth) return CallSoundStep.PhoneBluetoothOff;
        return laptop == CallSoundStep.Ready && phone.HandsFree == false ? CallSoundStep.Waiting : laptop;
    }

    void Set(CallSoundStep step, string note = "") { _step = step; Note = note; _deaf &= step == CallSoundStep.Ready; Changed?.Invoke(); }

    public void SettingUp() => Set(CallSoundStep.SettingUp);
    public void Fail(string why) => Set(CallSoundStep.Failed, why);

    /// <summary>Which phone it's for, by every name and address known for it.</summary>
    /// <param name="sure">One of the names is what the phone itself says its Bluetooth is called.</param>
    public void Take(IEnumerable<string> macs, IEnumerable<string> names, bool sure)
    {
        var m = macs.Where(x => x.Length > 0).Distinct().ToList(); var n = names.Where(x => x.Length > 0).Distinct().ToList();
        if (_helper != null && m.SequenceEqual(_macs) && n.SequenceEqual(_names) && sure == _sure) return;
        _macs = m; _names = n; _sure = sure;
        SendTake();
    }

    void SendTake() => Send(new JsonObject { ["do"] = "take", ["macs"] = Array(_macs), ["names"] = Array(_names), ["sure"] = _sure });
    static JsonArray Array(IEnumerable<string> all) => new(all.Select(x => (JsonNode)x!).ToArray());

    /// <param name="after">In that many seconds: the phone's Bluetooth has just come on, and is busy with itself first.</param>
    public void Look(int after = 0) => Send(new JsonObject { ["do"] = "look", ["after"] = after });
    void SendPhone() => Send(new JsonObject { ["do"] = "phone", ["linked"] = _phone.HandsFree });

    public void Sound(bool here)
    {
        if (here && ByWire && !CallLive) { wire!.Begin(MicWay.Way, MicWay.Sure); return; } // (a call Windows has is moved by Windows)
        wire?.End();
        Send(new JsonObject { ["do"] = "sound", ["here"] = here });
    }

    /// <summary>
    /// Answers the ringing call over the hands-free link. False when that didn't work: the phone app can still do it.
    /// (Pressed again meanwhile it's true: the first press is still at it, and only that one may turn to the phone app.)
    /// </summary>
    public async Task<bool> AnswerAsync()
    {
        if (_helper == null) return false;
        if (_answered != null) return true;
        _answered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try { return await AskAsync("answer", _answered, 3000); }
        finally { _answered = null; }
    }

    /// <summary>Puts the call you're in on hold: another one is about to be dialled.</summary>
    public async Task<bool> HoldAsync()
    {
        if (_helper == null) return false;
        _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return await AskAsync("hold", _held, 5000);
    }

    async Task<bool> AskAsync(string what, TaskCompletionSource<bool> done, int ms)
    {
        Send(new JsonObject { ["do"] = what });
        return await Task.WhenAny(done.Task, Task.Delay(ms)) == done.Task && await done.Task;
    }

    public void Resume() => Send(new JsonObject { ["do"] = "resume" });

    public void Mute(bool on) { if (wire is { On: true }) wire.Muted = on; else Send(new JsonObject { ["do"] = "mute", ["on"] = on }); }
    public void CallOver() { wire?.Over(); Send(new JsonObject { ["do"] = "over" }); }

    /// <summary>To the second Nyx, when it's running (it's told the rest as it starts).</summary>
    void Send(JsonObject o) => _helper?.Send(o);

    /// <summary>Starts the second Nyx, and again if it ends by itself (a few times, then it says so).</summary>
    public async void Start()
    {
        Started = true;
        int run = ++_run;
        Close();
        _quickEnds = 0;
        while (run == _run)
        {
            Set(CallSoundStep.Starting);
            string? why = await RunOnceAsync(run);
            if (run != _run) return;
            if (why == "setup") { Set(CallSoundStep.NeedsSetup); return; }
            Diag.Log("call sound: the helper ended" + (why == null ? "" : " (" + why + ")"));
            CallLive = _here = _muted = Held = false;
            _quickEnds = DateTime.UtcNow - _started > TimeSpan.FromMinutes(5) ? 0 : _quickEnds + 1;
            if (_quickEnds >= 3) { Set(CallSoundStep.Failed, "Call sound stopped three times in a row" + (why == null ? "." : " (" + why + ").")); return; }
            Set(CallSoundStep.Starting);
            await Task.Delay(TimeSpan.FromSeconds(3 * _quickEnds));
        }
    }

    /// <summary>Bluetooth isn't needed: the phone's calls are none of Windows' business any more.</summary>
    public void Rest()
    {
        Started = false;
        _run++;
        Close();
        CallLive = _here = _muted = Held = false;
        Set(CallSoundStep.Off);
    }

    public void Stop() { Wanted = false; wire?.Over(); Rest(); }

    void Close()
    {
        var p = _pipe;
        _pipe = null; _helper = null;
        try { p?.Dispose(); } catch { } // the second Nyx ends when its pipe does
    }

    /// <summary>One life of the second Nyx: null when it ended, "setup" without an identity, else why it couldn't start.</summary>
    async Task<string?> RunOnceAsync(int run)
    {
        _started = DateTime.UtcNow;
        var aumid = await Task.Run(CallIdentity.Aumid);
        if (aumid == null) return "setup";
        if (run != _run) return null;
        string name = "NyxCall-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _pipe = pipe;
        try
        {
            await Task.Run(() => ((IApplicationActivationManager)new ApplicationActivationManager())
                .ActivateApplication(aumid, CallSoundHost.Arg + " " + name, 2 /* no error windows */, out _));
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30))) await pipe.WaitForConnectionAsync(limit.Token);
            if (run != _run) return null; // switched off meanwhile
            await TalkAsync(pipe);
            return null;
        }
        catch (OperationCanceledException) { return "it didn't start"; }
        catch (COMException ex) { return "Windows didn't start it, 0x" + ex.HResult.ToString("X8"); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return null; }
        finally
        {
            if (ReferenceEquals(_pipe, pipe)) { _pipe = null; _helper = null; }
            try { pipe.Dispose(); } catch { }
        }
    }

    /// <summary>Everything the two say to each other, until the second Nyx is gone.</summary>
    internal async Task TalkAsync(Stream pipe)
    {
        int run = _run;
        using var helper = new CallPipe(pipe);
        _helper = helper;
        SendPhone();
        SendTake();
        await helper.ReadAsync(o => { if (run == _run) On(o); });
    }

    internal void On(JsonObject o)
    {
        bool B(string k) => o[k] is JsonValue v && v.TryGetValue(out bool b) && b;
        switch (o["is"]?.ToString())
        {
            case "log": Diag.Log("call sound: " + o["text"]); break;
            case "step" when Enum.TryParse(o["step"]?.ToString(), out CallSoundStep step):
                Guess = o["guess"]?.ToString() ?? "";
                if (step != _step) Diag.Log("call sound: " + step);
                Set(step, o["note"]?.ToString() ?? "");
                break;
            case "answered": _answered?.TrySetResult(B("ok")); break;
            case "held": _held?.TrySetResult(B("ok")); break;
            case "call":
                CallLive = B("live"); _here = B("here"); _muted = B("muted"); Held = B("held"); _deaf &= !CallLive;
                Changed?.Invoke();
                break;
        }
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] class ApplicationActivationManager { }
    [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationActivationManager
    {
        void ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string aumid, [MarshalAs(UnmanagedType.LPWStr)] string arguments, int options, out uint pid);
    }
}

/// <summary>What the button beside call sound does.</summary>
public enum CallSoundAct { None, TurnOn, LaptopBluetooth, RestartBluetooth, BluetoothSettings, PrivacySettings, Again, MirrorPage, Helper }

/// <summary>The words for each step: what's going on, and the one thing to do about it.</summary>
public static class CallSoundWords
{
    /// <param name="blocker">Another program known to hold the phone's calls, if one is running.</param>
    /// <param name="guess">The phone Windows knows, when nothing says it's this one: what Windows does is about that one.</param>
    /// <param name="uses">What a call would be heard on, and which mic it takes (<see cref="Uses"/>).</param>
    /// <param name="wire">Ready without Bluetooth.</param>
    public static (string Text, string Button, CallSoundAct Act) For(CallSoundStep step, string phone, string laptop, string note = "", string blocker = "", bool canMove = true, string guess = "", string uses = "", bool wire = false)
    {
        if (uses.Length == 0) uses = Uses(null, null);
        if (phone.Length == 0) phone = "your phone";
        string Phone = char.ToUpper(phone[0]) + phone[1..], known = guess.Length > 0 ? guess : phone;
        return step switch
        {
            CallSoundStep.Off => ($"Talk through this laptop, with its own mic and speakers or with your headset. Until then a call's sound stays on {phone}; answering and dialling from here work either way.", "Turn on", CallSoundAct.TurnOn),
            CallSoundStep.PlugIn when note == "allow" => ($"Unlock {phone}: Android asks there whether this laptop may use USB debugging. Tick Always allow and tap Allow.", "", CallSoundAct.None),
            CallSoundStep.PlugIn when note == "adb" => ("This takes the phone's cable once, and adb, the small tool for it. That comes with scrcpy: get it on the Mirror page, then plug the phone in.", "Open Mirror page", CallSoundAct.MirrorPage),
            CallSoundStep.PlugIn when note == "failed" => ($"Nyx's helper didn't start on {phone}. Leave the cable in, unlock the phone and press Try again.", "Try again", CallSoundAct.Helper),
            CallSoundStep.PlugIn => ($"Plug {phone} in for a moment, with USB debugging on (Calls on laptop, in Nyx on the phone, says how). Nyx then starts a small helper there, and calls come to this laptop over Wi-Fi or the cable, without Bluetooth. Leave USB debugging on; when the phone has been restarted, plug it in once more.", "", CallSoundAct.None),
            CallSoundStep.Unlinked => ($"Ready here. Calls can use this laptop as soon as {phone} is linked.", "", CallSoundAct.None),
            CallSoundStep.NoNetwork => ($"{Phone} is linked over Bluetooth only at the moment. Calls can use this laptop once it's on the same Wi-Fi, or plugged in with USB cable picked at the top right.", "", CallSoundAct.None),
            CallSoundStep.NeedsSetup => ("Windows hands calls only to apps it knows. Nyx can introduce itself: Windows asks once whether Nyx may make changes. Press Yes.", "Set up", CallSoundAct.TurnOn),
            CallSoundStep.SettingUp => ("Setting it up. If Windows asks whether Nyx may make changes, press Yes. It only happens this once.", "", CallSoundAct.None),
            CallSoundStep.Starting => ("Starting…", "", CallSoundAct.None),
            CallSoundStep.NoBluetooth => ("Windows sees no Bluetooth on this laptop, and that's how calls get here from this phone. A small USB Bluetooth adapter adds it.", "Look again", CallSoundAct.Again),
            CallSoundStep.LaptopBluetoothOff => ("Bluetooth is off on this laptop, and that's how calls get here from this phone.", "Turn Bluetooth on", CallSoundAct.LaptopBluetooth),
            CallSoundStep.PhoneBluetoothOff => ($"Bluetooth is off on {phone}. Switch it on there, and calls can use this laptop.", "Look again", CallSoundAct.Again),
            CallSoundStep.NotPaired => ($"{Phone} isn't paired with this laptop over Bluetooth yet. On the phone, open Bluetooth and tap Pair new device. Then press Add device in Windows' Bluetooth settings, pick the phone, and check that both show the same code.", "Bluetooth settings", CallSoundAct.BluetoothSettings),
            CallSoundStep.WhichPhone => ($"Windows knows several phones for calls ({note}) and Nyx can't tell which one is yours. Remove the old ones in Windows' Bluetooth settings.", "Bluetooth settings", CallSoundAct.BluetoothSettings),
            CallSoundStep.TakenByOther => ((blocker.Length > 0 ? $"{blocker} has {known}'s calls, and only one app can. Switch that off, then try again." : $"Another app has {known}'s calls, and only one can.")
                + $" If it stays like this, remove {known} in Windows' Bluetooth settings and pair it again.", "Try again", CallSoundAct.Again),
            CallSoundStep.PrivacyOff => ("Windows is keeping phone calls from apps. Switch on Phone calls on its privacy page (both switches at the top).", "Open that page", CallSoundAct.PrivacySettings),
            CallSoundStep.NotTaken => ($"Windows didn't hand over {known}'s calls. Remove it in Windows' Bluetooth settings, pair it again and allow calls when the phone asks.", "Bluetooth settings", CallSoundAct.BluetoothSettings),
            CallSoundStep.Waiting when guess.Length > 0 => ($"Waiting for {guess}, the only phone Windows is paired with for calls. If that's an old one, remove it in Windows' Bluetooth settings and pair {phone}. If it's the right one, open Bluetooth on it and tap {laptop}.", "Bluetooth settings", CallSoundAct.BluetoothSettings),
            CallSoundStep.Waiting => ($"Ready here, waiting for {phone} over Bluetooth. On the phone, open Bluetooth and tap {laptop}."
                + (note == "long" ? " If it never connects: lay the phone right beside this laptop, and switch Bluetooth off and on, on both. If it only works that close, this laptop's Bluetooth is weak; a small USB Bluetooth adapter gets around that." : ""), "Try now", CallSoundAct.Again),
            CallSoundStep.Ready when wire => ($"On. Calls you answer or dial here use {uses}. For a call on the phone, press Sound here while it's on. They come over Wi-Fi or the cable, so Bluetooth can stay off.", "", CallSoundAct.None),
            CallSoundStep.Ready => (canMove
                ? $"On. Calls you answer or dial here use {uses}. For a call on the phone, press Sound here while it's on, or pick {laptop} in the phone's own call screen."
                : $"On. During a call, pick {laptop} in the phone's own call screen (the speaker or Bluetooth button).", "", CallSoundAct.None),
            CallSoundStep.Deaf => ($"Windows doesn't notice {known}'s calls at the moment. Restarting this laptop's Bluetooth fixes that. (A Bluetooth mouse or earphones drop out for a few seconds.)", "Restart Bluetooth", CallSoundAct.RestartBluetooth),
            _ => (note.Length > 0 ? note : "Call sound stopped. Try once more.", "Try again", CallSoundAct.TurnOn)
        };
    }

    /// <summary>When a call's sound didn't come without Bluetooth, or went away again.</summary>
    /// <param name="why">From this laptop: silent, unreachable, cable, lost. From the phone: helper, network, none, emergency. "trouble": its helper runs, but gets nowhere.</param>
    public static (string Title, string Body) WireEnded(string why, bool heard) =>
        why == "emergency" ? ("This call stays on your phone", "Emergency calls aren't moved.")
        : (heard ? "The sound is back on your phone" : "The sound stayed on your phone", why switch
        {
            "unreachable" => StreamDoor.Blocked,
            "cable" => "Nyx couldn't get through the cable. Check that it's in, and that USB debugging is still on.",
            "network" => "It's linked over Bluetooth only. Put both on the same Wi-Fi, or plug the phone in and pick USB cable at the top right.",
            "helper" => "Nyx's helper on the phone stopped. Plug the phone in for a moment: that starts it again.",
            "trouble" => "This phone doesn't let Nyx's helper at a call's sound. Try Use Bluetooth instead, on the Calls page.",
            _ => "Press Sound here to try again, or go on talking on the phone."
        });

    /// <summary>When a call's sound stayed where it was. (A pop-up: two lines at most.)</summary>
    /// <param name="seen">Windows knows about the call: then the phone's own call screen can still send it over. If not, only a restart of Bluetooth opens its ears again.</param>
    public static (string Title, string Body) DidntMove(bool toLaptop, bool seen, string laptop) =>
        !toLaptop ? ("The sound stayed on this laptop", "Open the call on the phone and pick its own speaker there.")
        : ("The sound stayed on your phone", seen
            ? $"Windows didn't bring it over. Open the call on the phone and pick {laptop} there."
            : "Windows doesn't notice this call. Restarting this laptop's Bluetooth fixes that.");

    /// <summary>A quiet mic is the usual reason the other side can hardly hear you (a phone can leave it turned down).</summary>
    public static string MicNote(float? level, bool muted, SoundPlace? mic = null)
    {
        string its = Own(mic) is { } name ? "The microphone of " + name : "This laptop's microphone";
        return muted ? its + " is switched off in Windows, so nobody would hear you."
            : level is < 0.35f ? $"{its} is turned down to {Math.Round(level.Value * 100)}%, so people may hardly hear you." : "";
    }

    /// <summary>"this laptop's mic and speakers", or the headset you chose in Windows.</summary>
    public static string Uses(SoundPlace? output, SoundPlace? mic)
    {
        string? o = Own(output), m = Own(mic);
        if (o == m) return o == null ? "this laptop's mic and speakers" : o + ", your default in Windows";
        return (o ?? "this laptop's speakers") + " and " + (m == null ? "this laptop's mic" : "the mic of " + m) + ", your defaults in Windows";
    }

    /// <summary>Its name, when it's something other than the laptop itself.</summary>
    static string? Own(SoundPlace? p) => p is { IsLaptop: false, Unit.Length: > 0 } ? p.Unit : null;
}
