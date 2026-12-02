using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>With a made-up pointer: this PC's mouse is never moved.</summary>
public class PointerPumpTests
{
    static JsonObject Mouse(int dx, int dy = 0) => new() { ["t"] = "mouse", ["dx"] = dx, ["dy"] = dy };
    static JsonObject Click() => new() { ["t"] = "click", ["b"] = "left" };

    sealed class Desk : IDisposable
    {
        public readonly List<(long At, int X, int Y)> Moves = new();
        public readonly List<(int X, int Y)> Clicks = new();
        public int X, Y, Released;
        readonly System.Diagnostics.Stopwatch _t = System.Diagnostics.Stopwatch.StartNew();
        public readonly PointerPump Pump;
        public Desk() => Pump = new PointerPump(
            (x, y) => { lock (Moves) { X += x; Y += y; Moves.Add((_t.ElapsedMilliseconds, x, y)); } },
            _ => { lock (Moves) Clicks.Add((X, Y)); },
            () => Interlocked.Increment(ref Released));
        public void Until(Func<bool> ok) { for (int i = 0; i < 300 && !ok(); i++) Thread.Sleep(10); Assert.True(ok()); }
        public void Dispose() => Pump.Dispose();
    }

    [Fact]
    public void Nothing_is_lost()
    {
        using var d = new Desk();
        int sx = 0, sy = 0;
        var rnd = new Random(1);
        for (int i = 0; i < 120; i++)
        {
            int x = rnd.Next(-40, 60), y = rnd.Next(-30, 30);
            (sx, sy) = (sx + x, sy + y);
            d.Pump.Add(Mouse(x, y));
            if (i % 4 == 0) Thread.Sleep(rnd.Next(0, 25));
        }
        d.Until(() => d.X == sx && d.Y == sy);
    }

    [Fact]
    public void A_click_lands_after_the_whole_move()
    {
        using var d = new Desk();
        d.Pump.Add(Mouse(700, -300));
        d.Pump.Add(Click());
        d.Pump.Add(Mouse(50));
        d.Until(() => d.Clicks.Count == 1 && d.X == 750);
        Assert.Equal((700, -300), d.Clicks[0]);
    }

    [Fact]
    public void A_late_lump_is_spread_and_soon_there()
    {
        using var d = new Desk();
        d.Pump.Add(Mouse(200));
        d.Until(() => d.X == 200);
        lock (d.Moves)
        {
            Assert.True(d.Moves.Count >= 4, $"{d.Moves.Count} steps");
            Assert.All(d.Moves, m => Assert.True(m.X > 0)); // never back and forth
        }
    }

    [Fact]
    public void Letting_go_forgets_what_was_waiting()
    {
        using var d = new Desk();
        d.Pump.Release();
        d.Until(() => d.Released == 1);
        d.Pump.Add(Mouse(10));
        d.Until(() => d.X == 10);
    }

    [Fact]
    public void Ending_lets_go()
    {
        var d = new Desk();
        d.Dispose();
        Assert.Equal(1, d.Released);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    [InlineData(1)]
    [InlineData(-3)]
    public void Steps_always_arrive(int left)
    {
        int sum = 0, n = 0;
        double share = PointerPump.Share(8.3);
        for (int l = left; l != 0 && n < 100; n++) { int s = PointerPump.Step(l, share); l -= s; sum += s; }
        Assert.Equal(left, sum);
        Assert.True(n <= 8, $"{n} ticks"); // a hundredth of a second or two, whatever the distance
    }

    [Theory]
    [InlineData("ctrl_c")]
    [InlineData("alt_f4")]
    [InlineData("")]
    public void Gestures_outside_the_list_are_refused(string g) =>
        Assert.False(RemoteInput.Handle(new JsonObject { ["t"] = "gesture", ["g"] = g }));
}
