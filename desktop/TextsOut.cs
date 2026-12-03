namespace PhoneBridge;

/// <summary>How far a text you sent from here has got.</summary>
public enum TextState
{
    /// <summary>From the phone's own list, or the network took it.</summary>
    Done,
    Sending,
    Failed,
    /// <summary>The phone never said. It may have gone out, so it's yours to decide.</summary>
    Unsure
}

/// <summary>Keeping what you sent from here when the phone's list of texts is loaded again.</summary>
public static class TextsOut
{
    /// <summary>
    /// The phone's texts for one conversation, with the ones sent from here that its list
    /// doesn't have (yet) kept in place. A text the phone does list was sent, whatever it said before.
    /// </summary>
    public static List<SmsItem> Merge(IEnumerable<SmsItem> fromPhone, IEnumerable<SmsItem> here, DateTime now)
    {
        var all = fromPhone.ToList();
        var unclaimed = all.Where(i => !i.Inbox).ToList();
        foreach (var mine in here.Where(i => i.FromHere))
        {
            string body = mine.Body.Trim();
            var same = unclaimed.Where(i => i.Body.Trim() == body && (i.Time - mine.Time).Duration() < TimeSpan.FromMinutes(10))
                                .OrderBy(i => (i.Time - mine.Time).Duration()).FirstOrDefault();
            if (same != null)
            {
                unclaimed.Remove(same);
                mine.State = TextState.Done;
            }
            else if (mine.State != TextState.Done || now - mine.Time < TimeSpan.FromMinutes(2)) all.Add(mine); // Android may not have filed it yet
        }
        return all.OrderBy(i => i.Time).ToList();
    }

    /// <summary>Whether two lists would look the same in the conversation.</summary>
    public static bool Same(IReadOnlyList<SmsItem> a, IReadOnlyList<SmsItem> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Body == p.Second.Body && p.First.Time == p.Second.Time
            && p.First.Inbox == p.Second.Inbox && p.First.State == p.Second.State);
}
