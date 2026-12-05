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

public class NotifBodyTests
{
    [Xunit.Fact]
    public void A_card_shows_the_newest_and_everything_once_opened()
    {
        var n = new PhoneBridge.NotifItem { Text = "xd", Full = "did u finish\nno\nxd" };
        Xunit.Assert.Equal("xd", n.Body);
        n.Expanded = true;
        Xunit.Assert.Equal("did u finish\nno\nxd", n.Body);
        Xunit.Assert.Equal("xd", PhoneBridge.MessageRow.From(n).Last); // pop-ups and the Overview: the new one
        var plain = new PhoneBridge.NotifItem { Text = "hello", Expanded = true };
        Xunit.Assert.Equal("hello", plain.Body);
    }
}
