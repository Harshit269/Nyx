using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>This laptop's sound on the phone: beside the second screen, or on its own (the phone as a speaker).</summary>
public partial class MainWindow
{
    LaptopSound? _sound;
    Task _soundRun = Task.CompletedTask;
    bool _listen;           // the phone is this laptop's speaker, second screen or not
    bool _phoneCanListen;   // its Nyx can (1.15 on)
    bool _soundWayReady;
    string _soundTold = "";
    DispatcherTimer? _soundLeft;

    static SoundWay SoundWayNow => SoundSplit.Way(AppPrefs.GetText("soundWay", "")) ?? SoundWay.Window;
    bool ScreenOn => _screen?.Running == true && _screenTarget != null;

    void InitLaptopSound()
    {
        LaptopSound.Ours = true; // a second Nyx that only wakes this one mustn't touch the sound
        (SoundWayNow switch { SoundWay.Phone => SoundAllPhone, SoundWay.Laptop => SoundAllLaptop, _ => SoundByWindow }).IsChecked = true;
        _soundWayReady = true;
        RefreshLaptopSound();
        // a program that a Nyx before this one left turned down may only be opened later on
        void GiveBack() { if (_sound?.Running != true && LaptopSound.AnyLeftDown) Task.Run(LaptopSound.RestoreAll); }
        GiveBack();
        _soundLeft = new DispatcherTimer(TimeSpan.FromSeconds(15), DispatcherPriority.Background, (_, _) => GiveBack(), Dispatcher);
    }

    /// <summary>What the offer of a second screen says about sound. A phone with an older Nyx reads only the first.</summary>
    void AddSound(JsonObject offer)
    {
        offer["sound"] = !NothingThere;
    }

    void SoundWay_Checked(object sender, RoutedEventArgs e)
    {
        if (_soundWayReady && sender is RadioButton { Tag: string way }) SetSoundWay(SoundSplit.Way(way));
    }

    void SetSoundWay(SoundWay? to, bool ask = true)
    {
        if (to is not { } way || way == SoundWayNow) return;
        _wayBefore = null;
        AppPrefs.SetText("soundWay", SoundSplit.Name(way));
        Diag.Log("laptop sound: " + SoundSplit.Name(way));
        (way switch { SoundWay.Phone => SoundAllPhone, SoundWay.Laptop => SoundAllLaptop, _ => SoundByWindow }).IsChecked = true;
        FollowSound();
        if (ask && ScreenOn && _sound?.Running != true && way != SoundWay.Laptop) AskPhoneToHear(true);
        // an older Nyx there doesn't understand what follows, and would say that it plays
        if (!_phoneCanListen && NothingThere)
        {
            _soundBack = false;
            if (ScreenOn && _sound?.Running == true) { AskPhoneToHear(false); _sound.Stop(); }
        }
        TellSound();
    }

    /// <summary>As chosen, no program plays on the phone.</summary>
    static bool NothingThere => SoundWayNow == SoundWay.Laptop && !LaptopSound.Chosen().ContainsValue(true);

    void AskPhoneToHear(bool on, string why = "") => _ = _client.TrySendAsync(new JsonObject { ["t"] = "screen_sound", ["on"] = on, ["why"] = why });

    /// <summary>With the second screen as you chose; without it the phone plays all but what you keep here.</summary>
    void FollowSound() => _sound?.Follow(ScreenOn ? SoundWayNow : SoundWay.Phone, () => ScreenOn ? _screen?.Bounds : null);

    async Task StartScreenSound(int port, string key64, bool listen)
    {
        string ip = PhoneIpBox.Text.Trim();
        byte[] key;
        try { key = Convert.FromBase64String(key64); } catch (FormatException) { return; }
        if (key.Length != 32 || port is <= 0 or > 65535 || !InputCheck.IsIPv4(ip)) return;
        if (listen && ShotsTrusted) _listen = true;
        if (!ScreenOn && !_listen) return;
        // a phone with an older Nyx can't choose: it asked for the sound, so it gets it
        if (!_phoneCanListen && NothingThere) SetSoundWay(SoundWay.Phone);
        _sound?.Stop();
        var s = _sound = new LaptopSound(key);
        await _soundRun; // the last one turns everything up again first
        if (_sound != s || !ScreenOn && !_listen) return;
        s.Ended += why => Dispatcher.BeginInvoke(() =>
        {
            Diag.Log("laptop sound: ended" + (why == null ? "" : ", " + why));
            if (_sound != s) return; // the next one is on already
            bool speaker = _listen;
            if (why != null) NotListening();
            RefreshLaptopSound();
            if (why != null && speaker) LaptopSoundState.Text = why;
        });
        s.Changed += () => Dispatcher.BeginInvoke(() => 
        {
            if (_sound != s) return;
            RefreshLaptopSound();
            TellSound();
            // everything here goes there: the phone's own sound would go round in circles
            if (s.CanSplit || _audio?.Running != true) return;
            _audio.Stop();
            _ = _client.TrySendAsync(new JsonObject { ["t"] = "audio_stop" });
            RefreshAudio();
        });
        Diag.Log("laptop sound: started" + (_listen ? ", the phone is the speaker" : ""));
        _soundTold = "";
        FollowSound();
        _soundRun = s.RunAsync(ip, port);
        RefreshLaptopSound();
        TellSound();
        RefreshCallSound(); // a call that's on this laptop comes first: this one goes on after it
        await _soundRun;
    }

