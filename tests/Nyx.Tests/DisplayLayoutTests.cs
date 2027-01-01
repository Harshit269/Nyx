using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class DisplayLayoutTests
{
    /// <summary>One path per (picture, screen) pair.</summary>
    static DisplayLayout.Layout Of(params (byte Picture, byte Screen)[] paths)
    {
        byte[] b = new byte[paths.Length * 72], modes = new byte[paths.Length * 64];
        for (int i = 0; i < paths.Length; i++)
        {
            b[i * 72] = b[i * 72 + 8] = b[i * 72 + 12] = (byte)i; // a graphics chip and a number each, whatever they show
            b[i * 72 + 28] = paths[i].Screen;
            modes[i * 64 + 29] = paths[i].Picture; // where on the desktop
        }
        return new(b, modes);
    }

    [Fact]
    public void Screens_that_showed_the_same_do_so_again()
    {
        var before = Of((1, 1), (1, 2));               // laptop and projector, the same on both
        var extended = Of((1, 1), (2, 2), (3, 9));     // Windows extended onto everything, the phone's display too
        Assert.True(DisplayLayout.Changed(before, extended, Of((1, 1), (2, 2)))); // the phone's is off again
    }

    [Fact]
    public void A_screen_that_was_off_goes_off_again() =>
        Assert.True(DisplayLayout.Changed(Of((1, 1)), Of((1, 1), (2, 2), (3, 9)), Of((1, 1), (2, 2))));

    [Fact]
    public void It_goes_back_too_when_the_phones_display_never_came() =>
        Assert.True(DisplayLayout.Changed(Of((1, 1), (1, 2)), Of((1, 1), (2, 2)), Of((1, 1), (2, 2))));

    [Fact]
    public void A_new_display_that_started_as_a_copy_stays_off() =>
        Assert.False(DisplayLayout.Changed(Of((1, 1), (1, 9)), Of((1, 1), (2, 9)), Of((1, 1))));

    [Fact]
    public void Nothing_is_touched_when_nothing_changed_or_you_changed_it()
    {
        var before = Of((1, 1), (2, 2));
        Assert.False(DisplayLayout.Changed(before, Of((1, 1), (2, 2), (3, 9)), before)); // as it was
        Assert.False(DisplayLayout.Changed(Of((1, 1), (1, 2)), Of((1, 1), (2, 2), (3, 9)), Of((1, 1)))); // the projector was unplugged
        Assert.False(DisplayLayout.Changed(Of((1, 1)), Of((1, 1), (2, 2), (3, 9)), Of((1, 1), (2, 2), (3, 3)))); // another one was plugged in
    }

    [Fact]
    public void This_computers_screens_can_be_read()
    {
        if (DisplayLayout.Now() is not { } now) return; // a build server without a screen
        Assert.True(now.SameAs(DisplayLayout.Now()!));
        Assert.InRange(now.Pictures, 0, Math.Max(now.Screens.Count, 0));
    }
}
