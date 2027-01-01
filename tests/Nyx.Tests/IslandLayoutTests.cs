using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class IslandLayoutTests
{
    static IslandLayout.App App(string name) => new(name, "Vendor." + name.Replace(" ", "") + "!App");

    static bool Overlap(IReadOnlyList<IslandLayout.Spot> spots)
    {
        var cells = new HashSet<(int, int)>();
        foreach (var s in spots)
            for (int y = s.Y; y < s.Y + s.Item.H; y++)
                for (int x = s.X; x < s.X + s.Item.W; x++)
                    if (!cells.Add((x, y)) || x >= IslandLayout.Columns) return true;
        return false;
    }

    [Fact]
    public void Standard_island_packs_into_three_rows_without_overlap()
    {
        var spots = IslandLayout.Pack(IslandLayout.Standard());
        Assert.False(Overlap(spots));
        Assert.Equal(3, IslandLayout.Rows(spots));
        // music and timer side by side, clipboard over system on the right
        Assert.Equal((0, 0), (spots[0].X, spots[0].Y));
        Assert.Equal((2, 0), (spots[1].X, spots[1].Y));
        Assert.Equal((4, 0), (spots[2].X, spots[2].Y));
        Assert.Equal((4, 1), (spots[3].X, spots[3].Y));
    }

    [Fact]
    public void Small_tiles_fill_the_first_free_place()
    {
        var items = new List<IslandLayout.Item> { new("music", 2, 2), new("mute", 1, 1), new("lock", 1, 1), new("timer", 2, 2), new("shot", 1, 1) };
        var spots = IslandLayout.Pack(items);
        Assert.False(Overlap(spots));
        Assert.Equal((2, 0), (spots[1].X, spots[1].Y));
        Assert.Equal((3, 0), (spots[2].X, spots[2].Y));
        Assert.Equal((4, 0), (spots[3].X, spots[3].Y)); // the 2x2 fits beside them
        Assert.Equal((2, 1), (spots[4].X, spots[4].Y)); // back to the hole under the small ones
    }

    [Fact]
    public void Saved_island_comes_back_the_same()
    {
        string saved = "";
        var a = new IslandLayout("", t => saved = t);
        a.Add("calendar");
        a.AddApp(App("Spotify"));
        var f = a.AddFolder("Games");
        a.AddToFolder(f, App("Steam"));
        a.AddToFolder(f, App("Epic Games"));
        a.Resize(a.Items.First(i => i.Kind == "music").Key);

        var b = new IslandLayout(saved);
        Assert.Equal(a.Items.Select(i => (i.Kind, i.W, i.H, i.Name, i.Target)), b.Items.Select(i => (i.Kind, i.W, i.H, i.Name, i.Target)));
        Assert.Equal(new[] { "Steam", "Epic Games" }, b.Items.Single(i => i.IsFolder).Inside.Select(x => x.Name));
        Assert.Equal((2, 1), (b.Items[0].W, b.Items[0].H));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"items\":5}")]
    public void Unreadable_settings_give_the_standard_island(string text)
    {
        var l = new IslandLayout(text);
        Assert.Equal(IslandLayout.Standard().Select(i => i.Kind), l.Items.Select(i => i.Kind));
    }

    [Fact]
    public void Junk_in_the_settings_is_left_out()
    {
        const string text = """
        {"v":1,"items":[
          {"k":"music","w":5,"h":9},
          {"k":"music","w":2,"h":2},
          {"k":"selfdestruct","w":1,"h":1},
          {"k":"app","n":"Bad","t":"x\" & calc"},
          {"k":"app","n":"","t":"Vendor.Blank!App"},
          {"k":"app","n":"Good","t":"Vendor.Good!App"},
          {"k":"app","n":"Good again","t":"vendor.good!app"},
          {"k":"folder","n":"","apps":[{"n":"A","t":"Vendor.A!App"},{"n":"A twice","t":"Vendor.A!App"},{"n":"Bad","t":"y\n"}]},
          "nonsense", 42
        ]}
        """;
        var items = IslandLayout.Read(text)!;
        Assert.Equal(new[] { "music", "app", "folder" }, items.Select(i => i.Kind));
        Assert.Equal((2, 2), (items[0].W, items[0].H)); // a size it can't be falls back to its first
        Assert.Equal("Good", items[1].Name);
        Assert.Equal("Folder", items[2].Name);
        Assert.Single(items[2].Inside);
    }

    [Fact]
    public void Each_widget_and_app_only_once()
    {
        var l = new IslandLayout();
        int n = l.Items.Count;
        l.Add("music");
        l.AddApp(App("Spotify"));
        l.AddApp(App("Spotify"));
        Assert.Equal(n + 1, l.Items.Count);
        Assert.DoesNotContain(l.Missing, k => k.Id == "music");
        Assert.Contains(l.Missing, k => k.Id == "calendar");
    }

    [Fact]
    public void Moving_puts_it_at_that_place()
    {
        var l = new IslandLayout();
        var lockKey = l.Items.First(i => i.Kind == "lock").Key;
        l.Move(lockKey, 0);
        Assert.Equal("lock", l.Items[0].Kind);
        l.Move(lockKey, 99);
        Assert.Equal("lock", l.Items[^1].Kind);
    }

    [Fact]
    public void Resizing_goes_round_the_sizes_and_skips_one_size_tiles()
    {
        var l = new IslandLayout();
        var music = l.Items.First(i => i.Kind == "music").Key;
        l.Resize(music);
        Assert.Equal((2, 1), (l.Find(music)!.W, l.Find(music)!.H));
        l.Resize(music);
        Assert.Equal((2, 2), (l.Find(music)!.W, l.Find(music)!.H));
        var mute = l.Items.First(i => i.Kind == "mute").Key;
        l.Resize(mute);
        Assert.Equal((1, 1), (l.Find(mute)!.W, l.Find(mute)!.H));
    }

    [Fact]
    public void Apps_go_into_folders_and_back_out()
    {
        var l = new IslandLayout();
        l.AddApp(App("Spotify"));
        var folder = l.AddFolder("Music apps");
        var app = l.Items.First(i => i.IsApp).Key;

        l.IntoFolder(app, folder);
        Assert.DoesNotContain(l.Items, i => i.IsApp);
        Assert.Equal("Spotify", l.Find(folder)!.Inside.Single().Name);

        l.OutOfFolder(folder, App("Spotify").Target);
        Assert.Empty(l.Find(folder)!.Inside);
        int f = l.Items.ToList().FindIndex(i => i.Key == folder);
        Assert.True(l.Items[f + 1].IsApp); // right after the folder

        l.AddToFolder(folder, App("Discord"));
        l.AddToFolder(folder, App("Discord"));
        Assert.Single(l.Find(folder)!.Inside);
        l.RemoveFromFolder(folder, App("Discord").Target);
        Assert.Empty(l.Find(folder)!.Inside);
    }

    [Fact]
    public void Only_apps_go_into_folders()
    {
        var l = new IslandLayout();
        var folder = l.AddFolder();
        var other = l.AddFolder();
        l.IntoFolder(l.Items.First(i => i.Kind == "music").Key, folder);
        l.IntoFolder(other, folder);
        Assert.Empty(l.Find(folder)!.Inside);
        Assert.NotNull(l.Find(other));
    }

    [Fact]
    public void Folder_names_are_trimmed_and_never_empty()
    {
        var l = new IslandLayout();
        var f = l.AddFolder("   ");
        Assert.Equal("Folder", l.Find(f)!.Name);
        l.Rename(f, "  Games  ");
        Assert.Equal("Games", l.Find(f)!.Name);
        l.Rename(f, "   ");
        Assert.Equal("Games", l.Find(f)!.Name);
        l.Rename(f, new string('x', 100));
        Assert.Equal(IslandLayout.MaxName, l.Find(f)!.Name.Length);
    }

    [Fact]
    public void A_full_island_takes_no_more()
    {
        var l = new IslandLayout();
        for (int i = 0; i < 100; i++) l.AddApp(App("App " + i));
        Assert.Equal(IslandLayout.MaxItems, l.Items.Count);
        Assert.True(l.Full);
        Assert.Equal("", l.AddFolder());
    }

    [Fact]
    public void Changes_are_saved_and_told()
    {
        int saves = 0, told = 0;
        var l = new IslandLayout("", _ => saves++);
        l.Changed += () => told++;
        l.Add("notes");
        l.Remove(l.Items[0].Key);
        l.Reset();
        Assert.Equal(3, saves);
        Assert.Equal(3, told);
        Assert.Equal(IslandLayout.Standard().Select(i => i.Kind), l.Items.Select(i => i.Kind));
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(65, "01:05")]
    [InlineData(25 * 60, "25:00")]
    [InlineData(3600 + 61, "1:01:01")]
    [InlineData(-5, "00:00")]
    public void Timer_reads_as_minutes_and_seconds(int seconds, string shown) => Assert.Equal(shown, IslandData.Clock(seconds));

    [Fact]
    public void Every_kind_has_a_usable_first_size()
    {
        foreach (var k in IslandLayout.Kinds)
        {
            Assert.NotEmpty(k.Sizes);
            Assert.All(k.Sizes, s => Assert.InRange(s.W, 1, IslandLayout.Columns));
            Assert.Equal(k.Widget, k.Sizes[0] != (1, 1));
        }
        Assert.Equal(IslandLayout.Kinds.Length, IslandLayout.Kinds.Select(k => k.Id).Distinct().Count());
    }
    [Theory]
    [InlineData("", false, "bar")]
    [InlineData("", true, "tuck")]
    [InlineData("pill", true, "pill")]
    [InlineData("tuck", false, "tuck")]
    [InlineData("nonsense", false, "bar")]
    public void Closed_look_starts_as_the_thin_bar(string saved, bool oldTuck, string mode) => Assert.Equal(mode, Island.ModeOf(saved, oldTuck));

    [Theory]
    [InlineData("100", 100)]
    [InlineData("10", 70)]
    [InlineData("900", 150)]
    [InlineData("big", 100)]
    [InlineData("", 100)]
    public void Island_size_stays_in_range(string saved, int pct) => Assert.Equal(pct, Island.SizeOf(saved));
    [Theory]
    [InlineData("#000000", false)]
    [InlineData("#0B1630", false)]
    [InlineData("#F4F4F2", true)]
    [InlineData("#FFB020", true)]
    [InlineData("#EB2F37", false)]
    public void Light_colours_get_dark_text(string hex, bool light) => Assert.Equal(light, IslandColours.IsLight(IslandColours.Parse(hex)!.Value));

    [Theory]
    [InlineData("#1c1c1f")]
    [InlineData("#EB2F37")]
    public void Colours_read_back_as_written(string hex) => Assert.Equal(hex.ToUpperInvariant(), IslandColours.Hex(IslandColours.Parse(hex)!.Value));

    [Theory]
    [InlineData("")]
    [InlineData("red")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    public void Bad_colours_are_ignored(string hex) => Assert.Null(IslandColours.Parse(hex));

    [Fact]
    public void Every_preset_colour_reads()
    {
        foreach (var (_, hex) in IslandColours.Bodies.Concat(IslandColours.Accents)) Assert.NotNull(IslandColours.Parse(hex));
        Assert.True(IslandColours.Light(IslandColours.Deep(120)) < 0.05); // a picked island colour stays deep
    }
    [Fact]
    public void Sound_bars_sit_midway_for_a_steady_sound_and_stand_tall_on_a_beat()
    {
        double steady = SoundLevels.Normalised(-20, -20, -14);   // as loud as lately (dB)
        double beat = SoundLevels.Normalised(-11, -20, -11);     // well above it
        double quiet = SoundLevels.Normalised(-30, -20, -14);    // a quiet part
        Assert.InRange(steady, 0.3, 0.6);
        Assert.True(beat > 0.9);
        Assert.Equal(0, quiet);
        Assert.Equal(0, SoundLevels.Normalised(SoundBands.Silent, -20, -14));
    }
    [Theory]
    [InlineData("Progman", true)]                    // the desktop
    [InlineData("WorkerW", true)]
    [InlineData("Windows.UI.Core.CoreWindow", true)] // Start and search
    [InlineData("Chrome_WidgetWin_1", false)]        // a browser, maybe with a full-screen video
    [InlineData("UnityWndClass", false)]
    public void The_desktop_is_not_a_full_screen_app(string windowClass, bool windows) => Assert.Equal(windows, Quiet.PartOfWindows(windowClass));

    [Fact]
    public void Sound_lines_follow_the_island_or_accent_or_have_their_own_colour()
    {
        var body = IslandColours.Parse("#330B0B")!.Value;
        var accent = IslandColours.Parse("#EB2F37")!.Value;
        Assert.Equal(body, IslandColours.WavesOf("island", body, accent));
        Assert.Equal(accent, IslandColours.WavesOf("accent", body, accent));
        Assert.Equal("#3DD68C", IslandColours.Hex(IslandColours.WavesOf("#3DD68C", body, accent)));
        Assert.Equal(body, IslandColours.WavesOf("nonsense", body, accent));
    }

    [Theory]
    [InlineData(700, 96, 700)]    // room on both sides: where you put it
    [InlineData(0, 96, 66)]       // against an edge it keeps its gap
    [InlineData(1536, 96, 1470)]
    [InlineData(1536, 500, 1268)] // and moves in as it opens
    [InlineData(100, 1600, 768)]  // wider than the screen: the middle
    public void A_moved_island_stays_whole_on_the_screen(double middle, double width, double expected) =>
        Assert.Equal(expected, Island.Fit(middle, width, 1536, 18));

    [Theory]
    [InlineData("", 0.5)]
    [InlineData("0.25", 0.25)]
    [InlineData("1", 1)]
    [InlineData("7", 0.5)]
    [InlineData("NaN", 0.5)]
    [InlineData("junk", 0.5)]
    public void The_islands_place_is_read_back_or_the_middle(string saved, double expected) => Assert.Equal(expected, Island.PlaceOf(saved));

    [Fact]
    public void Let_go_near_the_middle_it_settles_there()
    {
        Assert.Equal(768, Island.Snapped(785, 1536));
        Assert.Equal(800, Island.Snapped(800, 1536));
    }

    [Fact]
    public void A_minute_more_on_a_paused_timer_is_exactly_a_minute_and_keeps_the_set_time()
    {
        IslandData.TimerReset();
        int set = IslandData.TimerSet;
        IslandData.TimerToggle();          // going
        IslandData.TimerToggle();          // paused part way
        int left = IslandData.TimerLeft;
        IslandData.TimerAdd(60);
        Assert.Equal(left + 60, IslandData.TimerLeft);
        Assert.Equal(set, IslandData.TimerSet);
        IslandData.TimerReset();
        Assert.Equal(set, IslandData.TimerLeft);
    }

    [Fact]
    public void A_folder_off_the_screen_while_the_apps_are_read_gets_their_icons_all_the_same()
    {
        static FieldInfo Icons(string field) => typeof(IslandIcons).GetField(field, BindingFlags.NonPublic | BindingFlags.Static)!;
        Icons("_loading").SetValue(null, new TaskCompletionSource().Task); // the Start menu is still being read
        try
        {
            Sta.Run(() =>
            {
                var folder = (ContentControl)IslandTiles.Make(new IslandLayout.Item("folder", 1, 1, "Work", Apps: new[] { App("Word") }), _ => { });
                var before = folder.Content;
                folder.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); // the list of things to add is opened over it
                ((Action?)Icons("AppsReady").GetValue(null))?.Invoke();
                Assert.NotSame(before, folder.Content); // made again, with what was read
            });
        }
        finally { Icons("_loading").SetValue(null, null); }
    }
}
