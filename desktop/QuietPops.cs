using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PhoneBridge;

/// <summary>Where a pop-up comes from: an app and, in a chat app, the person or group writing.</summary>
/// <param name="Pkg">The app's package; every texting app is "sms", an iPhone app is "ios:" and its name.</param>
/// <param name="Chat">The person or group; empty when the app isn't a chat.</param>
public readonly record struct PopSource(string Pkg, string App, string Chat)
{
    public const string Texts = "sms";

    public string AppKey => "app:" + Pkg;
    public string ChatKey => Chat.Length == 0 ? "" : "chat:" + Pkg + "|" + Chat.ToLowerInvariant();
    /// <summary>The narrowest thing it is: the chat, else the app.</summary>
    public string Key => Chat.Length > 0 ? ChatKey : AppKey;
    /// <summary>The app in words: "WhatsApp", and "All texts" for the texting app.</summary>
    public string AppName => Pkg == Texts ? "All texts" : App;

    public static PopSource Of(NotifItem n)
    {
        string app = n.App.Trim();
        string pkg = MessageRow.IsText(n) || TextPackages.Contains(n.Pkg) ? Texts : n.Pkg.Length > 0 ? n.Pkg : "ios:" + app.ToLowerInvariant();
        string name = IsConversation(n) || pkg == Texts ? ChatName(n.Title) : "";
        // WhatsApp's own notices ("Backup finished") carry the app's name: that's the app speaking, not a person
        return new(pkg, app, string.Equals(name, app, StringComparison.OrdinalIgnoreCase) ? "" : name);
    }

    /// <summary>Someone writing to you: the phone says so, or it's an app known for it.</summary>
    public static bool IsConversation(NotifItem n) => n.Conversation || MessageRow.IsChat(n) || MessageRow.IsText(n);

    /// <summary>A text message (they arrive on their own, not as a notification).</summary>
    public static PopSource Text(string who) => new(Texts, "Messages", ChatName(who));

    /// <summary>An app in Settings' list.</summary>
    public static PopSource ForApp(string pkg, string name) => new(IsTextApp(pkg, name) ? Texts : pkg, name, "");

    // the texting apps phones come with: their messages reach Nyx as texts too
    static readonly HashSet<string> TextPackages = new()
    {
        "com.google.android.apps.messaging", "com.samsung.android.messaging", "com.android.messaging", "com.android.mms",
        "com.oneplus.mms", "com.coloros.mms", "com.miui.mms", "com.vivo.mms", "com.motorola.messaging", "com.nothing.mms"
    };

    public static bool IsTextApp(string pkg, string name = "") =>
        TextPackages.Contains(pkg) || (name.Length > 0 && MessageRow.IsText(new NotifItem { App = name }));

    /// <summary>"Family (3 messages)" and "Family" are one chat; so is a name with invisible marks around it.</summary>
    internal static string ChatName(string title)
    {
        string t = Regex.Replace(title, @"\p{Cf}", "");
        t = Regex.Replace(t, @"\s*\(\d+[^()]*\)\s*$", "").Trim();
        return t.Length > 120 ? t[..120] : t;
    }
}

/// <summary>
/// What you asked to keep off the screen: whole apps, and single people or groups. They still
/// land in Notifications (and texts in Messages) as usual; only the pop-up is skipped. Kept on
/// this laptop only.
/// </summary>
public sealed class QuietList
{
    /// <param name="Until">When it ends (UTC); null for always.</param>
    public sealed record Entry(string Key, string Name, string App, DateTime? Until)
    {
        public bool IsApp => Key.StartsWith("app:");
    }

    const int Most = 500;
    readonly Dictionary<string, Entry> _all = new();

    public static QuietList Parse(string json)
    {
        var q = new QuietList();
        try
        {
            foreach (var o in (JsonNode.Parse(json.Length > 0 ? json : "[]") as JsonArray ?? new()).OfType<JsonObject>().Take(Most))
            {
                string key = o["k"]?.ToString() ?? "";
                if (!key.StartsWith("app:") && !key.StartsWith("chat:")) continue;
                long until = long.TryParse(o["u"]?.ToString(), out long u) ? u : 0;
                q._all[key] = new Entry(key, o["n"]?.ToString() ?? "", o["a"]?.ToString() ?? "",
                    until > 0 ? DateTimeOffset.FromUnixTimeSeconds(until).UtcDateTime : null);
            }
        }
        catch { } // damaged: nothing is quiet, which only shows too much
        return q;
    }

