using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class FocusTests
{
    DateTime _now = new(2026, 12, 6, 14, 0, 0);
    FocusState Make() => new(() => _now);

    [Fact]
    public void RunsOutByItself()
    {
        var f = Make();
        Assert.False(f.On);
        f.Start(TimeSpan.FromMinutes(30));
        Assert.True(f.On);
        Assert.Equal(new DateTime(2026, 12, 6, 14, 30, 0), f.Until);
        Assert.Equal("Focus until " + f.Until!.Value.ToString("t"), f.Label());
        Assert.Equal("30 min left", f.Left());
        _now = _now.AddMinutes(29.5);
        Assert.Equal("1 min left", f.Left());
        _now = _now.AddMinutes(1);
        Assert.False(f.On);
        Assert.Equal("", f.Saved);
    }

    [Fact]
    public void UntilYouEndIt()
    {
        var f = Make();
        f.Start(null);
        _now = _now.AddDays(3);
        Assert.True(f.On);
        Assert.Null(f.Until);
        Assert.Equal("Focus on", f.Label());
        Assert.Equal("", f.Left());
        f.End();
        Assert.False(f.On);
    }

    [Fact]
    public void ADayLongSaysWhichDay()
    {
        var f = Make();
        f.Start(TimeSpan.FromHours(24));
        var u = f.Until!.Value;
        Assert.Equal("Focus until " + u.ToString("ddd") + " " + u.ToString("t"), f.Label());
        Assert.EndsWith(u.ToString("t"), f.Label()); // the whole time, not one letter of it
        Assert.Equal("24 h left", f.Left());
    }

    [Fact]
    public void LongerTimesReadWell()
    {
        var f = Make();
        f.Start(TimeSpan.FromMinutes(70));
        Assert.Equal("1 h 10 min left", f.Left());
        f.Start(TimeSpan.FromHours(2));
        Assert.Equal("2 h left", f.Left());
    }

    [Fact]
    public void FollowsThePhonesDoNotDisturb_UnlessToldNot()
    {
        var f = Make();
        f.SetPhoneDnd(true);
        Assert.True(f.On);
        Assert.True(f.ByPhone);
        Assert.Equal("Focus with your phone", f.Label());
        f.FollowPhone = false;
        Assert.False(f.On);
        f.FollowPhone = true;
        // started by you as well: yours shows (with its time), and ending it leaves the phone's
        f.Start(TimeSpan.FromHours(1));
        Assert.False(f.ByPhone);
        f.End();
        Assert.True(f.On);
        f.SetPhoneDnd(false);
        Assert.False(f.On);
    }

    [Fact]
    public void SurvivesARestart_ButNotPastItsEnd()
    {
        var f = Make();
        f.Start(TimeSpan.FromHours(1));
        var g = Make();
        g.Restore(f.Saved);
        Assert.Equal(f.Until, g.Until);
        var h = Make();
        h.Start(null);
        var i = Make();
        i.Restore(h.Saved);
        Assert.True(i.On);
        var j = Make();
        j.Restore(new DateTime(2026, 12, 6, 13, 0, 0).ToString("o")); // already over
        Assert.False(j.On);
        var k = Make();
        k.Restore("nonsense");
        Assert.False(k.On);
    }

    [Fact]
    public void SummaryNamesTheBusiestAppsFirst()
    {
        var f = Make();
        Assert.Null(f.TakeSummary());
        foreach (var a in new[] { "Gmail", "WhatsApp", "WhatsApp", "Messages", "WhatsApp", "Slack", "Gmail", "" })
            f.Hold(a);
        Assert.Equal(8, f.HeldCount);
        var s = f.TakeSummary()!.Value;
        Assert.Equal("8 things came in while you focused", s.Title);
        Assert.Equal("3 from WhatsApp, 2 from Gmail, 1 from Messages and 2 more. Click to see them.", s.Body);
        Assert.Equal(0, f.HeldCount);
        Assert.Null(f.TakeSummary());
        f.Hold("Gmail");
        Assert.Equal(("1 thing came in while you focused", "1 from Gmail. Click to see them."), f.TakeSummary()!.Value);
    }

    [Theory]
    [InlineData(-600, 348, -1280, 0, -600)]   // on a screen left of the main one: where you clicked
    [InlineData(-1400, 348, -1280, 0, -1280)] // at its edges it stays inside
    [InlineData(-100, 348, -1280, 0, -348)]
    [InlineData(300, 644, 0, 566, 0)]         // taller than a small screen: from its top
    public void ThePanelStaysWithinTheScreen(double at, double length, double from, double to, double expected) =>
        Assert.Equal(expected, FocusPicker.Within(at, length, from, to));
}
