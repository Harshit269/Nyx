namespace PhoneBridge;

/// <summary>
/// Where you asked a call's sound to be, until it's there to stay. Kept apart from Windows' own call
/// objects, so its rules can be tried out without a phone.
/// </summary>
sealed class SoundWish
{
    const int Steady = 5; // looks in a row (about two seconds)
    const int Tries = 12;
    static readonly TimeSpan Patience = TimeSpan.FromMinutes(1);

    bool? _here;
    bool _met;
    DateTime _until;
    int _seen, _tried;

    /// <summary>Something is still asked for.</summary>
    public bool Open => _here != null;

    public void Ask(bool here, DateTime now) { _here = here; _until = now + Patience; _met = false; _seen = _tried = 0; }
    public void Drop() => _here = null;

    /// <summary>One look at the call. True or false: move the sound to the laptop, or to the phone, now. Null: nothing to do.</summary>
    /// <param name="begun">The call is on. While it only rings, what sounds here is the ring, and says nothing about the call.</param>
    /// <param name="isHere">The sound is on the laptop.</param>
    public bool? Next(bool begun, bool isHere, DateTime now)
    {
        if (_here is not { } here) return null;
        if (!_met && now > _until) { Drop(); return null; } // meant for a call that never came: a later one isn't touched
        if (!begun) return null;
        _met = true;
        if (isHere != here)
        {
            _seen = 0;
            if (++_tried <= Tries) return here;
            Drop(); // Windows won't
            return null;
        }
        // it has to stay: Windows lets go of the sound a moment after a call is answered on the phone.
        // Once it has stayed, moving it on the phone is up to you
        if (++_seen >= Steady) Drop();
        return null;
    }
}
