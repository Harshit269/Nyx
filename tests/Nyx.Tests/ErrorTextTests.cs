using System.IO;
using System.Net.Sockets;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class ErrorTextTests
{
    [Fact]
    public void Refused_connection_says_what_to_check()
        => Assert.Contains("Nyx open on the phone", ErrorText.Plain(new SocketException((int)SocketError.ConnectionRefused)));

    [Fact]
    public void Socket_error_inside_an_IO_error_is_still_found()
        => Assert.Equal("no answer in time", ErrorText.Plain(new IOException("x", new SocketException((int)SocketError.TimedOut))));

    [Fact]
    public void Our_own_messages_pass_through()
        => Assert.Equal("Answer it there.", ErrorText.Plain(new InvalidDataException("Answer it there.")));

    [Fact]
    public void A_stalled_download_keeps_its_explanation()
        => Assert.StartsWith("The download stalled", ErrorText.Plain(new TimeoutException("The download stalled: nothing arrived for 60 seconds.")));
}

public class IdleTimeoutStreamTests
{
    sealed class NeverStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Delay(Timeout.Infinite, ct);
            return 0;
        }
    }

    [Fact]
    public async Task A_stream_that_stops_sending_gives_up()
    {
        using var s = new IdleTimeoutStream(new NeverStream(), TimeSpan.FromMilliseconds(200));
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => s.ReadAsync(new byte[16]).AsTask());
        Assert.StartsWith("The download stalled", ex.Message);
    }

    [Fact]
    public async Task A_stream_that_keeps_sending_is_read_normally()
    {
        using var s = new IdleTimeoutStream(new MemoryStream(new byte[] { 1, 2, 3 }), TimeSpan.FromSeconds(5));
        var buf = new byte[8];
        Assert.Equal(3, await s.ReadAsync(buf));
        Assert.Equal(0, await s.ReadAsync(buf));
    }

    [Fact]
    public async Task Cancelling_on_purpose_is_not_called_a_stall()
    {
        using var s = new IdleTimeoutStream(new NeverStream(), TimeSpan.FromSeconds(30));
        using var cts = new CancellationTokenSource(100);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.ReadAsync(new byte[16], cts.Token).AsTask());
    }
}

public class SecretsStayOutOfTextTests
{
    [Fact]
    public void A_paired_phone_never_prints_its_secret()
    {
        var p = new PairedPhone("id1", "My phone", "c2VjcmV0LXNlY3JldC1zZWNyZXQ=");
        Assert.DoesNotContain("c2VjcmV0", p.ToString());
        Assert.DoesNotContain("c2VjcmV0", new MainWindow.PairedRow(p, "My phone", "linked now").ToString());
    }
}

public class DialerTests
{
    [Theory]
    [InlineData('0', true)] [InlineData('9', true)] [InlineData('*', true)] [InlineData('#', true)] [InlineData('+', true)]
    [InlineData('a', false)] [InlineData(' ', false)] [InlineData('-', false)] [InlineData('٣', false)]
    public void Only_pad_keys_dial(char c, bool dials) => Assert.Equal(dials, PhoneBridge.Dialer.IsDialChar(c));
}

public class DialerKeyTests
{
    [Fact]
    public void Wpf_still_says_which_keys_are_extended() =>
        Assert.NotNull(typeof(System.Windows.Input.KeyEventArgs).GetProperty("IsExtendedKey",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));

    [Fact]
    public void Number_pad_keys_without_num_lock_are_digits()
    {
        Assert.Equal('1', PhoneBridge.Dialer.NumPadWithoutNumLock(System.Windows.Input.Key.End));
        Assert.Equal('5', PhoneBridge.Dialer.NumPadWithoutNumLock(System.Windows.Input.Key.Clear));
        Assert.Null(PhoneBridge.Dialer.NumPadWithoutNumLock(System.Windows.Input.Key.A));
    }
}

public class StreamingTests
{
    [Theory]
    [InlineData("obs64", true)] [InlineData("OBS64", true)] [InlineData("Streamlabs OBS", true)] [InlineData("CptHost", true)]
    [InlineData("chrome", false)] [InlineData("Discord", false)] [InlineData("explorer", false)]
    public void Knows_streaming_apps(string name, bool streams) => Assert.Equal(streams, PhoneBridge.Streaming.IsStreamingApp(name));
}
