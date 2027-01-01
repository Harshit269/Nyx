using Windows.Media.Control;

namespace PhoneBridge;

/// <summary>
/// Is something being watched or listened to on this laptop? Playing in Windows' media
/// controls, sound coming out, or a full-screen app in front. The walk-away lock waits for
/// all of them: watching a video means no keyboard or mouse for a long time.
/// </summary>
public static class MediaWatcher
{
    static GlobalSystemMediaTransportControlsSessionManager? _mgr;
    static bool _told;

    /// <summary>Gets Windows' media list ready. That takes a moment and can fail: every look asks again until it's there.</summary>
    public static async void Prepare()
    {
        if (_mgr != null) return;
        try { _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch (Exception ex) { if (!_told) Diag.Log("media watch: " + ex.Message); _told = true; }
    }

    /// <summary>Why the laptop counts as in use, or null when nothing is going on.</summary>
    public static string? InUse()
    {
        if (Playing()) return "media playing";
        if (SoundOut() || LaptopSound.PlaysThere) return "sound";
        if (Quiet.FullScreenAppInFront()) return "full screen";
        return null;
    }

    static bool Playing()
    {
        Prepare();
        try
        {
            return _mgr != null && _mgr.GetSessions().Any(s =>
                !s.SourceAppUserModelId.Contains("Nyx", StringComparison.OrdinalIgnoreCase) && // the phone's music, shown by Nyx
                s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
        }
        catch { return false; }
    }

    /// <summary>What a program says it's playing (a video's or song's title), or "".</summary>
    /// <param name="app">Its file's name, without ".exe".</param>
    public static string Title(string app)
    {
        Prepare();
        try
        {
            string want = Letters(app);
            foreach (var s in _mgr?.GetSessions() ?? [])
                if (want.Length > 2 && Letters(s.SourceAppUserModelId).Contains(want)
                    && s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    var asked = s.TryGetMediaPropertiesAsync().AsTask();
                    if (asked.Wait(500)) return asked.Result?.Title ?? "";
                }
        }
        catch { } // it closed at this very moment
        return "";
    }

    static string Letters(string s) => new(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    static bool SoundOut()
    {
        try { using var d = SoundDevice.Default(); return d?.Peak > 0.0005f; }
        catch { return false; } // no speakers
    }
}
