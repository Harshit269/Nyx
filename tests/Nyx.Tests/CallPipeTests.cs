using System.IO.Pipes;
using System.Text.Json.Nodes;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>The pipe between the two Nyxes, made the way CallSound and CallSoundHost make it.</summary>
public class CallPipeTests
{
    internal static async Task<(NamedPipeServerStream Main, NamedPipeClientStream Helper)> PairAsync()
    {
        string name = "NyxTest-" + Guid.NewGuid().ToString("N");
        var main = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var helper = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(main.WaitForConnectionAsync(), helper.ConnectAsync(5000));
        return (main, helper);
    }

    static JsonObject Line(int i) => new() { ["n"] = i };

    /// <summary>Reads until <paramref name="count"/> lines came.</summary>
    static Task<List<int>> ReadAsync(CallPipe from, int count)
    {
        var got = new List<int>();
        var all = new TaskCompletionSource<List<int>>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = from.ReadAsync(o => { got.Add((int)o["n"]!); if (got.Count == count) all.TrySetResult(got); });
        return all.Task;
    }

    /// <summary>
    /// Answering a call froze Nyx: both ends wrote at the same moment, and each waited for the other
    /// to read first. Here neither end reads until both have said everything.
    /// </summary>
    [Fact] public async Task Both_ends_can_talk_at_once()
    {
        var (a, b) = await PairAsync();
        using var pa = a; using var pb = b;
        using var main = new CallPipe(a); using var helper = new CallPipe(b);
        var both = Task.WhenAll(
            Task.Run(() => { for (int i = 0; i < 100; i++) main.Send(Line(i)); }),
            Task.Run(() => { for (int i = 0; i < 100; i++) helper.Send(Line(i)); }));
        await both.WaitAsync(TimeSpan.FromSeconds(5));

        var heard = await Task.WhenAll(ReadAsync(helper, 100), ReadAsync(main, 100)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.All(heard, l => Assert.Equal(Enumerable.Range(0, 100), l)); // every line, in order
    }

    [Fact] public async Task Sending_after_the_other_end_is_gone_does_nothing()
    {
        var (a, b) = await PairAsync();
        using var pa = a;
        using var main = new CallPipe(a);
        var reading = main.ReadAsync(_ => { });
        b.Dispose();
        await reading.WaitAsync(TimeSpan.FromSeconds(5)); // it notices, and ends quietly
        for (int i = 0; i < 20; i++) main.Send(Line(i));
    }
}
