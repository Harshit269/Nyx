using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// Where the Overview's widgets are. Sixteen columns; widgets stack up from the top with no gaps and
/// never overlap. Your own arrangement is kept in the settings.
/// </summary>
public sealed class HomeLayout
{
    public const int Columns = 16, MaxHeight = 14;

    /// <param name="MinW">In columns.</param>
    /// <param name="MinH">In rows.</param>
    public sealed record Kind(string Id, string Name, string About, string Icon, int W, int H, int MinW, int MinH, bool On, int X, int Y);
    public sealed record Spot(string Id, int X, int Y, int W, int H)
    {
        public bool Beside(int x, int w) => X < x + w && x < X + W;
    }

    public static readonly Kind[] Kinds =
    {
        new("phone", "Phone", "Your phone, its connection and pairing", "IconSmartphone", 6, 6, 6, 5, true, 0, 0),
        new("media", "Now playing", "Music on your phone, with lyrics", "IconMusic", 10, 6, 6, 5, true, 6, 0),
        new("notifs", "Notifications", "The newest from all your apps", "IconBell", 11, 7, 5, 4, true, 0, 6),
        new("actions", "Quick actions", "Text, call, send a file, find your phone", "IconGrid", 5, 7, 4, 4, true, 11, 6),
        new("today", "Today", "How many notifications, hour by hour", "IconToday", 6, 6, 5, 4, true, 0, 13),
        new("texts", "Texts", "Messages you haven't read", "IconMessage", 10, 6, 5, 4, true, 6, 13),
        new("clock", "Clock", "The time and date in dots", "IconClock", 5, 4, 4, 3, false, 0, 0),
        new("battery", "Battery", "Your phone's charge in dots", "IconBattery", 5, 4, 4, 3, false, 0, 0),
        new("photos", "Photos", "The newest pictures on your phone", "IconImage", 8, 5, 4, 4, false, 0, 0),
    };

    public static Kind Of(string id) => Kinds.First(k => k.Id == id);

    readonly Action<string>? _save;
    List<Spot> _shown = new();
    readonly Dictionary<string, (int W, int H)> _sizes = new(); // a hidden widget's, for when it's back

    /// <summary>The arrangement changed (anywhere: the page or Settings).</summary>
    public event Action? Changed;

    public HomeLayout(string saved = "", Action<string>? save = null)
    {
        _save = save;
        _shown = Read(saved, _sizes) ?? Standard();
    }

    /// <summary>Top to bottom, left to right.</summary>
    public IReadOnlyList<Spot> Shown => _shown;

    public IEnumerable<Kind> Hidden => Kinds.Where(k => _shown.All(s => s.Id != k.Id));

    public static List<Spot> Standard() => Pack(Kinds.Where(k => k.On).Select(k => new Spot(k.Id, k.X, k.Y, k.W, k.H)));

    public void Set(IEnumerable<Spot> spots)
    {
        _shown = Pack(Order(spots));
        foreach (var s in _shown) _sizes[s.Id] = (s.W, s.H);
        _save?.Invoke(Text());
        Changed?.Invoke();
    }

    public void Reset() { _sizes.Clear(); Set(Standard()); }

    public void Hide(string id) => Set(_shown.Where(s => s.Id != id));

    /// <summary>At the first place from the top where it fits.</summary>
    public void Show(string id)
    {
        if (_shown.Any(s => s.Id == id)) return;
        var k = Of(id);
        var (w, h) = _sizes.TryGetValue(id, out var had) ? had : (k.W, k.H);
        for (int y = 0; ; y++)
            for (int x = 0; x + w <= Columns; x++)
                if (!_shown.Any(s => s.Beside(x, w) && s.Y < y + h && y < s.Y + s.H))
                {
                    Set(_shown.Append(new Spot(id, x, y, w, h)));
                    return;
                }
    }

    // ------------------------------------------------------------------ the rules

    static IEnumerable<Spot> Order(IEnumerable<Spot> spots) => spots.OrderBy(s => s.Y).ThenBy(s => s.X);