    public string Save() => new JsonArray(_all.Values.Select(e => (JsonNode)new JsonObject
    {
        ["k"] = e.Key, ["n"] = e.Name, ["a"] = e.App, ["u"] = e.Until is { } u ? new DateTimeOffset(u, TimeSpan.Zero).ToUnixTimeSeconds() : 0
    }).ToArray()).ToJsonString();

    public Entry? Find(string key, DateTime now) =>
        key.Length > 0 && _all.TryGetValue(key, out var e) && (e.Until == null || e.Until > now) ? e : null;

    /// <summary>The app is quiet, or this chat in it.</summary>
    public Entry? Holds(PopSource s, DateTime now) => Find(s.AppKey, now) ?? Find(s.ChatKey, now);

    public void SetApp(PopSource s, DateTime? until) => _all[s.AppKey] = new(s.AppKey, s.AppName, s.App, until);

    public void SetChat(PopSource s, DateTime? until)
    {
        if (s.Chat.Length > 0) _all[s.ChatKey] = new(s.ChatKey, s.Chat, s.App, until);
    }

    public bool Remove(string key) => _all.Remove(key);

    /// <summary>Drops the ones whose time is up; true when there were any.</summary>
    public bool Prune(DateTime now)
    {
        var done = _all.Values.Where(e => e.Until <= now).Select(e => e.Key).ToList();
        foreach (var k in done) _all.Remove(k);
        return done.Count > 0;
    }

    /// <summary>The next one to end, if any has an end.</summary>
    public DateTime? NextEnd => _all.Values.Where(e => e.Until != null).Select(e => e.Until).Min();

    public IReadOnlyList<Entry> Chats(DateTime now) =>
        _all.Values.Where(e => !e.IsApp && (e.Until == null || e.Until > now)).OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    public int AppCount(DateTime now) => _all.Values.Count(e => e.IsApp && (e.Until == null || e.Until > now));

    /// <summary>"until 21:40" or "until Wed 09:00".</summary>
    public static string Until(DateTime untilUtc, DateTime nowLocal)
    {
        var t = untilUtc.ToLocalTime();
        return "until " + (t.Date == nowLocal.Date ? t.ToString("t") : t.ToString("ddd ") + t.ToString("t"));
    }

    /// <summary>"quiet until 21:40" or "always quiet".</summary>
    public static string Say(DateTime? untilUtc, DateTime nowLocal) => untilUtc is { } u ? "quiet " + Until(u, nowLocal) : "always quiet";
}

/// <summary>
/// Calm floods: when one chat or app keeps sending, its pop-ups stop after a few and the rest
/// wait in Notifications until it has been still for a while. Nothing is lost, and nobody else's
/// pop-ups are touched.
/// </summary>
public sealed class FloodGuard
{
    public enum Answer
    {
        /// <summary>Pop it up as usual.</summary>
        Show,
        /// <summary>One last pop-up that says the rest will wait.</summary>
        Last,
        /// <summary>No pop-up: it's in the list.</summary>
        Hold
    }

    /// <summary>This many in a minute, or in ten, still pop up.</summary>
    internal const int InMinute = 5, InTenMinutes = 14;
    /// <summary>Still for this long, and it may pop up again.</summary>
    internal static readonly TimeSpan Calm = TimeSpan.FromMinutes(2);

    sealed class Source
    {
        public readonly List<DateTime> Times = new();
        public bool Held;
        public DateTime Last, FreeUntil;
    }

    readonly Dictionary<string, Source> _all = new();

    public Answer Ask(string key, DateTime now)
    {
        foreach (var gone in _all.Where(p => now - p.Value.Last > TimeSpan.FromMinutes(10) && p.Value.FreeUntil < now).Select(p => p.Key).ToList()) _all.Remove(gone);
        if (!_all.TryGetValue(key, out var s)) _all[key] = s = new Source { Last = now };
        var since = now - s.Last;
        s.Last = now;
        if (s.FreeUntil > now) return Answer.Show;
        if (s.Held)
        {
            if (since < Calm) return Answer.Hold;
            s.Held = false; // it was still for a while: a fresh start
            s.Times.Clear();
        }
        s.Times.RemoveAll(t => now - t > TimeSpan.FromMinutes(10));
        s.Times.Add(now);
        if (s.Times.Count(t => now - t <= TimeSpan.FromMinutes(1)) <= InMinute && s.Times.Count <= InTenMinutes) return Answer.Show;
        s.Held = true;
        return Answer.Last;
    }

