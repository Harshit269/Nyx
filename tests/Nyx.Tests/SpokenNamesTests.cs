using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>A list's rows are read out by their ToString: never the name of a class.</summary>
public class SpokenNamesTests
{
    [Fact]
    public void Rows_say_what_they_show()
    {
        Assert.Equal("Mirror", new NavItem { Title = "Mirror" }.ToString());
        Assert.Equal("Messages, 3 new", new NavItem { Title = "Messages", Count = 3 }.ToString());
        Assert.StartsWith("Mail: Hello, two lines, ", new NotifItem { App = "Mail", Title = "Hello", Text = "two\nlines", Time = DateTime.Now }.ToString());
        Assert.Equal("Sam: hi", new MessageRow { Display = "Sam", Last = "hi" }.ToString());
        Assert.StartsWith("You: hi, ", new SmsItem { Body = "hi", Time = DateTime.Now }.ToString());
        Assert.StartsWith("hi, ", new SmsItem { Body = "hi", Inbox = true, Time = DateTime.Now }.ToString());
        Assert.Equal("Sam: hi, 2 unread", new Conversation { Display = "Sam", Last = "hi", Unread = 2 }.ToString());
        Assert.Equal("My phone", new DeviceEntry("id", "My phone").ToString());
        Assert.Equal("Sam, 123", new ContactItem("Sam", "123").ToString());
    }
}
