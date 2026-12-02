using System.Text.Json.Nodes;
using System.Windows;

namespace PhoneBridge;

/// <summary>The phone's Mousepad: pointer, keyboard, media keys and slides.</summary>
public partial class MainWindow
{
    DateTime _remoteRefusedAt;
    /// <summary>"Allow control from the phone", readable from the link's thread.</summary>
    bool _allowControl;
    readonly object _controlGate = new();

    readonly PointerPump _pump = new(RemoteInput.Move, m => RemoteInput.Handle(m), RemoteInput.ReleaseAll);

    partial void RemoteGone() => _pump.Release();

    void AllowControlChanged()
    {
        bool on = AllowControlBox.IsChecked == true;
        lock (_controlGate) // nothing slips in after the letting go
        {
            _allowControl = on;
            if (!on) _pump.Release(); // at once, mid-drag too
        }
    }

    /// <summary>On the link's own thread, not the window's: the pointer doesn't wait for anything Nyx is drawing.</summary>
    void RemoteFromPhone(JsonObject m)
    {
        bool trusted = _client.IsVerified || (_client.Kind == "Bluetooth" && PairStore.Find(_phoneId) != null);
        lock (_controlGate) if (trusted && _allowControl) { _pump.Add(m); return; }
        if (DateTime.UtcNow - _remoteRefusedAt <= TimeSpan.FromSeconds(5)) return;
        _remoteRefusedAt = DateTime.UtcNow;
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "remote_off" });
    }
}
