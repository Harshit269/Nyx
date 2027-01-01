using System.IO;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>Files waiting to go to the phone. (Never HandOver or Listen here: a Nyx running on this laptop would answer.)</summary>
public class SendQueueTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "nyx-queue-" + Guid.NewGuid().ToString("N")[..8]);

    public SendQueueTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        while (SendQueue.Take().Count > 0) { }
        try { Directory.Delete(_dir, true); } catch { }
    }

    List<string> Files(int count)
    {
        var all = Enumerable.Range(0, count).Select(i => Path.Combine(_dir, i + ".txt")).ToList();
        foreach (var f in all) File.WriteAllText(f, "x");
        return all;
    }

    [Fact]
    public void Everything_added_is_sent_batch_by_batch()
    {
        var files = Files(450);
        SendQueue.Add(files.Take(150));
        SendQueue.Add(files.Skip(150)); // dropped while the first ones wait
        Assert.Equal(files.Take(200), SendQueue.Take());
        Assert.Equal(files.Skip(200).Take(200), SendQueue.Take());
        Assert.Equal(files.Skip(400), SendQueue.Take());
        Assert.Empty(SendQueue.Take());
    }

    [Fact]
    public void A_file_waits_once_and_not_after_it_is_gone()
    {
        var files = Files(3);
        SendQueue.Add(files);
        SendQueue.Add(new[] { files[1].ToUpperInvariant(), files[2] });
        File.Delete(files[0]);
        Assert.Equal(files.Skip(1), SendQueue.Take());
    }

    [Theory]
    [InlineData('a')]
    [InlineData('\u20AC')] // three bytes each in UTF-8
    public void The_longest_text_that_may_be_shared_gets_through(char letter)
    {
        var text = new string(letter, ClipSync.MaxChars);
        var files = new List<string>();
        SendQueue.AddLine(SendQueue.TextLine(text), files);
        Assert.Equal((false, text), Assert.Single(SendQueue.TakeNotes()));
        Assert.Empty(files);
    }
}
