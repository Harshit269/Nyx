using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>Whose sound plays on the phone, and whose on the laptop.</summary>
public class SoundSplitTests
{
    [Theory]
    [InlineData("audiodg", true)] // a headset's surround sound: everything on the laptop comes out of it
    [InlineData("voicemeeter8x64", true)]
    [InlineData("fxsound", true)]
    [InlineData("vivaldi", false)]
    [InlineData("discord", false)]
    public void What_the_others_sound_passes_through_is_left_alone(string app, bool alone) => Assert.Equal(alone, SoundSplit.CarriesOthers(app));

    [Theory]
    // with the window
    [InlineData(SoundWay.Window, null, false, true, true)]
    [InlineData(SoundWay.Window, null, false, false, false)]
    // a call stays with the mic, wherever its window is
    [InlineData(SoundWay.Window, null, true, true, false)]
    [InlineData(SoundWay.Phone, null, true, false, false)]
    // all of it
    [InlineData(SoundWay.Phone, null, false, false, true)]
    [InlineData(SoundWay.Laptop, null, false, true, false)]
    // what you chose for one program comes first: the video there, its sound here, and the other way round
    [InlineData(SoundWay.Window, false, false, true, false)]
    [InlineData(SoundWay.Phone, false, false, false, false)]
    [InlineData(SoundWay.Laptop, true, false, false, true)]
    [InlineData(SoundWay.Window, true, false, false, true)]
    internal void Each_program_goes_its_way(SoundWay way, bool? set, bool talking, bool windowThere, bool phone) =>
        Assert.Equal(phone, SoundSplit.ToPhone(way, set, talking, windowThere));

    [Fact]
    public void A_browser_goes_with_the_window_that_plays()
    {
        var both = new[] { ("(3) Some video - YouTube - Vivaldi", true), ("Mail - Vivaldi", false) };
        Assert.True(SoundSplit.OnPhone(both, "Some video"));
        Assert.False(SoundSplit.OnPhone(both, "Mail"));
        Assert.True(SoundSplit.OnPhone(both, "")); // nobody says what plays: something was brought there on purpose
        Assert.True(SoundSplit.OnPhone(both, "Something else"));
        Assert.False(SoundSplit.OnPhone([("Some video", false)], "Some video"));
        Assert.True(SoundSplit.OnPhone([("Whatever", true)], "Some video"));
        Assert.False(SoundSplit.OnPhone([], "Some video"));
    }

    [Fact]
    public void A_long_title_cut_off_in_the_window_is_still_found()
    {
        string title = new string('x', 60) + " the end";
        Assert.False(SoundSplit.OnPhone([(title[..50] + "…", false), ("Other", true)], title));
    }

    [Theory]
    [InlineData(SoundWay.Window)]
    [InlineData(SoundWay.Phone)]
    [InlineData(SoundWay.Laptop)]
    internal void The_way_is_kept_by_its_name(SoundWay way) => Assert.Equal(way, SoundSplit.Way(SoundSplit.Name(way)));

    [Fact]
    public void An_unknown_way_is_none() => Assert.Null(SoundSplit.Way("both"));

    // ------------------------------------------------------------ calls

    static void Look(CallGuess g, float shown, float heard, int ms) { for (int t = 0; t < ms; t += 50) g.Look(shown, heard, 50); }

    [Fact]
    public void Loud_in_the_mixer_but_nothing_picked_up_is_a_call()
    {
        var g = new CallGuess();
        Look(g, 0.3f, 0, 200);
        Assert.False(g.Is); // (what's picked up may only come a moment later)
        Look(g, 0.3f, 0, 100);
        Assert.True(g.Is);
    }

    [Fact]
    public void Talk_with_pauses_is_noticed_too()
    {
        var g = new CallGuess();
        for (int i = 0; i < 4; i++) { Look(g, 0.2f, 0, 100); Look(g, 0, 0, 300); }
        Assert.True(g.Is);
    }

