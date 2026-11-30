using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class MirrorVolumeTests
{
    [Fact] public void MutedPhoneIsSpotted() => Assert.True(Mirror.MediaVolumeIsZero("[V] volume is 0 in range [0..16]"));
    [Fact] public void LoudPhoneIsFine() => Assert.False(Mirror.MediaVolumeIsZero("[V] volume is 10 in range [0..16]"));
    [Fact] public void UnknownOutputIsFine() => Assert.False(Mirror.MediaVolumeIsZero("error: no devices"));
}
