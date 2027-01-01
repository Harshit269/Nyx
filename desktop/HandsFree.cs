using Windows.Devices.Enumeration;

namespace PhoneBridge;

/// <summary>Finding this phone among the ones Windows is paired with for calls, and who else may hold them.</summary>
public static class HandsFree
{
    /// <summary>True when Nyx runs as a full installed (packaged) app: the developer build (register-package.ps1).</summary>
    public static bool IsInstalledApp => PackageName is { } n && n != CallIdentity.Name;

    /// <summary>True in the small second Nyx that holds the hands-free role (<see cref="CallSoundHost"/>).</summary>
    public static bool HasCallIdentity => PackageName == CallIdentity.Name;

    static string? PackageName
    {
        get
        {
            try { return Windows.ApplicationModel.Package.Current?.Id.Name; }
            catch { return null; } // no package identity
        }
    }

    /// <summary>The program known to hold a phone's calls, by the name you'd look for; empty when none is running.</summary>
    public static string Blocker =>
        PhoneLinkRunning ? "Microsoft Phone Link" : WindowsMobileDevicesTakesCalls ? "Windows' Mobile devices (Settings > Bluetooth & devices)" : "";

    /// <summary>Phone Link keeps running in the background and holds the hands-free link.</summary>
    public static bool PhoneLinkRunning =>
        System.Diagnostics.Process.GetProcessesByName("PhoneExperienceHost").Length > 0;

    /// <summary>
    /// Windows 11's own "Mobile devices" feature (CrossDeviceService) with Calls on for a phone.
    /// It claims the phone's hands-free link the same way Phone Link does, without Phone Link running.
    /// </summary>
    public static bool WindowsMobileDevicesTakesCalls
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Mobility");
                if (key == null || Convert.ToInt32(key.GetValue("CrossDeviceEnabled", 0)) != 1) return false;
                return key.GetValueNames().Any(n => n.StartsWith("CallsEnabled_") && Convert.ToInt32(key.GetValue(n, 0)) == 1);
            }
            catch { return false; }
        }
    }

    static string Norm(string s) => new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>The 12 hex digits of a Bluetooth address found in a Windows device id, if any.</summary>
    public static string? MacOf(string deviceId)
    {
        // drop the {GUID}s first: their last block is 12 hex digits too and would pass for an address
        string id = System.Text.RegularExpressions.Regex.Replace(deviceId, @"\{[0-9a-fA-F-]{36}\}", "#");
        var m = System.Text.RegularExpressions.Regex.Matches(id, "([0-9a-fA-F]{2}[:_]?){5}[0-9a-fA-F]{2}");
        return m.Count == 0 ? null : new string(m[^1].Value.Where(char.IsAsciiHexDigit).ToArray()).ToLowerInvariant();
    }

    /// <summary>
    /// Picks the hands-free device that is this phone: by Bluetooth address when we know it,
    /// then by name (Windows may call it "Pixel 9" while it's "Sam's Pixel 9"
    /// elsewhere). Never guesses between several phones, and once the phone has said its
    /// own Bluetooth name (<paramref name="sure"/>) not at all: the only one paired may be an old phone.
    /// </summary>
    /// <param name="guess">It was taken only because no other is paired: nothing says it's this phone.</param>
    public static DeviceInformation? Pick(IReadOnlyList<DeviceInformation> infos, IReadOnlyList<string> names, IReadOnlyList<string> btIds, bool sure, out bool guess)
    {
        var all = infos.Select(i => (i.Id, i.Name)).ToList();
        int at = PickAt(all, names, btIds, sure);
        guess = at >= 0 && Guessed(all, names, btIds);
        return at < 0 ? null : infos[at];
    }

    internal static bool Guessed(IReadOnlyList<(string Id, string Name)> all, IReadOnlyList<string> names, IReadOnlyList<string> btIds) => PickAt(all, names, btIds, sure: true) < 0;

    /// <summary>
    /// The addresses worth telling, the surest first: the one Nyx is linked by, else those paired under
    /// the phone's own name (the first one), else any that fit. An old phone of the same model may still be paired.
    /// </summary>
    /// <param name="linked">The device Nyx is linked with over Bluetooth right now, if it is.</param>
    /// <param name="picked">The one last picked in Nyx's list.</param>
    internal static List<string> MacsOf(bool sure, IReadOnlyList<string> names, string linked, string picked, IReadOnlyList<(string Id, string Name)> paired)
    {
        var ids = linked.Length > 0 ? new[] { linked }
            : (sure ? names.Take(1) : names).SelectMany(n => paired.Where(d => d.Name == n)).Select(d => d.Id).Append(sure ? "" : picked);
        return ids.Select(MacOf).OfType<string>().Distinct().ToList();
    }

    /// <summary>Which of these it is, or -1.</summary>
    internal static int PickAt(IReadOnlyList<(string Id, string Name)> all, IEnumerable<string> names, IEnumerable<string> btIds, bool sure)
    {
        int Only(Func<(string Id, string Name), bool> fits)
        {
            var hits = Enumerable.Range(0, all.Count).Where(i => fits(all[i])).ToList();
            return hits.Count == 1 ? hits[0] : -1;
        }
        // (both lists have the surest first)
        foreach (var mac in btIds.Select(MacOf).OfType<string>())
            for (int i = 0; i < all.Count; i++) if (Norm(all[i].Id).Contains(mac)) return i;
        var wanted = names.Select(Norm).Where(n => n.Length > 0).ToList();
        foreach (var name in wanted)
            for (int i = 0; i < all.Count; i++) if (Norm(all[i].Name) == name) return i;
        int close = Only(d => Norm(d.Name).Length > 0 && wanted.Any(w => w.Contains(Norm(d.Name)) || Norm(d.Name).Contains(w)));
        return close >= 0 ? close : !sure && all.Count == 1 ? 0 : -1;
    }
}