    [Fact]
    public void Music_is_no_call()
    {
        var g = new CallGuess();
        Look(g, 0.3f, 0, 100);
        Look(g, 0.3f, 0.28f, 5000);
        Look(g, 0, 0, 5000);
        Assert.False(g.Is);
    }

    [Fact]
    public void A_ping_in_the_middle_of_a_call_doesnt_end_it()
    {
        var g = new CallGuess();
        Look(g, 0.3f, 0, 500);
        Look(g, 0.3f, 0.3f, 1000);
        Assert.True(g.Is);
        Look(g, 0, 0, 5000); // nobody says anything for a while
        Assert.True(g.Is);
    }

    [Fact]
    public void After_the_call_its_a_program_like_any_other()
    {
        var g = new CallGuess();
        Look(g, 0.3f, 0, 500);
        Look(g, 0, 0, 10_000);
        Assert.False(g.Is);
        Look(g, 0.3f, 0, 500);
        Look(g, 0.3f, 0.3f, 3000);
        Assert.False(g.Is);
    }

    static void Look(CallGuess g, float shown, float heard, int ms, float output, float others = 0) { for (int t = 0; t < ms; t += 50) g.Look(shown, heard, 50, output, others); }

    static CallGuess Unheard()
    {
        var g = new CallGuess();
        Look(g, 0.8f, 0, 300);
        Assert.True(g.Is);
        Assert.False(g.Kept || g.Silent); // (why isn't known yet)
        return g;
    }

    [Fact]
    public void Turned_down_to_nothing_in_the_program_itself_is_no_call()
    {
        var g = Unheard();
        Look(g, 0.8f, 0, 300, output: 0);
        Assert.True(g.Is && g.Silent && !g.Kept);
        Look(g, 0.8f, 0, 5000, output: 0.5f, others: 0.6f); // somebody else plays: that says nothing about this one
        Assert.True(g.Silent && !g.Kept);
        Look(g, 0.8f, 0.4f, 150); // turned up again: it goes where it should at once
        Assert.False(g.Is || g.Silent || g.Kept);
    }

    [Fact]
    public void What_the_output_has_but_we_cant_pick_up_is_kept()
    {
        var g = Unheard();
        Look(g, 0.8f, 0, 1000, output: 0.8f, others: 0.1f);
        Assert.True(g.Is && g.Kept && !g.Silent);
        for (int i = 0; i < 10; i++) // the meters aren't read at the same moment
        {
            Look(g, 0.8f, 0, 50, output: 0);
            Assert.True(g.Kept && !g.Silent);
            Look(g, 0.8f, 0, 50, output: 0.8f);
        }
        Look(g, 0.8f, 0.4f, 1000); // a ping
        Assert.True(g.Is);
    }

    [Fact]
    public void An_output_that_is_only_dying_away_proves_nothing()
    {
        var g = Unheard();
        float output = 0.8f;
        for (; output >= 0.0005f; output *= 0.963f) // as measured: half of it every 0.9 s
        {
            g.Look(0.8f, 0, 50, output);
            Assert.False(g.Kept || g.Silent);
        }
        Look(g, 0.8f, 0, 300, output);
        Assert.True(g.Silent);
    }

    [Fact]
    public void Behind_others_its_not_said_why()
    {
        var g = Unheard();
        Look(g, 0.8f, 0, 5000, output: 0.5f, others: 0.5f);
        Assert.True(g.Is);
        Assert.False(g.Kept || g.Silent);
    }

    [Fact]
    public void Turned_down_low_is_soft_not_missing()
    {
        var g = new CallGuess();
        Look(g, 0.5f, 0.01f, 5000, output: 0.01f);
        Assert.False(g.Is);
    }

    // ------------------------------------------------------------ put together

    static float[] Tone(float level, int frames = 1) => Enumerable.Repeat(level, SoundMix.Frame * frames).ToArray();
    static short First(byte[] pcm) => BitConverter.ToInt16(pcm, 0);

