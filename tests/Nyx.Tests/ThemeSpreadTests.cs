using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class ThemeSpreadTests
{
    [Fact]
    public void The_spread_never_pauses_on_its_way()
    {
        Assert.Equal(0, GooTransition.Spread(0));
        Assert.Equal(1, GooTransition.Spread(1), 6);
        Assert.True(GooTransition.Spread(0.2) > 0.1); // it gets going early
        // through the way there it always covers real ground
        for (double t = 0.1; t < 0.7; t += 0.02)
            Assert.True(GooTransition.Spread(t + 0.02) - GooTransition.Spread(t) > 0.004, $"nearly still at {t:0.00}");
    }

    [Fact]
    public void Easing_curves_match_css()
    {
        Assert.Equal(0.8024, Curve.Ease(0.5), 3);
        Assert.Equal(0, Curve.Spring(0));
        Assert.Equal(1, Curve.Spring(1));
        Assert.True(Curve.Spring(0.6) > 1); // it overshoots
    }
}
