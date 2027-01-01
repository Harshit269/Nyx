using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class HandsFreeTests
{
    [Theory]
    [InlineData(@"Bluetooth#Bluetooth0a:1b:2c:11:22:33-0a:1b:2c:3d:4e:5f", "0a1b2c3d4e5f")]
    [InlineData(@"BTHENUM#{0000111f-0000-1000-8000-00805f9b34fb}_LOCALMFG&001d#7&1c3f&0&0A1B2C3D4E5F_C00000000", "0a1b2c3d4e5f")]
    // the full id Windows really hands out ends in an interface GUID, whose last part looks like an address
    [InlineData(@"\\?\BTHENUM#{0000111f-0000-1000-8000-00805f9b34fb}_VID&0001001d_PID&0000#9&7e9c5b0&0&0A1B2C3D4E5F_C00000000#{bd41df2d-addd-4fc9-a194-b9881d2a2efa}\service", "0a1b2c3d4e5f")]
    [InlineData("no address here", null)]
    public void Bluetooth_addresses_are_found_in_windows_device_ids(string id, string? mac) =>
        Assert.Equal(mac, HandsFree.MacOf(id));

    static readonly List<(string, string)> Two = new() { ("BTHENUM#a#0A1B2C3D4E5F_C0", "Pixel 9"), ("BTHENUM#b#0A1B2C112233_C0", "Old phone") };
    static readonly List<(string, string)> OnlyOld = new() { Two[1] };

    [Fact] public void Its_address_decides_first() => Assert.Equal(1, HandsFree.PickAt(Two, new[] { "Pixel 9" }, new[] { "0a1b2c112233" }, true));
    [Fact] public void Then_its_name_also_a_longer_one() => Assert.Equal(0, HandsFree.PickAt(Two, new[] { "Sam's Pixel 9" }, Array.Empty<string>(), true));
    [Fact] public void Never_guesses_between_two() => Assert.Equal(-1, HandsFree.PickAt(Two, new[] { "Galaxy" }, Array.Empty<string>(), false));

    /// <summary>The only phone Windows knows may be last year's: not this one's calls to take.</summary>
    [Fact] public void An_old_phone_isnt_taken_for_this_one()
    {
        Assert.Equal(-1, HandsFree.PickAt(OnlyOld, new[] { "Pixel 9" }, Array.Empty<string>(), sure: true));
        Assert.Equal(0, HandsFree.PickAt(OnlyOld, new[] { "A024" }, Array.Empty<string>(), sure: false)); // an older Nyx on the phone can't say
    }

    [Fact] public void Taking_the_only_one_is_a_guess_unless_something_fits()
    {
        Assert.True(HandsFree.Guessed(OnlyOld, new[] { "A024" }, Array.Empty<string>()));
        Assert.False(HandsFree.Guessed(OnlyOld, new[] { "Sam's Old phone" }, Array.Empty<string>()));
        Assert.False(HandsFree.Guessed(OnlyOld, new[] { "A024" }, new[] { "0a1b2c112233" }));
    }

    // someone's new phone, with a name of its own, and last year's of the same model still paired
    static readonly List<(string, string)> SameModel = new() { ("BTHENUM#a#0A1B2C3D4E5F_C0", "Pixel 9"), ("BTHENUM#b#0A1B2C112233_C0", "Sam's phone") };

    /// <summary>What the phone calls itself comes first in the list, and counts before what others call it.</summary>
    [Theory] [InlineData(true)] [InlineData(false)]
    public void The_first_name_counts_most(bool sure) =>
        Assert.Equal(1, HandsFree.PickAt(SameModel, new[] { "Sam's phone", "Pixel 9" }, Array.Empty<string>(), sure));

    [Fact] public void The_first_address_counts_most() =>
        Assert.Equal(1, HandsFree.PickAt(SameModel, new[] { "Pixel 9" }, new[] { "0a1b2c112233", "0a1b2c3d4e5f" }, false));

    /// <summary>Which addresses are worth telling: the one it's linked by, else those paired under its own name, else any that fit.</summary>
    [Fact] public void Addresses_come_from_the_surest_place()
    {
        var names = new[] { "Sam's phone", "Pixel 9" };
        Assert.Equal(new[] { "0a1b2c3d4e5f" }, HandsFree.MacsOf(true, names, SameModel[0].Item1, "", SameModel));
        Assert.Equal(new[] { "0a1b2c112233" }, HandsFree.MacsOf(true, names, "", SameModel[0].Item1, SameModel));
        Assert.Equal(new[] { "0a1b2c112233", "0a1b2c3d4e5f" }, HandsFree.MacsOf(false, names, "", SameModel[0].Item1, SameModel));
        Assert.Empty(HandsFree.MacsOf(true, names, "", SameModel[0].Item1, new[] { SameModel[0] })); // its own isn't in the list yet: say nothing rather than the old one's
    }
}
