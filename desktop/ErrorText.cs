using System.ComponentModel;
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
        var sock = ex as SocketException ?? ex.InnerException as SocketException ?? Unwrapped(ex);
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
            AuthenticationTagMismatchException => "what arrived was damaged", // (a stream's: it has a key of its own)
            CryptographicException or System.Security.SecurityException => "the pairing check failed; pair the phone again",
            UnauthorizedAccessException => "Windows didn't allow access",
            InvalidDataException or NotPairedException => ex.Message, // ours, already written for people
            System.Text.Json.JsonException => "the phone's answer didn't make sense (is Nyx up to date on both?)",
            IOException when (uint)ex.HResult is 0x80070070 or 0x80070027 => "the disk is full",
            IOException when (uint)ex.HResult is 0x80070020 or 0x80070021 => "another program is using the file",
            // (a problem with a file comes with one of Windows' numbers, one with a connection without)
            IOException and not EndOfStreamException when (uint)ex.HResult >> 16 == 0x8007 => Windows(ex.HResult & 0xFFFF),
            IOException => "the connection broke",
            Win32Exception { NativeErrorCode: > 0 } w => Windows(w.NativeErrorCode),
            // (Windows' own errors come with their text twice)
            _ => string.Join("\n", ex.Message.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()),
        };
    }

    /// <summary>What Windows says for one of its numbers, without the whole paths .NET puts round it.</summary>
    static string Windows(int code) => new Win32Exception(code).Message.TrimEnd('.', ' ');

    /// <summary>Over Bluetooth the same network errors arrive as Windows codes: the last part is the number a socket would give.</summary>
    static SocketException? Unwrapped(Exception ex) =>
        (uint)ex.HResult >> 16 == 0x8007 && (ex.HResult & 0xFFFF) is >= 10000 and < 12000 ? new SocketException(ex.HResult & 0xFFFF) : null;
}
