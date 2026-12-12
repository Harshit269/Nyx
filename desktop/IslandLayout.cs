using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// What's in the dynamic island and in what order: widgets (music, timer...), one-tap actions,
/// apps and folders of apps. Six columns; each tile takes the first place from the top where it
/// fits, so the island never has holes you didn't ask for. Saved in the settings as you go.
/// </summary>
public sealed class IslandLayout
{
    public const int Columns = 6, MaxItems = 48, MaxInFolder = 24, MaxName = 40;

    /// <param name="Sizes">The sizes it can be, in cells (width, height); the first is the one it starts at.</param>
    /// <param name="Widget">A live tile (music, timer...); otherwise a one-tap action.</param>
    public sealed record Kind(string Id, string Name, string About, string Icon, (int W, int H)[] Sizes, bool Widget);

    static readonly (int, int)[] Big = { (2, 2), (2, 1) }, Small = { (2, 1), (2, 2) }, One = { (1, 1) };

    public static readonly Kind[] Kinds =
    {
        new("music", "Now playing", "What's playing on this laptop, with its controls", "music", Big, true),
        new("timer", "Timer", "A countdown that rings when it's done", "timer", Big, true),
        new("clip", "Clipboard", "The last things you copied, to copy again", "clip", Small, true),
        new("system", "System", "Processor, memory and battery", "cpu", Small, true),
        new("notes", "Notes", "A quick note that stays put", "note", Big, true),
        new("calendar", "Calendar", "This month at a glance", "calendar", Big, true),
        new("clock", "Clock", "The time and date in dots", "clock", Small, true),
        new("phone", "Phone", "Your phone's link and battery", "phone", Small, true),
        new("mute", "Mute", "Turn the laptop's sound off or on", "volume", One, false),
        new("shot", "Snip", "Take a screenshot of part of the screen", "crop", One, false),
        new("lock", "Lock", "Lock the laptop", "lock", One, false),
        new("focus", "Focus", "Hold your phone's pop-ups for a while", "moon", One, false),
        new("find", "Find phone", "Ring your phone, even on silent", "bell", One, false),
        new("send", "Send a file", "Send files to your phone", "send", One, false),
        new("mirror", "Mirror", "Show your phone's screen", "monitor", One, false),
        new("nyx", "Nyx", "Open Nyx", "grid", One, false),
    };

    public static Kind? Of(string id) => Kinds.FirstOrDefault(k => k.Id == id);

    public sealed record App(string Name, string Target);

    /// <summary>One tile. <see cref="Key"/> tells tiles apart (two folders can share a name).</summary>
    public sealed record Item(string Kind, int W, int H, string Name = "", string Target = "", IReadOnlyList<App>? Apps = null, string Key = "")
    {
        public IReadOnlyList<App> Inside => Apps ?? Array.Empty<App>();
        public bool IsApp => Kind == "app";
        public bool IsFolder => Kind == "folder";
    }

    public sealed record Spot(Item Item, int X, int Y);

    readonly Action<string>? _save;
    List<Item> _items;
    int _next;

    /// <summary>Changed anywhere (the island or Settings).</summary>
    public event Action? Changed;

    public IslandLayout(string saved = "", Action<string>? save = null)
    {
        _save = save;
        _items = Read(saved) ?? Standard();
        _items = _items.Select(Keyed).ToList();
    }

    Item Keyed(Item i) => i with { Key = "t" + (++_next) };

    public IReadOnlyList<Item> Items => _items;

    public static List<Item> Standard() => new()
    {
        new("music", 2, 2), new("timer", 2, 2), new("clip", 2, 1), new("system", 2, 1),
        new("shot", 1, 1), new("mute", 1, 1), new("lock", 1, 1), new("focus", 1, 1), new("find", 1, 1), new("nyx", 1, 1),
    };

    // ------------------------------------------------------------------ placing

