using System.Net;
using System.Net.Sockets;
using System.Text;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>What went wrong on a first install with someone else's phone.</summary>
public class ThirdPartyTests
{
    [Theory]
    [InlineData("5551234567", true)]
    [InlineData("+44 7700 900123", true)]
    [InlineData("*123#", true)]
    [InlineData("1-800-FLOWERS", true)]
    [InlineData("abc!!", false)]   // Android would ring 222
    [InlineData("abc", false)]
    [InlineData("", false)]
    [InlineData("+", false)]
    [InlineData("123<script>", false)]
    [InlineData("५५५", false)]
    public void Only_phone_numbers_are_dialled(string s, bool ok) => Assert.Equal(ok, InputCheck.IsTypedNumber(s));

    [Fact]
    public async Task A_phone_that_cant_be_reached_is_said_in_words()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int closed = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        using var tcp = new TcpClient();
        var ex = await Assert.ThrowsAsync<StreamDoor.Closed>(() => StreamDoor.ConnectAsync(tcp, "127.0.0.1", closed, default, seconds: 5));
        Assert.Equal(StreamDoor.Blocked, ex.Message);
    }

    [Fact]
    public async Task Pressing_stop_while_it_connects_is_not_a_problem_to_report()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        using var tcp = new TcpClient();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => StreamDoor.ConnectAsync(tcp, "127.0.0.1", 9, stop.Token));
    }

    [Fact]
    public async Task A_mirror_that_never_started_says_why()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        int closed = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop();
        using var m = new PhoneMirror();
        bool began = false; m.Began += () => began = true;
        await m.RunAsync("127.0.0.1", closed);
        Assert.False(began);
        Assert.Equal(StreamDoor.Blocked, m.Problem);
    }

    [Fact]
    public async Task A_phone_that_was_told_deny_says_so()
    {
        var l = new TcpListener(IPAddress.Loopback, 0); l.Start();
        var phone = Task.Run(async () =>
        {
            using var c = await l.AcceptTcpClientAsync();
            var s = c.GetStream();
            await s.WriteAsync(Encoding.UTF8.GetBytes("{\"t\":\"nyx_hello\",\"phone\":\"p1\",\"n\":\"AAAAAAAAAAAAAAAAAAAAAA==\"}\n"));
            await new StreamReader(s).ReadLineAsync();
            await s.WriteAsync(Encoding.UTF8.GetBytes("{\"t\":\"nyx_pair_no\",\"why\":\"denied\"}\n"));
        });
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => WifiPairing.StartAsync((IPEndPoint)l.LocalEndpoint, "p1"));
        Assert.Contains("Pair a laptop", ex.Message);
        await phone; l.Stop();
    }
}
