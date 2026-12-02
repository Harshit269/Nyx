using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class HomeLayoutTests
{
    static void Sound(IReadOnlyList<HomeLayout.Spot> all)
    {
        foreach (var s in all)
        {
            var k = HomeLayout.Of(s.Id);
            Assert.True(s.X >= 0 && s.Y >= 0 && s.X + s.W <= HomeLayout.Columns && s.W >= k.MinW && s.H >= k.MinH, s.ToString());
            Assert.True(s.Y == 0 || all.Any(o => o != s && o.Beside(s.X, s.W) && o.Y + o.H == s.Y), "floating: " + s);
            Assert.DoesNotContain(all, o => o != s && o.Beside(s.X, s.W) && o.Y < s.Y + s.H && s.Y < o.Y + o.H);
        }
        Assert.Equal(all.Count, all.Select(s => s.Id).Distinct().Count());
    }

    static HomeLayout.Spot At(IReadOnlyList<HomeLayout.Spot> all, string id) => all.First(s => s.Id == id);

    [Fact]
    public void The_standard_one_is_what_it_was()
    {
        var l = HomeLayout.Standard();
        Sound(l);
        Assert.Equal(new[] { "phone", "media", "notifs", "actions", "today", "texts" }, l.Select(s => s.Id));
        Assert.Equal(new HomeLayout.Spot("texts", 6, 13, 10, 6), l[^1]);
    }

    [Fact]
    public void Past_its_middle_they_change_places()
    {
        var l = HomeLayout.Standard();
        Assert.Equal(0, At(HomeLayout.Moved(l, "phone", 0, 1), "phone").Y); // not far enough
        var down = HomeLayout.Moved(l, "phone", 0, 4);
        Sound(down);
        Assert.True(At(down, "phone").Y > At(down, "notifs").Y);
        var up = HomeLayout.Moved(l, "texts", 6, 0);
        Sound(up);
        Assert.Equal(0, At(up, "texts").Y);
        Assert.True(At(up, "media").Y >= 6);
        var side = HomeLayout.Moved(l, "actions", 0, 6);
        Sound(side);
        Assert.Equal((0, 6), (At(side, "actions").X, At(side, "actions").Y));
    }

    [Fact]
    public void Anything_goes_and_stays_sound()
    {
        var r = new Random(7);
        var l = new HomeLayout();
        for (int i = 0; i < 4000; i++)
        {
            var any = l.Shown.Count == 0 ? "clock" : l.Shown[r.Next(l.Shown.Count)].Id;
            switch (l.Shown.Count == 0 ? 2 : r.Next(5))
            {
                case 0: l.Set(HomeLayout.Moved(l.Shown, any, r.Next(-3, 20), r.Next(-3, 40))); break;
                case 1: l.Set(HomeLayout.Resized(l.Shown, any, r.Next(0, 30), r.Next(0, 30), r.Next(2) == 0)); break;
                case 2: l.Show(HomeLayout.Kinds[r.Next(HomeLayout.Kinds.Length)].Id); break;
                case 3: if (r.Next(3) == 0) l.Hide(any); break;
                default: Sound(HomeLayout.Grown(l.Shown, new Dictionary<string, int> { [any] = r.Next(1, 12) })); break;
            }
            Sound(l.Shown);
            if (i % 100 == 0) Assert.Equal(l.Shown, new HomeLayout(l.Text()).Shown);
        }
    }

    [Fact]
    public void A_hidden_one_comes_back_its_size()
    {
        string saved = "";
        var l = new HomeLayout("", s => saved = s);
        l.Set(HomeLayout.Resized(l.Shown, "today", 8, 9));
        l.Hide("today");
        l = new HomeLayout(saved);
        Assert.Contains(l.Hidden, k => k.Id == "today");
        l.Show("today");
        Assert.Equal((8, 9), (At(l.Shown, "today").W, At(l.Shown, "today").H));
        l.Reset();
        Assert.Equal(HomeLayout.Standard(), l.Shown);
    }

    [Fact]
    public void A_gap_is_filled_first()
    {
        var l = new HomeLayout();
        l.Hide("media");
        l.Show("clock");
        Assert.Equal((6, 0), (At(l.Shown, "clock").X, At(l.Shown, "clock").Y));
        Sound(l.Shown);
    }

    [Fact]
    public void By_its_left_side()
    {
        var l = HomeLayout.Standard();
        var small = HomeLayout.Resized(l, "media", 7, 6, left: true);
        Assert.Equal((9, 7, 0), (At(small, "media").X, At(small, "media").W, At(small, "media").Y));
        var big = HomeLayout.Resized(l, "media", 99, 6, left: true);
        Sound(big);
        Assert.Equal((0, 16, 0), (At(big, "media").X, At(big, "media").W, At(big, "media").Y)); // the phone goes below
        Assert.True(At(big, "phone").Y >= 6);
        var least = HomeLayout.Resized(l, "media", 0, 6, left: true);
        Assert.Equal(16, At(least, "media").X + At(least, "media").W);
    }

    [Theory]
    [InlineData(5, 100, HomeSides.Left)]
    [InlineData(395, 100, HomeSides.Right)]
    [InlineData(200, 295, HomeSides.Bottom)]
    [InlineData(20, 280, HomeSides.Left | HomeSides.Bottom)]
    [InlineData(380, 280, HomeSides.Right | HomeSides.Bottom)]
    [InlineData(200, 5, HomeSides.None)]
    [InlineData(200, 150, HomeSides.None)]
    public void Which_side(double x, double y, HomeSides s) => Assert.Equal(s, HomeChrome.SidesAt(new(x, y), new(400, 300), false));

    [Fact]
    public void Neighbours_grow_along()
    {
        var l = HomeLayout.Grown(HomeLayout.Standard(), new Dictionary<string, int> { ["phone"] = 9 });
        Sound(l);
        Assert.Equal(9, At(l, "media").H);
        Assert.Equal(9, At(l, "notifs").Y);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("[]")]
    [InlineData("{\"on\":5}")]
    public void Junk_gives_the_standard_one(string s) => Assert.Equal(HomeLayout.Standard(), new HomeLayout(s).Shown);

    [Fact]
    public void Odd_values_are_put_right()
    {
        var l = new HomeLayout("{\"on\":[{\"id\":\"phone\",\"x\":-5,\"y\":99999,\"w\":900,\"h\":-2},{\"id\":\"phone\"},{\"id\":\"spaceship\"},{\"id\":7},{\"id\":\"clock\",\"x\":\"a\"}]}");
        Sound(l.Shown);
        Assert.Equal(2, l.Shown.Count);
        Assert.Empty(new HomeLayout("{\"on\":[]}").Shown); // all taken away is fine
    }
}
