namespace PhoneBridge;

/// <summary>
/// Focus: for a while nothing from the phone pops up on the laptop. Notifications and texts
/// still arrive in Nyx's lists, quietly, and when Focus ends one summary says what came in.
/// Calls always come through. It's on when you start it (for a time, or until you end it),
/// or while the phone is on Do Not Disturb, if you let Nyx follow it.
/// </summary>
public sealed class FocusState
{
    readonly Func<DateTime> _now;
    readonly List<(string App, int Count)> _held = new();
    DateTime? _until;   // a time; DateTime.MaxValue: until you end it
    bool _phoneDnd;

    public FocusState(Func<DateTime>? now = null) => _now = now ?? (() => DateTime.Now);

    /// <summary>Settings: the phone's Do Not Disturb turns Focus on here too.</summary>
    public bool FollowPhone { get; set; } = true;

    /// <summary>Started by you (from the laptop or the phone) and not run out yet.</summary>
    public bool Started => _until is { } u && _now() < u;
    public bool ByPhone => !Started && FollowPhone && _phoneDnd;
    public bool On => Started || ByPhone;
    /// <summary>When it ends by itself (null: it doesn't, or it's off).</summary>
    public DateTime? Until => Started && _until != DateTime.MaxValue ? _until : null;
    public bool PhoneDnd => _phoneDnd;

    /// <summary>Starts Focus for this long (null: until you end it). Starting again changes the time.</summary>
    public void Start(TimeSpan? span) =>
        _until = span is { } s && s > TimeSpan.Zero ? _now() + s : DateTime.MaxValue;

    /// <summary>Ends what you started. Focus stays on if the phone is on Do Not Disturb and Nyx follows it.</summary>
    public void End() => _until = null;

    public void SetPhoneDnd(bool on) => _phoneDnd = on;

    /// <summary>For the next start of Nyx: the time it ends, "always", or "" when off.</summary>
    public string Saved => !Started ? "" : _until == DateTime.MaxValue ? "always" : _until!.Value.ToString("o");

    public void Restore(string saved)
    {
        if (saved == "always") _until = DateTime.MaxValue;
        else if (DateTime.TryParse(saved, null, System.Globalization.DateTimeStyles.RoundtripKind, out var t) && t > _now()) _until = t;
    }

    /// <summary>Something that would have popped up: counted for the summary.</summary>
    public void Hold(string app)
    {
        if (string.IsNullOrWhiteSpace(app)) app = "Your phone";
        int i = _held.FindIndex(h => h.App == app);
        if (i >= 0) _held[i] = (app, _held[i].Count + 1);
        else _held.Add((app, 1));
    }

    public int HeldCount => _held.Sum(h => h.Count);

    /// <summary>The summary for the end of Focus (null: nothing came in), and a fresh start.</summary>
    public (string Title, string Body)? TakeSummary()
    {
        if (_held.Count == 0) return null;
        int all = HeldCount;
        var top = _held.OrderByDescending(h => h.Count).ToList();
        var named = top.Take(3).Select(h => h.Count + " from " + h.App).ToList();
        int rest = top.Skip(3).Sum(h => h.Count);
        if (rest > 0) named.Add(rest + " more");
        _held.Clear();
        return (all == 1 ? "1 thing came in while you focused" : all + " things came in while you focused",
                Join(named) + ". Click to see them.");
    }

    /// <summary>Forget what was held without a summary (you opened the list and saw them).</summary>
    public void ClearHeld() => _held.Clear();

    static string Join(List<string> parts) =>
        parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>A short line for buttons and the tray: "Focus until 15:30", "Focus on", "Focus with your phone".</summary>
    public string Label() =>
        !On ? "Focus"
        : ByPhone ? "Focus with your phone"
        : Until is { } u ? "Focus until " + (u.Date == _now().Date ? u.ToString("t") : u.ToString("ddd") + " " + u.ToString("t"))
        : "Focus on";

    /// <summary>How long is left, roughly ("25 min left", "1 h 10 min left"); "" with no end.</summary>
    public string Left()
    {
        if (Until is not { } u) return "";
        var left = u - _now();
        int mins = Math.Max(1, (int)Math.Ceiling(left.TotalMinutes));
        return mins < 60 ? mins + " min left" : mins / 60 + " h" + (mins % 60 > 0 ? " " + mins % 60 + " min" : "") + " left";
    }

}
