using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class MirrorTests
{
    const string Mdns =
        "List of discovered mdns services\n" +
        "adb-R5CT10ABCDE-AbCdEf\t_adb-tls-pairing._tcp\t192.168.50.35:41111\n" +
        "adb-R5CT10ABCDE-AbCdEf\t_adb-tls-connect._tcp\t192.168.50.35:37425\n" +
        "adb-OTHERPHONE-xyz\t_adb-tls-connect._tcp\t192.168.50.80:40000\n";

    [Fact]
    public void Wireless_debugging_port_is_found_for_this_phone_only()
    {
        Assert.Equal("192.168.50.35:37425", Mirror.FindWirelessPort(Mdns, "192.168.50.35"));
        Assert.Equal("192.168.50.80:40000", Mirror.FindWirelessPort(Mdns, "192.168.50.80"));
        Assert.Null(Mirror.FindWirelessPort(Mdns, "192.168.50.99"));     // not on the network
        Assert.Null(Mirror.FindWirelessPort("", "192.168.50.35"));
        Assert.Null(Mirror.FindWirelessPort("x\t_adb-tls-connect._tcp\t192.168.50.35:99999", "192.168.50.35")); // bad port
    }

    [Theory]
    [InlineData("List of devices attached\nR5CT10ABCDE\tdevice\n", "R5CT10ABCDE")]
    [InlineData("List of devices attached\r\nemulator-5554\tdevice\r\nR5CT10ABCDE\tdevice\r\n", "R5CT10ABCDE")]
    [InlineData("List of devices attached\n192.168.50.35:5555\tdevice\nR5CT10ABCDE\tdevice\n", "R5CT10ABCDE")]
    [InlineData("List of devices attached\n192.168.50.35:5555\tdevice\nadb-R5CT10ABCDE-AbCdEf._adb-tls-connect._tcp\tdevice\n", null)] // reached over Wi-Fi
    [InlineData("List of devices attached\nR5CT10ABCDE\tunauthorized\n", null)]
    [InlineData("List of devices attached\nbad;rm -rf\tdevice\n", null)]
    [InlineData("List of devices attached\n\n", null)]
    public void Only_a_phone_on_the_cable_counts_as_on_the_cable(string devices, string? serial) => Assert.Equal(serial, Mirror.UsbSerial(devices));

    [Fact]
    public void Sees_every_phone_on_a_cable() => Assert.Equal(new[] { "AAA111", "CCC333" },
        Mirror.UsbSerials("List of devices attached\nAAA111\tdevice\n10.0.0.5:5555\tdevice\nemulator-5554\tdevice\nBBB222\tunauthorized\r\nCCC333\tdevice\r\n"));

    [Theory]
    [InlineData("37425", "123456", true)]
    [InlineData("37425", "12345", false)]
    [InlineData("0", "123456", false)]
    [InlineData("70000", "123456", false)]
    [InlineData("37425 --x", "123456", false)]
    [InlineData("37425", "12345a", false)]
    public void Pairing_input_is_digits_only(string port, string code, bool ok) =>
        Assert.Equal(ok, Mirror.ValidPairing(port, code));

    [Theory]
    [InlineData("adb: device unauthorized.", "allowed this laptop")]
    [InlineData("INFO: Connected to 192.168.50.35:5555\nadb: error: failed to get feature set: device unauthorized.", "Connected over Wi-Fi, but")]
    [InlineData("ERROR: Could not find any ADB device", "No phone found")]
    [InlineData("adb: more than one device/emulator", "More than one")]
    [InlineData("ERROR: Multiple (2) ADB devices:\nERROR:     --> (usb)  R5CT10ABCDE   device\nERROR:     --> (usb)  X   unauthorized", "More than one")]
    [InlineData("failed to connect to '10.0.0.5:5555': Connection refused", "refused")]
    public void Known_failures_get_plain_words(string output, string expected) =>
        Assert.Contains(expected, Mirror.Explain(output));

    [Fact]
    public void Unknown_failure_shows_the_error_line()
    {
        string said = Mirror.Explain("INFO: starting\nERROR: something odd happened\n");
        Assert.Equal("ERROR: something odd happened", said);
    }

    [Fact]
    public void Missing_typed_path_is_not_trusted()
    {
        // a path that doesn't exist must never come back as "found"
        var found = Mirror.FindScrcpy(@"C:\definitely\not\here\scrcpy.exe");
        Assert.NotEqual(@"C:\definitely\not\here\scrcpy.exe", found);
    }

    [Fact]
    public async Task A_missing_program_reports_not_started()
    {
        var r = await Mirror.RunAsync(@"C:\definitely\not\here\nothing.exe", TimeSpan.FromSeconds(1));
        Assert.False(r.Started);
    }

    /// <summary>The command ends, and what it started goes on and holds its output: that mustn't take longer than the limit.</summary>
    [Fact]
    public async Task What_a_tool_leaves_running_isnt_waited_for()
    {
        var took = System.Diagnostics.Stopwatch.StartNew();
        var r = await Mirror.RunAsync(Sys.Tool("cmd.exe"), TimeSpan.FromSeconds(3), "/c", "echo hello & start /b ping -n 21 127.0.0.1");
        Assert.True(r.Started && r.Exited);
        Assert.Contains("hello", r.Output);
        Assert.InRange(took.Elapsed.TotalSeconds, 0, 12); // (the ping goes on for twenty)
    }
}
