using System.Runtime.InteropServices;
using System.Net.Sockets;
using System.Security.Cryptography;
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

    /// <summary>Over Bluetooth the same failures come as Windows codes, with their long text twice.</summary>
    [Theory]
    [InlineData(0x8007274C, "no answer in time")]
    [InlineData(0x80072746, "the connection was cut")]
    public void Bluetooth_says_it_like_the_rest(uint code, string plain)
        => Assert.Equal(plain, ErrorText.Plain(new COMException("A long text.\r\n\r\nA long text.\r\n", unchecked((int)code))));

    [Theory]
    [InlineData(0x80070070, "the disk is full")]
    [InlineData(0x80070020, "another program is using the file")]
    [InlineData(0x80131620, "the connection broke")] // what a network stream gives
    public void A_problem_with_a_file_isnt_called_a_broken_connection(uint code, string plain)
        => Assert.Equal(plain, ErrorText.Plain(new IOException("A long text : 'C:\\a\\b.zip'", unchecked((int)code))));

    [Fact]
    public void A_file_that_is_gone_comes_without_its_whole_path()
    {
        var plain = ErrorText.Plain(Assert.Throws<FileNotFoundException>(() => File.OpenRead(Path.Combine(Path.GetTempPath(), "nyx-no-such-file"))));
        Assert.DoesNotContain("nyx-no-such-file", plain);
        Assert.NotEqual("the connection broke", plain);
        Assert.Equal("the connection broke", ErrorText.Plain(new EndOfStreamException())); // (it has one of Windows' numbers too)
    }

    /// <summary>The camera, the microphone and the phone's sound have a key of their own: pairing again wouldn't help.</summary>
    [Fact]
    public void A_damaged_stream_doesnt_send_people_to_pair_again()
    {
        using var gcm = new AesGcm(new byte[32], 16);
        var packet = new byte[40];
        packet[11] = 1; // the first one
        long last = 0;
        Assert.DoesNotContain("pair", ErrorText.Plain(Assert.ThrowsAny<CryptographicException>(() => PhoneCamera.Open(gcm, packet, ref last))));
    }

    [Fact]
    public void A_program_that_wont_start_comes_without_its_whole_path()
    {
        var ex = Assert.Throws<System.ComponentModel.Win32Exception>(() => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("nyx-no-such-program") { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() }));
        Assert.Contains("nyx-no-such-program", ex.Message);
        Assert.DoesNotContain("nyx-no-such-program", ErrorText.Plain(ex));
        Assert.NotEmpty(ErrorText.Plain(ex));
    }

    /// <summary>It can be Bluetooth that said no, not only a folder.</summary>
    [Fact]
    public void Access_denied_doesnt_name_a_folder()
        => Assert.DoesNotContain("folder", ErrorText.Plain(new UnauthorizedAccessException("Access is denied.")));

    [Fact]
    public void Nothing_is_said_twice()
        => Assert.Equal("Element not found.", ErrorText.Plain(new COMException("Element not found.\r\n\r\nElement not found.\r\n", unchecked((int)0x80070490))));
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
