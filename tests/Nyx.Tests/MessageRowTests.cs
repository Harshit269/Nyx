using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class MessageRowTests
{
    [Fact]
    public void A_long_email_stays_one_line()
    {
        Assert.Equal("Run failed: main Status Job", MessageRow.OneLine("Run failed: main\r\nStatus\n\n  Job\n"));
        Assert.True(MessageRow.OneLine(new string('x', 5000)).Length <= 400);
        Assert.DoesNotContain('\n', new MessageRow { Last = "a\nb" }.Last);
    }
}
