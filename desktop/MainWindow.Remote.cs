using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>The phone's Remote screen: touchpad, keyboard and slides.</summary>
public partial class MainWindow
{
    DateTime _remoteRefusedAt;

    partial void RemoteMessage(string t, JsonObject m, ref bool handled)
    {
        if (t is "mouse" or "click" or "btn" or "scroll" or "key" or "type") { RemoteFromPhone(m); handled = true; }
    }

    partial void RemoteGone() => RemoteInput.ReleaseAll();

    // ------------------------------------------------------------------ remote

    /// <summary>The phone's Remote screen: pointer, clicks, scrolling and typing.</summary>
    void RemoteFromPhone(JsonObject m)
    {
        bool trusted = _client.IsVerified || (_client.Kind == "Bluetooth" && PairStore.Find(_phoneId) != null);
        if (!trusted || AllowControlBox.IsChecked != true)
        {
            if (DateTime.UtcNow - _remoteRefusedAt > TimeSpan.FromSeconds(5))
            {
                _remoteRefusedAt = DateTime.UtcNow;
                _ = _client.TrySendAsync(new JsonObject { ["t"] = "remote_off" });
            }
            return;
        }
        RemoteInput.Handle(m);
    }
}
