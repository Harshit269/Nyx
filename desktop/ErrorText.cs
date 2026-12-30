using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace PhoneBridge;

/// <summary>
/// Turns an exception into a few plain words for the screen. The full text still goes to the log;
/// people shouldn't have to read "A connection attempt failed because the connected party did not
/// properly respond after a period of time" to learn that the phone didn't answer.
/// </summary>
public static class ErrorText
{
    public static string Plain(Exception ex)
    {
        if (ex is AggregateException { InnerException: { } only }) ex = only;
        var sock = ex as SocketException ?? ex.InnerException as SocketException;
        if (sock != null)
            return sock.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => "nothing answered: is Nyx open on the phone?",
                SocketError.TimedOut => "no answer in time",
                SocketError.HostUnreachable or SocketError.NetworkUnreachable or SocketError.HostNotFound => "that address can't be reached from this network",
                SocketError.ConnectionReset or SocketError.ConnectionAborted => "the connection was cut",
                SocketError.AccessDenied => "Windows or a firewall blocked it",
                _ => "network problem (" + sock.SocketErrorCode + ")",
            };
        return ex switch
        {
            TimeoutException t when t.Message.StartsWith("The download stalled") => t.Message,
            TimeoutException or OperationCanceledException => "it took too long",
            HttpRequestException => "couldn't reach the internet",
            CryptographicException or System.Security.SecurityException => "the pairing check failed; pair the phone again",
            UnauthorizedAccessException => "Windows didn't allow access to that folder",
            InvalidDataException or NotPairedException => ex.Message, // ours, already written for people
            System.Text.Json.JsonException => "the phone's answer didn't make sense (is Nyx up to date on both?)",
            IOException => "the connection broke",
            _ => ex.Message,
        };
    }
}
