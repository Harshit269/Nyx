using System.Windows;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class PhoneMirrorTests
{
    static readonly Size Area = new(400, 800);

    [Fact]
    public void A_quick_click_is_a_tap_and_a_held_one_a_long_press()
    {
        var tap = PhoneMirror.Gesture(new Point(100, 200), new Point(102, 201), TimeSpan.FromMilliseconds(120), Area);
        Assert.Equal("tap", tap["a"]!.ToString());
        Assert.Equal(0.25, (double)tap["x"]!, 3);
        Assert.Equal(0.25, (double)tap["y"]!, 3);
        Assert.Equal("long", PhoneMirror.Gesture(new Point(100, 200), new Point(100, 200), TimeSpan.FromMilliseconds(800), Area)["a"]!.ToString());
    }

    [Fact]
    public void A_drag_is_a_swipe_and_everything_stays_on_the_screen()
    {
        var s = PhoneMirror.Gesture(new Point(200, 700), new Point(200, -50), TimeSpan.FromMilliseconds(5000), Area);
        Assert.Equal("swipe", s["a"]!.ToString());
        Assert.Equal(0.875, (double)s["y"]!, 3);
        Assert.Equal(0.0, (double)s["y2"]!, 3);          // dragged off the top: clamped
        Assert.Equal(1500, (int)s["ms"]!);               // a long hold is capped
    }

    [Fact]
    public void Wheel_turns_are_added_up_into_one_swipe()
    {
        var w = new WheelSwipes();
        Assert.Null(w.Take());
        w.Add(120); // up: the finger moves down
        var up = w.Take()!.Value;
        Assert.Equal(0.35, up.From, 3);
        Assert.Equal(0.65, up.To, 3);
        Assert.Null(w.Take()); // used up

        for (int i = 0; i < 4; i++) w.Add(-3); // a touchpad's tiny turns
        Assert.Null(w.Take());                 // too little yet, but not forgotten
        for (int i = 0; i < 36; i++) w.Add(-3);
        var down = w.Take()!.Value;
        Assert.Equal(0.65, down.From, 3);
        Assert.Equal(0.35, down.To, 3);

        w.Add(5000); // never off the phone's screen
        var far = w.Take()!.Value;
        Assert.Equal(0.2, far.From, 3);
        Assert.Equal(0.8, far.To, 3);

        w.Add(600); w.Add(-120); // the other way now: at once, not after the rest of the old one
        Assert.True(w.Take()!.Value.From > 0.5);
    }

    [Fact]
    public void The_window_stays_where_you_put_it_when_the_phone_turns()
    {
        var area = new Rect(0, 0, 1920, 1040);
        var chrome = new Size(16, 39);
        var first = MirrorWindow.Place(area, chrome, 9 / 20.0, 1, new Point(960, 520));
        Assert.Equal(960, first.X + first.Width / 2, 0);
        Assert.Equal(1040 * 0.86 + 39, first.Height, 0);

        // half as big, over on the left
        var wide = MirrorWindow.Place(area, chrome, 20 / 9.0, 0.5, new Point(400, 400));
        Assert.Equal(400, wide.X + wide.Width / 2, 0);
        Assert.Equal(400, wide.Y + wide.Height / 2, 0);
        Assert.Equal(1920 * 0.35 + 16, wide.Width, 0);

        // near the edge of a second monitor left of the main one: all of it stays on that monitor
        var left = new Rect(-1280, 0, 1280, 984);
        var r = MirrorWindow.Place(left, chrome, 20 / 9.0, 1.4, new Point(-1200, 40));
        Assert.True(r.Left >= left.Left && r.Right <= left.Right && r.Top >= left.Top && r.Bottom <= left.Bottom);
    }
}