    /// <summary>In order, each at the first free place from the top, left to right.</summary>
    public static List<Spot> Pack(IEnumerable<Item> items)
    {
        var taken = new List<bool[]>();
        bool Free(int x, int y, int w, int h)
        {
            if (x + w > Columns) return false;
            for (int r = y; r < y + h; r++)
                for (int c = x; c < x + w; c++)
                    if (r < taken.Count && taken[r][c]) return false;
            return true;
        }
        var got = new List<Spot>();
        foreach (var it in items)
        {
            int w = Math.Clamp(it.W, 1, Columns), h = Math.Max(1, it.H);
            for (int y = 0; ; y++)
            {
                int x = Enumerable.Range(0, Columns - w + 1).Where(c => Free(c, y, w, h)).DefaultIfEmpty(-1).First();
                if (x < 0) continue;
                while (taken.Count < y + h) taken.Add(new bool[Columns]);
                for (int r = y; r < y + h; r++)
                    for (int c = x; c < x + w; c++) taken[r][c] = true;
                got.Add(new Spot(it, x, y));
                break;
            }
        }
        return got;
    }

    public static int Rows(IEnumerable<Spot> spots) => spots.Select(s => s.Y + s.Item.H).DefaultIfEmpty(0).Max();

    // ------------------------------------------------------------------ changing

    void Set(IEnumerable<Item> items)
    {
        _items = items.Take(MaxItems).ToList();
        _save?.Invoke(Text());
        Changed?.Invoke();
    }

    public bool Has(string kind) => _items.Any(i => i.Kind == kind);

    public bool HasApp(string target) => _items.Any(i => i.IsApp && i.Target.Equals(target, StringComparison.OrdinalIgnoreCase));

    /// <summary>The widgets and actions not in the island yet.</summary>
    public IEnumerable<Kind> Missing => Kinds.Where(k => !Has(k.Id));

    public bool Full => _items.Count >= MaxItems;

    public void Add(string kind)
    {
        if (Full || Has(kind) || Of(kind) is not { } k) return;
        Set(_items.Append(Keyed(new Item(kind, k.Sizes[0].W, k.Sizes[0].H))));
    }

    public void AddApp(App app)
    {
        if (Full || !Valid(app) || HasApp(app.Target)) return;
        Set(_items.Append(Keyed(new Item("app", 1, 1, Cut(app.Name), app.Target))));
    }

    /// <returns>The new folder's key.</returns>
    public string AddFolder(string name = "Folder")
    {
        if (Full) return "";
        var f = Keyed(new Item("folder", 1, 1, Cut(name.Trim().Length > 0 ? name.Trim() : "Folder"), "", new List<App>()));
        Set(_items.Append(f));
        return f.Key;
    }

    public Item? Find(string key) => _items.FirstOrDefault(i => i.Key == key);

    public void Remove(string key) => Set(_items.Where(i => i.Key != key));

    /// <summary>Puts it at that place in the order (the others close up).</summary>
    public void Move(string key, int index)
    {
        var a = Find(key);
        if (a == null) return;
        var rest = _items.Where(i => i.Key != key).ToList();
        rest.Insert(Math.Clamp(index, 0, rest.Count), a);
        if (!rest.Select(i => i.Key).SequenceEqual(_items.Select(i => i.Key))) Set(rest);
    }

    /// <summary>The next size it can be (music big, then small, and round again).</summary>
    public void Resize(string key)
    {
        var a = Find(key);
        if (a == null || Of(a.Kind) is not { Sizes.Length: > 1 } k) return;
        int at = Array.FindIndex(k.Sizes, s => s.W == a.W && s.H == a.H);
        var (w, h) = k.Sizes[(at + 1) % k.Sizes.Length];
        Set(_items.Select(i => i.Key == key ? i with { W = w, H = h } : i));
    }

    public void Rename(string key, string name)
    {
        name = Cut(name.Trim());
        if (name.Length == 0) return;
        Set(_items.Select(i => i.Key == key && i.IsFolder ? i with { Name = name } : i));
    }

    /// <summary>An app from the island goes into the folder.</summary>
    public void IntoFolder(string appKey, string folderKey)
    {
        var a = Find(appKey);
        var f = Find(folderKey);
        if (a is not { IsApp: true } || f is not { IsFolder: true } || f.Inside.Count >= MaxInFolder) return;
        var inside = f.Inside.Where(x => !x.Target.Equals(a.Target, StringComparison.OrdinalIgnoreCase)).Append(new App(a.Name, a.Target)).ToList();
        Set(_items.Where(i => i.Key != appKey).Select(i => i.Key == folderKey ? i with { Apps = inside } : i));
    }

