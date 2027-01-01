using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// Laptop control of a mirrored phone, set up by itself: the first time adb can reach the phone
/// (plugged in with USB debugging, or Wireless debugging), Nyx lets the phone switch its own
/// control service on while mirroring. No accessibility switch to find, no "restricted setting".
/// </summary>
public partial class MainWindow
{
    readonly HashSet<string> _controlDone = new();
    bool _controlReady; // the phone said it can switch control itself

    /// <summary>Once per phone per run. Says what's in the way only when <paramref name="say"/>.</summary>
    async Task UnlockControl(string adb, string serial, bool say)
    {
        if (_controlReady) return;
        lock (_controlDone) if (!_controlDone.Add(serial)) return;
        string? problem;
        try { problem = await Mirror.UnlockControlAsync(adb, serial); }
        catch (Exception ex) { problem = ErrorText.Plain(ex); }
        Diag.Log("control: " + (problem ?? "allowed"));
        if (problem == null)
        {
            await _client.TrySendAsync(new JsonObject { ["t"] = "control_auto" }); // the phone answers control_auto_done
            return;
        }
        lock (_controlDone) _controlDone.Remove(serial); // tried again later: the switch may be on by then
        if (say) MirrorStatus.Text += (MirrorStatus.Text.Length > 0 ? " " : "") + "Clicking on it from here: " + problem;
    }

    /// <summary>
    /// The mirror buttons' answers ("plug the phone in", "scrcpy isn't found", …) go to one line
    /// at the top of the Mirror page: it shows itself when there's something to say, and scrolls
    /// into view, so no button ever looks like it did nothing.
    /// </summary>
    void WatchMirrorStatus()
    {
        System.ComponentModel.DependencyPropertyDescriptor
            .FromProperty(System.Windows.Controls.TextBlock.TextProperty, typeof(System.Windows.Controls.TextBlock))
            .AddValueChanged(MirrorStatus, (_, _) =>
            {
                bool any = !string.IsNullOrWhiteSpace(MirrorStatus.Text);
                MirrorStatus.Visibility = any ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                if (any && MirrorStatus.IsVisible) Dispatcher.BeginInvoke(() => MirrorStatus.BringIntoView(),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            });
    }

    /// <summary>Every 30 s: a phone plugged in by USB gets laptop control set up, if it hasn't yet.</summary>
    async Task UnlockControlIfPlugged()
    {
        if (_controlReady || !_client.IsConnected) return;
        var scrcpy = Mirror.FindScrcpy(ScrcpyPath.Text);
        var adb = scrcpy == null ? null : Mirror.FindAdb(scrcpy);
        if (adb == null) return;
        var list = await Mirror.RunAsync(adb, TimeSpan.FromSeconds(6), "devices");
        if (await LinkedUsbAsync(adb, list.Output) is { } serial) await UnlockControl(adb, serial, say: false);
    }

    /// <summary>The phone on the cable. With more than one device there, only the linked one will do, or none.</summary>
    async Task<string?> LinkedUsbAsync(string adb, string devices)
    {
        var plugged = Mirror.UsbSerials(devices).ToList();
        if (plugged.Count < 2) return plugged.FirstOrDefault();
        return await AdbPhoneAsync(adb, devices) is { } linked && plugged.Contains(linked) ? linked : null;
    }
}
