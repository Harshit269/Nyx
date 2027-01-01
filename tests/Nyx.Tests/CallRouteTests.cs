using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class CallRouteTests
{
    static SoundPlace Out(string unit, string bus, bool builtIn, int shape = 1) => new("id-" + unit, "Speakers (" + unit + ")", unit, bus, shape, builtIn);
    static readonly SoundPlace Laptop = Out("Realtek(R) Audio", "HDAUDIO", true), Headset = Out("Some Headset", "USB", false),
        Surround = Out("7.1 Surround Sound", "ROOT", false), Mixer = Out("Virtual Mixer", "ROOT", true),
        Monitor = Out("Monitor", "HDAUDIO", false, 9), Phone = Out("Sam's phone Hands-Free HF Audio", "BTHHFENUM", false),
        Buds = Out("Sam's buds", "BTHHFENUM", false, 5);

    [Fact]
    public void A_call_belongs_where_you_told_windows_to_play_everything()
    {
        Assert.Same(Headset, CallRoute.Belongs(Headset, Laptop)); // Windows' settings only ever set the ordinary default
        Assert.Same(Laptop, CallRoute.Belongs(Laptop, Headset));
        Assert.Same(Buds, CallRoute.Belongs(Buds, Buds));
        Assert.Same(Monitor, CallRoute.Belongs(Monitor, Headset));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(0.3, 1, 1)] // seen in between two sliders that move together
    [InlineData(1, 0.3, 1)]
    [InlineData(0.3, 0.4, 0.4)] // it stays quieter: that's meant
    [InlineData(0, 1, 0)] // muted counts at once
    public void A_dip_while_two_sliders_move_isnt_heard(float past, float before, float now) => Assert.Equal(now, CallRoute.Steady(past, before));

    [Fact]
    public void Past_a_programs_own_output_to_the_headset_behind_it() => Assert.Same(Headset, CallRoute.Belongs(Surround, Headset));

    [Fact]
    public void But_a_programs_output_stays_when_theres_no_headset_for_calls()
    {
        foreach (var calls in new[] { null, Laptop, Mixer, Monitor, Phone, Surround }) Assert.Same(Surround, CallRoute.Belongs(Surround, calls));
    }

    /// <summary>A phone that joins over Bluetooth is an output too, for Windows: it could end up as the default.</summary>
    [Fact]
    public void Never_back_to_the_phone()
    {
        Assert.Same(Headset, CallRoute.Belongs(Phone, Headset));
        Assert.Null(CallRoute.Belongs(Phone, Phone));
        Assert.Null(CallRoute.Belongs(null, null));
        Assert.True(Phone.IsPhone);
        Assert.False(Buds.IsPhone);
    }

    [Fact]
    public void The_log_never_names_a_device()
    {
        foreach (var p in new[] { Laptop, Headset, Surround, Mixer, Monitor, Phone, Buds }) Assert.DoesNotContain(p.Unit, p.Kind);
        Assert.Equal("the laptop's own (HDAUDIO 1)", Laptop.Kind);
        Assert.Equal("a program's device (ROOT 1)", Mixer.Kind);
    }

    [Fact]
    public void The_words_name_the_headset()
    {
        var mic = new SoundPlace("m", "Microphone (Some Headset)", "Some Headset", "USB", 4, false);
        var own = new SoundPlace("a", "Microphone Array (AMD Audio)", "AMD Audio", "ACP", 4, true);
        Assert.Equal("Some Headset, your default in Windows", CallSoundWords.Uses(Headset, mic));
        Assert.Equal("this laptop's mic and speakers", CallSoundWords.Uses(Laptop, own));
        Assert.Equal("this laptop's mic and speakers", CallSoundWords.Uses(null, null));
        Assert.Equal("Some Headset and this laptop's mic, your defaults in Windows", CallSoundWords.Uses(Headset, own));
        Assert.Equal("this laptop's speakers and the mic of Some Headset, your defaults in Windows", CallSoundWords.Uses(Laptop, mic));
        Assert.Contains("use Some Headset, your default in Windows. For", CallSoundWords.For(CallSoundStep.Ready, "", "L", uses: CallSoundWords.Uses(Headset, mic)).Text);
        Assert.StartsWith("The microphone of Some Headset is turned down to 20%", CallSoundWords.MicNote(0.2f, false, mic));
        Assert.StartsWith("This laptop's microphone is switched off", CallSoundWords.MicNote(1, true, own));
    }

    [Fact]
    public void Sound_is_cut_from_the_front_and_turned_down()
    {
        byte[] Of(params short[] s) { var b = new byte[s.Length * 2]; Buffer.BlockCopy(s, 0, b, 0, b.Length); return b; }
        var pcm = Of(1000, -1000, 200, -200, short.MaxValue, short.MinValue);
        Assert.Same(pcm, SoundCarry.Quieter(pcm, 0, 1));
        Assert.Equal(Of(200, -200, short.MaxValue, short.MinValue), SoundCarry.Quieter(pcm, 1, 1));
        Assert.Equal(Of(100, -100, 16383, -16384), SoundCarry.Quieter(pcm, 1, 0.5f));
        Assert.Equal(new byte[12], SoundCarry.Quieter(pcm, 0, 0)); // your mic is off: silence, not nothing
        Assert.Empty(SoundCarry.Quieter(pcm, 3, 1));
    }
}
