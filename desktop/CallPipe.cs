using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace PhoneBridge;

/// <summary>
/// One end of the pipe between the main Nyx and the one holding the hands-free role: whole lines,
/// both ways. Sending never waits. A pipe keeps whoever writes waiting until the other end reads,
/// so two ends writing at the same moment, each on the thread it also reads on, would wait for each
/// other for good (and Nyx's window with them). Lines go into a queue instead, and one loop on its
/// own thread writes them out.
/// </summary>
sealed class CallPipe : IDisposable
{
    readonly Stream _pipe;
    readonly Channel<string> _queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    /// <param name="pipe">Connected already; closing it stays the caller's job.</param>
    public CallPipe(Stream pipe)
    {
        _pipe = pipe;
        _ = Task.Run(WriteAsync);
    }

    /// <summary>Queues one line. Once the other end is gone, it's dropped.</summary>
    public void Send(JsonObject o) => _queue.Writer.TryWrite(o.ToJsonString());

    async Task WriteAsync()
    {
        try
        {
            await foreach (var line in _queue.Reader.ReadAllAsync())
                await _pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException) { }
        finally { _queue.Writer.TryComplete(); }
    }

    /// <summary>Hands over what the other end says, line by line on the caller's thread, until it's gone or says something broken.</summary>
    public async Task ReadAsync(Action<JsonObject> on)
    {
        try
        {
            using var r = new StreamReader(_pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
            while (await r.ReadLineAsync() is { } line)
                if (JsonNode.Parse(line) is JsonObject o) on(o);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or JsonException) { }
    }

    public void Dispose() => _queue.Writer.TryComplete();
}
