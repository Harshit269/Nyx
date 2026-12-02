using System.Text.Json.Nodes;
using System.Windows;

namespace PhoneBridge;

/// <summary>This laptop's screenshots on the phone (its Laptop screenshots screen asks for them).</summary>
public partial class MainWindow
{
    partial void InitShots() => LaptopShotsBox.IsChecked = AppPrefs.Get("laptopShots", true);

    partial void ShotMessage(string t, JsonObject m, ref bool handled)
    {
        if (t is not ("get_shots" or "shot_view" or "shot_save")) return;
        handled = true;
        bool trusted = _client.IsVerified || (_client.Kind == "Bluetooth" && PairStore.Find(_phoneId) != null);
        if (!trusted || LaptopShotsBox.IsChecked != true)
        {
            _ = _client.TrySendAsync(new JsonObject { ["t"] = "shots", ["on"] = false });
            return;
        }
        string id = S(m, "id"), have = S(m, "have");
        switch (t)
        {
            case "get_shots": _ = ShotReply(() => LaptopShots.List(have)); break;
            case "shot_view": _ = ShotReply(() => LaptopShots.View(id)); break;
            case "shot_save": if (LaptopShots.Find(id) is { } f) _ = SendFilesAsync(new[] { f.FullName }); break;
        }
    }

    async Task ShotReply(Func<JsonObject?> make)
    {
        var o = await Task.Run(make);
        if (o != null) await _client.TrySendAsync(o);
    }

    void LaptopShots_Click(object sender, RoutedEventArgs e) =>
        AppPrefs.Set("laptopShots", LaptopShotsBox.IsChecked == true);
}