    public void AddToFolder(string folderKey, App app)
    {
        var f = Find(folderKey);
        if (f is not { IsFolder: true } || !Valid(app) || f.Inside.Count >= MaxInFolder ||
            f.Inside.Any(x => x.Target.Equals(app.Target, StringComparison.OrdinalIgnoreCase))) return;
        Set(_items.Select(i => i.Key == folderKey ? i with { Apps = f.Inside.Append(app with { Name = Cut(app.Name) }).ToList() } : i));
    }

    public void RemoveFromFolder(string folderKey, string target)
    {
        var f = Find(folderKey);
        if (f is not { IsFolder: true }) return;
        Set(_items.Select(i => i.Key == folderKey ? i with { Apps = f.Inside.Where(x => x.Target != target).ToList() } : i));
    }

    /// <summary>An app from a folder goes back onto the island, after the folder.</summary>
    public void OutOfFolder(string folderKey, string target)
    {
        var f = Find(folderKey);
        var app = f?.Inside.FirstOrDefault(x => x.Target == target);
        if (f == null || app == null || Full) return;
        var list = new List<Item>();
        foreach (var i in _items)
        {
            if (i.Key == folderKey)
            {
                list.Add(i with { Apps = f.Inside.Where(x => x.Target != target).ToList() });
                if (!HasApp(target)) list.Add(Keyed(new Item("app", 1, 1, app.Name, app.Target)));
            }
            else list.Add(i);
        }
        Set(list);
    }

    public void Reset() => Set(Standard().Select(Keyed));

    // ------------------------------------------------------------------ saving

    static string Cut(string s) => s.Length > MaxName ? s[..MaxName] : s;

    /// <summary>A Start-menu id worth keeping: no quotes or line breaks (it goes on a command line).</summary>
    public static bool Valid(App a) =>
        a.Name.Trim().Length > 0 && a.Target.Length is > 0 and < 400 && a.Target.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) < 0;

    public string Text()
    {
        var arr = new JsonArray();
        foreach (var i in _items)
        {
            var o = new JsonObject { ["k"] = i.Kind, ["w"] = i.W, ["h"] = i.H };
            if (i.Name.Length > 0) o["n"] = i.Name;
            if (i.Target.Length > 0) o["t"] = i.Target;
            if (i.IsFolder) o["apps"] = new JsonArray(i.Inside.Select(a => (JsonNode)new JsonObject { ["n"] = a.Name, ["t"] = a.Target }).ToArray());
            arr.Add(o);
        }
        return new JsonObject { ["v"] = 1, ["items"] = arr }.ToJsonString();
    }

    /// <summary>The saved island, or null when there's none (or it can't be read): then the standard one.</summary>
    public static List<Item>? Read(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            if (JsonNode.Parse(text) is not JsonObject root || root["items"] is not JsonArray arr) return null;
            var got = new List<Item>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var n in arr)
            {
                if (n is not JsonObject o || got.Count >= MaxItems) continue;
                string k = S(o, "k");
                int w = I(o, "w"), h = I(o, "h");
                if (k == "app")
                {
                    var a = new App(Cut(S(o, "n")), S(o, "t"));
                    if (Valid(a) && seen.Add("app:" + a.Target)) got.Add(new Item("app", 1, 1, a.Name, a.Target));
                }
                else if (k == "folder")
                {
                    var apps = (o["apps"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                        .Select(x => new App(Cut(S(x, "n")), S(x, "t"))).Where(Valid)
                        .DistinctBy(a => a.Target.ToLowerInvariant()).Take(MaxInFolder).ToList();
                    var name = Cut(S(o, "n").Trim());
                    got.Add(new Item("folder", 1, 1, name.Length > 0 ? name : "Folder", "", apps));
                }
                else if (Of(k) is { } kind && seen.Add(k))
                {
                    var size = kind.Sizes.Any(s => s.W == w && s.H == h) ? (w, h) : kind.Sizes[0];
                    got.Add(new Item(k, size.Item1, size.Item2));
                }
            }
            return got;
        }
        catch { return null; }
    }

    static string S(JsonObject o, string k) { try { return o[k]?.GetValue<string>() ?? ""; } catch { return ""; } }
    static int I(JsonObject o, string k) { try { return o[k]?.GetValue<int>() ?? 0; } catch { return 0; } }
}
