using System.Collections.Concurrent;
using System.IO;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

[Collection("shots")]
public class ShotWatchTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("nyxwatch").FullName;
    readonly ConcurrentQueue<string> _taken = new();
    readonly ShotWatch _watch;

    public ShotWatchTests()
    {
        LaptopShots.FolderForTests = _dir;
        _watch = new ShotWatch(f => _taken.Enqueue(f.Name), 800);
    }

    public void Dispose() { _watch.Dispose(); LaptopShots.FolderForTests = null; Directory.Delete(_dir, true); }

    [Fact]
    public async Task New_pictures_are_said_once_and_nothing_else()
    {
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(_dir, "a.png"), "x");
        var tmp = Path.Combine(_dir, "b.tmp");
        File.WriteAllText(tmp, "x");
        File.Move(tmp, Path.Combine(_dir, "b.png"));
        var old = Path.Combine(_dir, "old.png"); // synced from elsewhere
        File.WriteAllText(old, "x");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-1));
        await Task.Delay(4500);
        Assert.Equal(new[] { "a.png", "b.png" }, _taken.Order());
    }
}
