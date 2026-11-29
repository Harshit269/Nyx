using System.Diagnostics;

namespace PhoneBridge;

/// <summary>
/// Opens a web link the phone shared ("Share > Nyx" on a page) in the laptop's default browser.
/// Only plain http and https addresses are opened: never files, apps or other schemes.
/// </summary>
public static class LinkOpen
{
    public const int MaxLength = 2048;

    /// <summary>The link as a safe web address, or null when it isn't one.</summary>
    public static Uri? Safe(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) return null;
        var s = text.Trim();
        if (s.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrEmpty(u.Host) || !string.IsNullOrEmpty(u.UserInfo)) return null;
        return u;
    }

    /// <summary>Opens it; returns the host for the message ("Opened example.com"), or null.</summary>
    public static string? Open(string? text)
    {
        var u = Safe(text);
        if (u == null) return null;
        try
        {
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
            return u.Host;
        }
        catch { return null; }
    }
}
