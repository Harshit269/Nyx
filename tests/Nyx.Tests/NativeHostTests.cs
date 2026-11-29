using System.IO;
using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class NativeHostTests
{
    [Fact]
    public void WebLinkIsPassedOn()
    {
        string? sent = null;
        var r = NativeHost.Handle(new JsonObject { ["t"] = "open_url", ["url"] = "https://example.com/a" }, u => { sent = u; return null; });
        Assert.True(r["ok"]!.GetValue<bool>());
        Assert.Equal("https://example.com/a", sent);
    }

    [Theory]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("javascript:alert(1)")]
    [InlineData("chrome://settings")]
    public void OtherAddressesAreRefused(string url)
    {
        bool called = false;
        var r = NativeHost.Handle(new JsonObject { ["t"] = "open_url", ["url"] = url }, _ => { called = true; return null; });
        Assert.False(r["ok"]!.GetValue<bool>());
        Assert.False(called);
    }

    [Fact]
    public void UnknownMessageIsRefused() =>
        Assert.False(NativeHost.Handle(new JsonObject { ["t"] = "run", ["cmd"] = "x" }, _ => null)["ok"]!.GetValue<bool>());

    [Fact]
    public void ProblemIsReported()
    {
        var r = NativeHost.Handle(new JsonObject { ["t"] = "open_url", ["url"] = "https://example.com" }, _ => "Nyx isn't running.");
        Assert.False(r["ok"]!.GetValue<bool>());
        Assert.Equal("Nyx isn't running.", r["msg"]!.ToString());
    }

    [Fact]
    public void MessagesRoundTrip()
    {
        var ms = new MemoryStream();
        NativeHost.Write(ms, new JsonObject { ["t"] = "open_url", ["url"] = "https://example.com" });
        ms.Position = 0;
        Assert.Equal("https://example.com", NativeHost.Read(ms)?["url"]?.ToString());
    }

    [Fact]
    public void OversizedMessageIsDropped()
    {
        var ms = new MemoryStream(BitConverter.GetBytes(10_000_000));
        Assert.Null(NativeHost.Read(ms));
    }
}
