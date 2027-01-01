using System.Windows;
using System.Windows.Input;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>The speaker button over the mirrored phone, with the volume bar that slides out of it.</summary>
public class SoundPillTests
{
    static void Point(SoundPill pill, RoutedEvent what) => pill.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = what });

    [Fact]
    public void The_bar_slides_out_under_the_pointer() => Sta.Run(() =>
    {
        var pill = new SoundPill("on", "off");
        Assert.False(pill.IsOpen);
        Point(pill, Mouse.MouseEnterEvent);
        Assert.True(pill.IsOpen);
        Point(pill, Mouse.MouseLeaveEvent);
        Assert.True(pill.IsOpen); // not at once: the pointer may only have slipped off
    });

    [Fact]
    public void Moving_the_bar_tells_the_mirror_and_turning_it_up_unmutes() => Sta.Run(() =>
    {
        var pill = new SoundPill("on", "off");
        int told = 0;
        pill.Changed += () => told++;
        pill.SetLevel(0.4);
        pill.Toggle();
        Assert.True(pill is { Muted: true, Silent: true, Level: 0.4 });
        pill.SetLevel(0.45);
        Assert.True(pill is { Muted: false, Silent: false, Level: 0.45 });
        pill.SetLevel(-1);
        Assert.True(pill is { Muted: false, Silent: true, Level: 0 }); // the bar all the way down is silence too
        pill.Toggle();
        Assert.True(pill is { Muted: false, Silent: false, Level: 0.3 }); // one click brings sound back
        Assert.Equal(0.3, new SoundPill("on", "off").Level); // and the next mirror isn't silent either
        Assert.Equal(5, told);
    });

    [Fact]
    public void The_phones_sound_gets_quieter_in_a_slide_not_in_a_jump()
    {
        static byte[] Loud(int n) { var b = new byte[n * 2]; for (int i = 0; i < n; i++) BitConverter.TryWriteBytes(b.AsSpan(i * 2), (short)10000); return b; }
        static short At(byte[] pcm, int i) => BitConverter.ToInt16(pcm, i * 2);

        var same = PhoneAudio.AtLevel(Loud(1920), 1, 1);
        Assert.Equal(10000, At(same, 1919));
        var half = PhoneAudio.AtLevel(Loud(1920), 0.5, 0.5);
        Assert.True(At(half, 0) == 5000 && At(half, 1919) == 5000);
        var down = PhoneAudio.AtLevel(Loud(1920), 1, 0);
        Assert.True(At(down, 0) > 9900 && At(down, 960) is > 4900 and < 5100 && At(down, 1919) < 50);
        Assert.Equal(At(down, 700), At(down, 701)); // left and right stay together
    }
}
