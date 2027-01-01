using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class SoundWishTests
{
    static readonly DateTime T = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    static SoundWish Asked(bool here) { var w = new SoundWish(); w.Ask(here, T); return w; }

    [Fact] public void Nothing_asked_nothing_moves()
    {
        var w = new SoundWish();
        Assert.False(w.Open);
        Assert.Null(w.Next(true, false, T));
    }

    [Fact] public void Moves_a_call_to_where_you_asked()
    {
        Assert.True(Asked(true).Next(true, false, T));
        Assert.False(Asked(false).Next(true, true, T));
    }

    /// <summary>A ringing phone already sounds on the laptop. That was taken for the call itself, and nothing brought its sound back.</summary>
    [Fact] public void The_ring_sounding_here_isnt_the_call()
    {
        var w = Asked(true);
        for (int i = 0; i < 20; i++) Assert.Null(w.Next(false, true, T.AddSeconds(i)));
        Assert.True(w.Open);
        Assert.True(w.Next(true, false, T.AddSeconds(21))); // answered, and the sound went to the phone
    }

    [Fact] public void Sound_that_leaves_right_after_answering_is_brought_back()
    {
        var w = Asked(true);
        Assert.Null(w.Next(true, true, T));
        Assert.Null(w.Next(true, true, T));
        Assert.True(w.Next(true, false, T));
    }

    [Fact] public void Once_it_stayed_moving_it_on_the_phone_is_up_to_you()
    {
        var w = Asked(true);
        for (int i = 0; i < 5; i++) Assert.Null(w.Next(true, true, T));
        Assert.False(w.Open);
        Assert.Null(w.Next(true, false, T));
    }

    [Fact] public void A_later_call_isnt_touched()
    {
        // dialled from here, but the call never came; ten minutes later you call someone on the phone
        var w = Asked(true);
        Assert.Null(w.Next(true, false, T.AddMinutes(10)));
        Assert.False(w.Open);
    }

    [Fact] public void A_long_ring_before_you_answer_the_wish_still_counts_from_when_you_asked()
    {
        var w = Asked(true);
        Assert.True(w.Next(true, false, T.AddSeconds(50)));
        Assert.True(w.Next(true, false, T.AddSeconds(70))); // its call has begun: no hurry any more
    }

    [Fact] public void Changing_your_mind_counts()
    {
        var w = Asked(true);
        w.Next(true, true, T);
        w.Ask(false, T);
        Assert.False(w.Next(true, true, T));
    }

    [Fact] public void Gives_up_when_windows_wont()
    {
        var w = Asked(true);
        for (int i = 0; i < 12; i++) Assert.True(w.Next(true, false, T));
        Assert.Null(w.Next(true, false, T));
        Assert.False(w.Open);
    }
}
