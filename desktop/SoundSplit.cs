namespace PhoneBridge;

/// <summary>Where the laptop's sound plays while the phone listens: with each program's window, all on the phone, or all here.</summary>
public enum SoundWay { Window, Phone, Laptop }

/// <summary>The rules for whose sound goes where. Kept apart from Windows' sound, so they can be tried out without any.</summary>
static class SoundSplit
{
    /// <summary>Does this program's sound go to the phone?</summary>
    /// <param name="set">What you chose for it; null: nothing of its own.</param>
    /// <param name="talking">It's using the microphone: a call, and the mic is here.</param>
    /// <param name="windowOnPhone">Its window (the one that's playing) is on the phone.</param>
    public static bool ToPhone(SoundWay way, bool? set, bool talking, bool windowOnPhone) =>
        set ?? (!talking && (way == SoundWay.Phone || way == SoundWay.Window && windowOnPhone));

    /// <summary>
    /// Is the window that plays on the phone? A browser has several windows and one sound: then the one whose title
    /// has what's playing. If that doesn't tell, the phone: something was brought there on purpose.
    /// </summary>
    public static bool OnPhone(IReadOnlyCollection<(string Title, bool OnPhone)> windows, string playing)
    {
        if (windows.All(w => !w.OnPhone)) return false;
        if (windows.All(w => w.OnPhone)) return true;
        string part = playing.Trim();
        if (part.Length > 40) part = part[..40]; // (a window's title may be cut off)
        var those = part.Length < 3 ? [] : windows.Where(w => w.Title.Contains(part, StringComparison.OrdinalIgnoreCase)).ToList();
        return those.Count == 0 || those.Any(w => w.OnPhone);
    }

    /// <summary>
    /// No program of its own, but where the others' sound passes through on its way to the headset: Windows' own part for
    /// that (headsets with "7.1 Surround Sound" show up as it), and software mixers. Turned down, everything would be silent.
    /// </summary>
    public static bool CarriesOthers(string app) => Carriers.Any(c => app.StartsWith(c, StringComparison.Ordinal));
    static readonly string[] Carriers = ["audiodg", "steelseriessonar", "wavelink", "voicemeeter", "audiorepeater", "fxsound", "nvidia broadcast", "krisp", "beacn"];

    public static string Name(SoundWay way) => way switch { SoundWay.Phone => "phone", SoundWay.Laptop => "laptop", _ => "window" };
    public static SoundWay? Way(string name) => name switch { "phone" => SoundWay.Phone, "laptop" => SoundWay.Laptop, "window" => SoundWay.Window, _ => null };
}

/// <summary>
/// Windows lets nobody pick up the sound of a call (Discord, Teams, WhatsApp): it shows in the mixer, but what's
/// recorded is silence. Turned down here it would be gone altogether, so such a sound has to be noticed, and left alone.
/// </summary>
sealed class CallGuess
{
    int _missed, _heard, _quiet, _still, _there;

    /// <summary>It plays, and nothing of it can be picked up. (Why is only said once it's certain.)</summary>
    public bool Is { get; private set; }
    /// <summary>...because nothing comes out of it at all: the program's own volume (Spotify's slider) is at 0.</summary>
    public bool Silent { get; private set; }
    /// <summary>...although the output has it: a call, or a program that doesn't allow it.</summary>
    public bool Kept { get; private set; }

    float _before; // the output's meter at the last look

    /// <summary>Less than this nobody hears.</summary>
    const float Nothing = 0.0005f;

    /// <summary>One look, every so many milliseconds.</summary>
    /// <param name="shown">How loud the mixer says it is.</param>
    /// <param name="heard">How loud what was picked up is.</param>
    /// <param name="ms">How long since the last look.</param>
    /// <param name="output">How loud the output it plays on is, everybody together (null: not known).</param>
    /// <param name="others">How loud the others on that output are at most, added up.</param>
    public void Look(float shown, float heard, int ms, float? output = null, float others = 0)
    {
        if (shown < 0.004f) // a pause, as between two words
        {
            if (Is && (_quiet += ms) >= 10_000) Over();
            return;
        }
        _quiet = 0;
        if (heard < Math.Min(shown * 0.05f, Nothing)) // (a program turned down low is soft, not missing)
        {
            _heard = 0;
            if ((_missed += ms) >= 300) Is = true;
            if (!Is || output is not { } all) return;
            // (in between, others drown it out: then it stays with what was certain last)
            _still = all < Nothing ? _still + ms : 0;
            // (the output's meter takes seconds to sink after something loud: sinking, it proves nothing)
            if (all <= others * 1.5f + 0.01f) _there = 0;
            else if (all > _before * 0.98f) _there += ms;
            _before = all;
            if (_still >= 300) (Silent, Kept) = (true, false);
            else if (_there >= 1000) (Silent, Kept) = (false, true);
        }
        else
        {
            _missed = _still = _there = 0;
            // (a ping during a call is over sooner; somebody who turned the volume up again shouldn't wait)
            if (Is && (_heard += ms) >= (Silent ? 150 : 3000)) Over();
        }
    }

    void Over()
    {
        Is = Silent = Kept = false;
        _missed = _heard = _still = _there = 0;
    }
}

/// <summary>
/// Puts what several programs play together, 20 ms at a time. Each comes in its own rhythm: nobody waits long for one
/// that has stopped, and none is torn apart because another one is a moment ahead.
/// </summary>
sealed class SoundMix
{
    public const int Frame = SoundDevice.Rate / 50 * 2; // 20 ms, two channels
    const int Late = 3 * Frame, Most = 10 * Frame, BackTo = 3 * Frame;

    public sealed class Part
    {
        internal readonly List<float> Waiting = new();
        internal long FedAt;
        public void Add(ReadOnlySpan<float> pcm, float gain, long now)
        {
            foreach (float f in pcm) Waiting.Add(f * gain);
            if (Waiting.Count > Most) Waiting.RemoveRange(0, Waiting.Count - BackTo); // Nyx was held up: catch up
            FedAt = now;
        }
        public void Clear() => Waiting.Clear();
    }

    readonly float[] _sum = new float[Frame];

    /// <summary>The next 20 ms as 16-bit sound into <paramref name="pcm"/>, if there's enough. False: not yet.</summary>
    public bool Next(IReadOnlyCollection<Part> parts, long now, byte[] pcm, out bool silent)
    {
        silent = true;
        bool any = false, wait = false, late = false;
        foreach (var p in parts)
        {
            if (p.Waiting.Count >= Frame) { any = true; late |= p.Waiting.Count >= Late; }
            else if (now - p.FedAt < 60) wait = true;
        }
        if (!any || wait && !late) return false;
        Array.Clear(_sum);
        foreach (var p in parts)
        {
            int n = Math.Min(Frame, p.Waiting.Count);
            if (n < Frame && now - p.FedAt < 60) continue; // it's only a moment behind: whole next time
            for (int i = 0; i < n; i++) _sum[i] += p.Waiting[i];
            p.Waiting.RemoveRange(0, n);
        }
        for (int i = 0; i < Frame; i++)
        {
            short v = (short)(Math.Clamp(_sum[i], -1f, 1f) * 32767);
            if (v != 0) silent = false;
            pcm[2 * i] = (byte)v;
            pcm[2 * i + 1] = (byte)(v >> 8);
        }
        return true;
    }
}