    /// <summary>The second screen is over: its sound too, unless the phone was the speaker already.</summary>
    void EndScreenSound()
    {
        if (_listen) FollowSound(); else _sound?.Stop();
        RefreshLaptopSound();
    }

    // ------------------------------------------------------------ the phone as a speaker

    async void Listen_Click(object sender, RoutedEventArgs e)
    {
        if (_listen)
        {
            StopListening();
            await _client.TrySendAsync(new JsonObject { ["t"] = "listen", ["on"] = false });
            return;
        }
        string? problem =
            !_client.IsConnected ? "Connect your phone first."
            : _client.Kind == "Bluetooth" ? "This needs the Wi-Fi link."
            : !_phoneCanListen ? "Update Nyx on your phone first."
            : !InputCheck.IsIPv4(PhoneIpBox.Text.Trim()) ? "The phone's Wi-Fi address isn't known yet. Reconnect the phone."
            : null;
        const string starting = "Starting on your phone…";
        LaptopSoundState.Text = problem ?? starting;
        if (problem != null) return;
        if (ScreenOn && SoundWayNow is var before and not SoundWay.Phone) // (the choice below counts then, and shows it)
        {
            SetSoundWay(SoundWay.Phone);
            _wayBefore = before;
        }
        await _client.TrySendAsync(new JsonObject { ["t"] = "listen", ["on"] = true });
        await Task.Delay(TimeSpan.FromSeconds(12));
        if (!_closing && LaptopSoundState.Text == starting) LaptopSoundState.Text = "Your phone didn't start it. Try once more.";
    }

    /// <summary>Said by the phone, while the sound is on already.</summary>
    void OnListen(bool on)
    {
        if (!on) { StopListening(); return; }
        if (_sound?.Running != true || !ShotsTrusted) return;
        _listen = true;
        FollowSound();
        RefreshLaptopSound();
        TellSound();
    }

    /// <summary>What was chosen before "Play on the phone" changed it: it counts again afterwards.</summary>
    SoundWay? _wayBefore;

    void NotListening()
    {
        _listen = false;
        if (_wayBefore is { } way) SetSoundWay(way, ask: false); // (it just ended there: not on again by itself)
    }

    void StopListening()
    {
        NotListening();
        if (ScreenOn) FollowSound(); else { _soundBack = false; _sound?.Stop(); }
        RefreshLaptopSound();
        TellSound();
    }

    // ------------------------------------------------------------ on screen here, and on the phone

    /// <summary>One program in the list. (Not a record: two rows are never "the same", or Windows mixes up their buttons.)</summary>
    public sealed class SoundRow(SoundApp app)
    {
        public string Id => app.Id;
        public string Group => "sound " + app.Id;
        public string Name => app.Name;
        public string Where => app.OnPhone ? "On the phone" : app.Call ? "In a call: stays here" : app.Kept ? "Can't be sent: stays here" : app.Silent ? "Its own volume is at 0" : "Here";
        public int Choice { get; set; } = app.Set switch { true => 1, false => 2, _ => 0 };
        public bool Auto => Choice == 0;
        public bool Phone => Choice == 1;
        public bool Laptop => Choice == 2;
        public string AutoName => Name + ": automatic";
        public string PhoneName => Name + ": on the phone";
        public string LaptopName => Name + ": on the laptop";
    }

    string _soundShown = "";

    void RefreshLaptopSound()
    {
        bool on = _sound?.Running == true;
        ListenBtn.Content = _listen ? "Stop" : "Play on the phone";
        var apps = on ? _sound!.Apps : [];
        string now = on + "|" + _listen + "|" + _sound?.CanSplit + "|" + string.Join("|", apps);
        if (now == _soundShown) return;
        _soundShown = now;
        SoundAppsList.ItemsSource = apps.Select(a => new SoundRow(a)).ToList();
        SoundAppsList.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        LaptopSoundState.Text = !on ? "" : !_sound!.CanSplit ? "This Windows can't tell programs apart, so everything plays on both."
            : apps.Count > 0 ? "" : "Play something: each program shows up here, to be sent to the phone or kept here.";
    }

    void SoundApp_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { DataContext: SoundRow row, Tag: string tag } || row.Choice.ToString() == tag) return;
        row.Choice = int.Parse(tag); // the list is only made anew once it has changed sides
        _sound?.Choose(row.Id, tag switch { "1" => true, "2" => false, _ => null });
    }

    void TellSound()
    {
        if (_sound is not { Running: true } s) return;
        var state = new JsonObject
        {
            ["t"] = "screen_sound_state", ["way"] = SoundSplit.Name(SoundWayNow), ["split"] = s.CanSplit, ["listen"] = _listen,
            ["apps"] = new JsonArray(s.Apps.Select(a => (JsonNode)new JsonObject
            {
                ["id"] = a.Id, ["name"] = a.Name, ["phone"] = a.OnPhone, ["call"] = a.Call, ["kept"] = a.Kept, ["silent"] = a.Silent,
                ["set"] = a.Set switch { true => "phone", false => "laptop", _ => "auto" }
            }).ToArray())
        };
        string text = state.ToJsonString();
        if (text == _soundTold) return;
        _soundTold = text;
        _ = _client.TrySendAsync(state);
    }

    /// <summary>Chosen on the phone.</summary>
    void OnSoundChoice(JsonObject m)
    {
        SetSoundWay(SoundSplit.Way(S(m, "way")));
        if (S(m, "app") is { Length: > 0 } app && S(m, "to") is "phone" or "laptop" or "auto")
            _sound?.Choose(app, S(m, "to") switch { "phone" => true, "laptop" => false, _ => null });
    }
}