    [Fact]
    public void Two_programs_are_heard_together()
    {
        var mix = new SoundMix();
        SoundMix.Part a = new(), b = new();
        a.Add(Tone(0.25f), 1, 0);
        b.Add(Tone(0.00001f), 10_000, 0); // turned down here, as loud as it was on the phone
        var pcm = new byte[SoundMix.Frame * 2];
        Assert.True(mix.Next([a, b], 0, pcm, out bool silent));
        Assert.False(silent);
        Assert.InRange(First(pcm), 0.349 * 32767, 0.351 * 32767);
        Assert.False(mix.Next([a, b], 0, pcm, out _));
    }

    [Fact]
    public void Too_loud_together_is_cut_off_not_turned_over()
    {
        var mix = new SoundMix();
        SoundMix.Part a = new(), b = new();
        a.Add(Tone(0.9f), 1, 0);
        b.Add(Tone(0.9f), 1, 0);
        var pcm = new byte[SoundMix.Frame * 2];
        mix.Next([a, b], 0, pcm, out _);
        Assert.Equal(32767, First(pcm));
    }

    [Fact]
    public void One_that_is_a_moment_behind_is_waited_for_but_one_that_stopped_isnt()
    {
        var mix = new SoundMix();
        SoundMix.Part a = new(), b = new();
        var pcm = new byte[SoundMix.Frame * 2];
        b.Add(Tone(0.1f)[..200], 1, 0);
        a.Add(Tone(0.1f), 1, 10);
        Assert.False(mix.Next([a, b], 10, pcm, out _));
        Assert.True(mix.Next([a, b], 100, pcm, out _)); // nothing came from it for a while
        Assert.InRange(First(pcm), 0.199 * 32767, 0.201 * 32767); // its rest goes along
    }

    [Fact]
    public void Held_up_it_catches_up()
    {
        var part = new SoundMix.Part();
        part.Add(Tone(0.1f, 50), 1, 0); // a second at once
        var mix = new SoundMix();
        var pcm = new byte[SoundMix.Frame * 2];
        int n = 0;
        while (mix.Next([part], 0, pcm, out _)) n++;
        Assert.Equal(3, n);
    }

    [Fact]
    public void Nothing_playing_is_silent()
    {
        var part = new SoundMix.Part();
        part.Add(Tone(0), 1, 0);
        Assert.True(new SoundMix().Next([part], 0, new byte[SoundMix.Frame * 2], out bool silent));
        Assert.True(silent);
    }
}

/// <summary>What Windows remembers of a program that was closed while Nyx had it turned down.</summary>
public class LeftDownTests
{
    static byte[] Saved(params float[] channels) => [.. Enumerable.Range(0, 24).Select(i => (byte)i), .. channels.SelectMany(BitConverter.GetBytes)];

    [Fact]
    public void What_Nyx_turned_down_gets_its_own_volume_back_and_nothing_else_changes() =>
        Assert.Equal(Saved(1f, 0.5f), LaptopSound.Mended(Saved(0.0001f, 0.00005f), [1f, 0.5f]));

    [Fact]
    public void What_is_as_it_should_be_or_somebody_else_set_stays()
    {
        Assert.Null(LaptopSound.Mended(Saved(1f, 1f), [1f, 1f]));
        Assert.Null(LaptopSound.Mended(Saved(0.2f, 0.2f), [1f, 1f]));
        Assert.Null(LaptopSound.Mended(Saved(0f, 0f), [1f, 1f]));
        Assert.Null(LaptopSound.Mended(Saved(0.0001f, 1f), [1f, 1f]));
    }

    [Fact]
    public void Another_shape_isnt_touched()
    {
        Assert.Null(LaptopSound.Mended(Saved(0.0001f), [1f, 1f]));
        Assert.Null(LaptopSound.Mended([], [1f, 1f]));
        Assert.Null(LaptopSound.Mended(Saved(), []));
        Assert.Null(LaptopSound.Mended([1, 2, 3], [1f]));
    }
}
