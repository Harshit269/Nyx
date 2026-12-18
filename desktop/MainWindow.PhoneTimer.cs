using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// The island's timer on the phone too, as a live update there. The phone counts it down
/// itself, so this says only when it starts, stops, is paused or moved; the phone's buttons on it
/// (pause, a minute more, stop) come back here.
/// </summary>
public partial class MainWindow
{
    string _timerSent = "";
    long _timerEndSent; // when it ends, on the same steady clock as the timer

    void InitPhoneTimer()
    {
        IslandData.Changed += () => SendTimer(force: false);
        IslandData.TimerDone += () => { _timerSent = ""; _ = SendDone(3); };
    }

    /// <summary>"Time's up" to the phone, tried again a few times if the link hiccups.</summary>
    async Task SendDone(int tries)
    {
        for (int i = 0; i < tries && _client.IsConnected; i++)
        {
            if (await _client.TrySendAsync(new JsonObject { ["t"] = "pc_timer", ["done"] = true })) return;
            await Task.Delay(3000);
            if (IslandData.TimerActive) return; // set going again meanwhile: that's the news now
        }
    }

    /// <summary>Tells the phone where the timer is, when that's news (or always, right after linking).</summary>
    void SendTimer(bool force)
    {
        if (!_client.IsConnected) { _timerSent = ""; return; }
        bool on = IslandData.TimerActive, running = IslandData.TimerRunning;
        int left = IslandData.TimerLeft, set = IslandData.TimerSet;
        string key = !on ? "off" : running ? "run|" + set : "pause|" + left + "|" + set;
        long end = Environment.TickCount64 + left * 1000L;
        // while it runs only a moved end is news: a second ticking by isn't
        bool moved = running && Math.Abs(end - _timerEndSent) > 1500;
        if (!force && key == _timerSent && !moved) return;
        if (!force && key == "off" && _timerSent == "") return; // never sent anything, nothing to take back
        _timerSent = key;
        _timerEndSent = end;
        _ = Send(key);

        async Task Send(string sentKey)
        {
            bool ok = await _client.TrySendAsync(new JsonObject { ["t"] = "pc_timer", ["on"] = on, ["running"] = running, ["left"] = left, ["set"] = set });
            if (ok || _timerSent != sentKey) return;
            _timerSent = "?"; // not delivered: the next call tries again (even an "off": "?" is not "never sent")
            await Task.Delay(3000);
            if (_timerSent == "?") SendTimer(force: false); // and if nothing else changes, once more by itself
        }
    }

    /// <summary>The phone's buttons on its live update.</summary>
    static void TimerCommand(string cmd)
    {
        switch (cmd)
        {
            case "toggle": IslandData.TimerToggle(); break; // from a phone with an older Nyx
            case "pause": if (IslandData.TimerRunning) IslandData.TimerToggle(); break;
            case "resume": if (!IslandData.TimerRunning && IslandData.TimerActive) IslandData.TimerToggle(); break;
            case "add": IslandData.TimerAdd(60); break;
            case "reset": IslandData.TimerReset(); break;
        }
    }
}
