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
