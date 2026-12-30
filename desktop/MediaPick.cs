namespace PhoneBridge;

/// <summary>
/// Which music the Now playing card shows when both the phone and this laptop have some: the one
/// playing; with both playing, the one that started last; with neither, the one shown already.
/// A song just paused on the card stays a while (its play button should bring it back), unless the
/// other side starts something after that pause.
/// </summary>
public static class MediaPick
{
    /// <param name="Paused">When it last went from playing to paused (default: never, or long ago).</param>
    public readonly record struct Side(bool Has, bool Playing, DateTime Started, DateTime Paused = default);

    /// <summary>How long a paused song keeps the card while the other side plays on.</summary>
    public static readonly TimeSpan Linger = TimeSpan.FromSeconds(60);

    /// <returns>"phone", "laptop" or "" (nothing to show).</returns>
    public static string Choose(Side phone, Side laptop, string shownNow, DateTime now)
    {
        bool p = phone.Has, l = laptop.Has;
        if (!p && !l) return "";
        if (p && !l) return "phone";
        if (l && !p) return "laptop";
        if (phone.Playing && laptop.Playing) return laptop.Started > phone.Started ? "laptop" : "phone";
        if (!phone.Playing && !laptop.Playing)
        {
            // both paused: leave the card as it is, or the one used last
            if (shownNow is "phone" or "laptop") return shownNow;
            return laptop.Started > phone.Started ? "laptop" : "phone";
        }
        // one plays, the other is paused
        string playing = phone.Playing ? "phone" : "laptop", paused = phone.Playing ? "laptop" : "phone";
        var play = phone.Playing ? phone : laptop;
        var rest = phone.Playing ? laptop : phone;
        if (shownNow != paused) return playing;
        bool startedSince = play.Started > rest.Paused;
        bool longAgo = now - rest.Paused > Linger;
        return startedSince || longAgo ? playing : paused;
    }
}