    /// <summary>In this order, each as far up as those before it let it.</summary>
    static List<Spot> Pack(IEnumerable<Spot> ordered)
    {
        var top = new int[Columns];
        var got = new List<Spot>();
        foreach (var s in ordered)
        {
            int y = 0;
            for (int c = s.X; c < s.X + s.W; c++) y = Math.Max(y, top[c]);
            for (int c = s.X; c < s.X + s.W; c++) top[c] = y + s.H;
            got.Add(s with { Y = y });
        }
        return Order(got).ToList();
    }

    /// <summary>Moved to there; the others make room and close up.</summary>
    public static List<Spot> Moved(IReadOnlyList<Spot> all, string id, int x, int y)
    {
        var a = all.First(s => s.Id == id);
        x = Math.Clamp(x, 0, Columns - a.W);
        y = Math.Max(0, y);
        var rest = Order(all.Where(s => s.Id != id)).ToList();
        bool down = y > a.Y;
        int at = 0;
        for (int i = 0; i < rest.Count; i++)
        {
            var b = rest[i];
            if (!b.Beside(x, a.W)) continue;
            double middle = b.Y + b.H / 2.0;
            if (down ? y + a.H >= middle : y > middle) at = i + 1; // past its middle: below it
        }
        rest.Insert(at, a with { X = x, Y = y });
        return Pack(rest);
    }

    /// <param name="left">By its left side: the right one stays.</param>
    public static List<Spot> Resized(IReadOnlyList<Spot> all, string id, int w, int h, bool left = false)
    {
        var a = all.First(s => s.Id == id);
        var k = Of(id);
        w = Math.Clamp(w, k.MinW, Math.Max(k.MinW, left ? a.X + a.W : Columns - a.X));
        h = Math.Clamp(h, k.MinH, MaxHeight);
        int x = left ? a.X + a.W - w : a.X;
        // the one being sized keeps its row; what's level with it and in the way goes below
        return Pack(all.OrderBy(s => s.Y).ThenBy(s => left && s.Id == id ? -1 : s.X).Select(s => s.Id == id ? s with { X = x, W = w, H = h } : s));
    }

    /// <summary>With some needing more rows just now; what stands level with them grows along.</summary>
    public static List<Spot> Grown(IReadOnlyList<Spot> all, IReadOnlyDictionary<string, int> rows)
    {
        var got = all.ToList();
        foreach (var (id, need) in rows)
        {
            var a = all.FirstOrDefault(s => s.Id == id);
            if (a == null || need <= a.H) continue;
            for (int i = 0; i < got.Count; i++)
                if (all[i].Id == id || (all[i].Y == a.Y && all[i].H == a.H)) got[i] = got[i] with { H = Math.Max(got[i].H, need) };
        }
        return Pack(got);
    }

    // ------------------------------------------------------------------ kept

    public string Text()
    {
        var list = new JsonArray();
        foreach (var s in _shown) list.Add(new JsonObject { ["id"] = s.Id, ["x"] = s.X, ["y"] = s.Y, ["w"] = s.W, ["h"] = s.H });
        var off = new JsonArray();
        foreach (var k in Hidden) if (_sizes.TryGetValue(k.Id, out var z)) off.Add(new JsonObject { ["id"] = k.Id, ["w"] = z.W, ["h"] = z.H });
        return new JsonObject { ["on"] = list, ["off"] = off }.ToJsonString();
    }

    static List<Spot>? Read(string text, Dictionary<string, (int, int)> sizes)
    {
        if (text.Length == 0) return null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject o || o["on"] is not JsonArray on) return null;
            var got = new List<Spot>();
            static int N(JsonObject j, string k) => j[k] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
            foreach (var (j, shown) in on.OfType<JsonObject>().Select(j => (j, true)).Concat((o["off"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(j => (j, false))))
            {
                var k = Kinds.FirstOrDefault(k => j["id"] is JsonValue v && v.TryGetValue(out string? id) && id == k.Id);
                if (k == null || sizes.ContainsKey(k.Id)) continue;
                int w = Math.Clamp(N(j, "w"), k.MinW, Columns), h = Math.Clamp(N(j, "h"), k.MinH, MaxHeight);
                sizes[k.Id] = (w, h);
                if (shown) got.Add(new Spot(k.Id, Math.Clamp(N(j, "x"), 0, Columns - w), Math.Clamp(N(j, "y"), 0, 1000), w, h));
            }
            return Pack(Order(got));
        }
        catch { return null; }
    }
}