    /// <summary>"Keep showing": this one isn't held back for a while.</summary>
    public void Free(string key, DateTime until)
    {
        if (!_all.TryGetValue(key, out var s)) _all[key] = s = new Source();
        s.FreeUntil = until;
        s.Held = false;
        s.Times.Clear();
        s.Last = until - TimeSpan.FromMinutes(10);
    }
}

/// <summary>
/// One message, one pop-up. A text reaches Nyx twice, in either order: as the text itself, and as
/// the messaging app's notification about it. Each text goes with one notification, so the same
/// words from somebody else, or in another app, are a message of their own.
/// </summary>
public sealed class Repeats
{
    static readonly TimeSpan Near = TimeSpan.FromSeconds(20);

    /// <param name="Notif">The notification; null when it's the text itself.</param>
    sealed record Said(string Words, string Who, NotifItem? Notif, DateTime Time)
    {
        /// <summary>The text and its notification have both been here.</summary>
        public bool Met;
    }

    readonly List<Said> _recent = new();

    /// <summary>A text came in: true when its notification was here just before it.</summary>
    public bool Again(SmsItem text, string name, DateTime now) =>
        Again(new Said(text.Body.Trim(), MainWindow.KeyOf(name), null, now));

    /// <summary>A notification came in: true when its text was here just before it, or the same app has just said the same.</summary>
    public bool Again(NotifItem n, DateTime now) =>
        Again(new Said(n.Text.Trim(), MainWindow.KeyOf(PopSource.ChatName(n.Title)), n, now));

    bool Again(Said now)
    {
        _recent.RemoveAll(r => now.Time - r.Time > Near);
        if (now.Words.Length == 0) return false;
        var same = _recent.FindAll(r => r.Words == now.Words);
        if (same.Find(r => !r.Met && OneMessage(r, now)) is { } other)
        {
            other.Met = now.Met = true;
            _recent.Add(now);
            return true;
        }
        if (now.Notif is { } n && same.Exists(r => r.Notif?.App == n.App && r.Who == now.Who)) return true;
        _recent.Add(now);
        return false;
    }

    /// <summary>
    /// One is the text and the other the notification about it. The phone may use a messaging app
    /// Nyx doesn't know: that one has to name the same person too, or say a whole sentence word for word.
    /// </summary>
    static bool OneMessage(Said a, Said b)
    {
        if ((a.Notif == null) == (b.Notif == null)) return false;
        var n = (a.Notif ?? b.Notif)!;
        return PopSource.Of(n).Pkg == PopSource.Texts || (!MessageRow.IsChat(n) && (a.Who == b.Who || a.Words.Length >= 30));
    }
}

public static class PopRules
{
    /// <summary>
    /// The phone itself made no sound for it: an app that only updates what it already showed
    /// (a parcel, a score, a download), or one the phone keeps silent. In a chat a change is a new
    /// message, whatever the app says (some chat apps mark all of theirs "no new sound").
    /// </summary>
    public static bool SilentThere(bool update, bool alertOnce, bool chat, bool silentOnPhone, bool followPhone) =>
        (update && alertOnce && !chat) || (silentOnPhone && followPhone);

    /// <summary>Posted again without a new word in it (chat apps re-post every chat when one changes): nothing to show.</summary>
    public static bool SameAgain(NotifItem? was, NotifItem now) =>
        was != null && was.Title == now.Title && was.Text == now.Text && was.Full == now.Full;

    /// <summary>The words on the last pop-up of a flood.</summary>
    public static string FloodTitle(PopSource s) => s.Chat.Length > 0 ? s.Chat + " is sending a lot" : s.App + " keeps sending notifications";

    public static string FloodBody(PopSource s) => "The rest wait in " + (s.Pkg == PopSource.Texts ? "Messages" : "Notifications") + " until it calms down.";
}
