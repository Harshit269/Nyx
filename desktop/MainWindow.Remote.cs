using System.Text.Json.Nodes;
using System.Windows;

namespace PhoneBridge;

/// <summary>The phone's Mousepad: pointer, keyboard, media keys and slides; and its Controller.</summary>
public partial class MainWindow
{
    DateTime _remoteRefusedAt;
    /// <summary>"Allow control from the phone", readable from the link's thread.</summary>
    bool _allowControl;
    readonly object _controlGate = new();

    readonly PointerPump _pump = new(RemoteInput.Move, m => RemoteInput.Handle(m), RemoteInput.ReleaseAll);

    PhonePad? _padMade;
    PhonePad Pad => _padMade ??= new(() => new ViGEmPort(), m => _ = _client.TrySendAsync(m));

    void RemoteGone() { _pump.Release(); _padMade?.Release(); }

    void AllowControlChanged()
    {
        bool on = AllowControlBox.IsChecked == true;
        lock (_controlGate) // nothing slips in after the letting go
        {
            _allowControl = on;
            if (!on) RemoteGone(); // at once, mid-drag too
        }
    }

    /// <summary>On the link's own thread, not the window's: the pointer doesn't wait for anything Nyx is drawing.</summary>
    void RemoteFromPhone(JsonObject m)
    {
        bool trusted = _client.IsVerified || (_client.Kind == "Bluetooth" && PairStore.Find(_phoneId) != null);
        lock (_controlGate) if (trusted && _allowControl)
        {
            if (PhonePad.Is(m["t"]?.ToString())) Pad.Add(m); else _pump.Add(m);
            return;
        }
        // (once is enough while a finger moves, but a controller being plugged in waits for its answer)
        if (m["t"]?.ToString() != "pad_on" && DateTime.UtcNow - _remoteRefusedAt <= TimeSpan.FromSeconds(5)) return;
        _remoteRefusedAt = DateTime.UtcNow;
        _ = _client.TrySendAsync(new JsonObject { ["t"] = "remote_off" });
    }

    /// <summary>Whether games can see the phone as a controller; looked up when Settings opens.</summary>
    async Task RefreshPadDriver()
    {
        bool there = await Task.Run(ViGEmPort.Installed);
        PadDriverState.Text = there
            ? "Ready. Open Controller on the phone, and games see an Xbox or PS4 controller."
            : "Games need the free ViGEmBus driver to see the phone as a controller. Press Get the controller driver: Nyx installs it with Windows' winget (Windows asks once). Everything else in Nyx works without it.";
        PadDriverBtn.Visibility = there ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Installs the ViGEmBus driver with winget (Windows asks once), then the controller is ready.</summary>
    async void PadDriver_Click(object sender, RoutedEventArgs e)
    {
        PadDriverBtn.IsEnabled = false;
        try
        {
            var problem = await CallDrivers.SetUpPadDriverAsync(new Progress<string>(s => PadDriverState.Text = s));
            if (problem != null) { Diag.Log("pad driver: " + problem); PadDriverState.Text = problem; return; }
            await RefreshPadDriver();
        }
        catch (Exception ex) { Diag.Log("pad driver: " + ex); PadDriverState.Text = "Something went wrong: " + ErrorText.Plain(ex); }
        finally { PadDriverBtn.IsEnabled = true; }
    }
}
