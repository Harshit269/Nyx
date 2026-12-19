using System.Net.Sockets;

namespace PhoneBridge;

/// <summary>
/// The phone's screen, sound, camera and microphone each come through a connection of their own.
/// When one can't be made, this says so in words; before, the page just went on saying "Starting".
/// </summary>
public static class StreamDoor
{
    public sealed class Closed(string message) : Exception(message);

    public const string Blocked =
        "The laptop couldn't reach the phone for this. Check both are on the same Wi-Fi: guest networks, VPNs and " +
        "some routers keep devices apart.";

    public static async Task ConnectAsync(TcpClient tcp, string phoneIp, int port, CancellationToken stop, int seconds = 8)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(stop);
        t.CancelAfter(TimeSpan.FromSeconds(seconds));
        try { await tcp.ConnectAsync(phoneIp, port, t.Token); }
        catch (Exception ex) when (!stop.IsCancellationRequested && ex is OperationCanceledException or SocketException)
        {
            if (stop.IsCancellationRequested) throw new OperationCanceledException(stop);
            Diag.Log($"stream: port {port} not reached ({ex.GetType().Name})");
            throw new Closed(Blocked);
        }
    }
}
