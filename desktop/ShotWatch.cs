using System.IO;

namespace PhoneBridge;

/// <summary>Says when a new screenshot is in this laptop's Screenshots folder, once for each.</summary>
public sealed class ShotWatch : IDisposable
{
    readonly Action<FileInfo> _taken;
    readonly HashSet<string> _said = new(StringComparer.OrdinalIgnoreCase);
    readonly System.Threading.Timer _retry;
    readonly int _settleMs;
    FileSystemWatcher? _watch;
    volatile bool _over;

    public ShotWatch(Action<FileInfo> taken, int settleMs = 2000)
    {
        (_taken, _settleMs) = (taken, settleMs);
        _retry = new System.Threading.Timer(_ => Start());
        Start();
    }

    /// <summary>The folder may not be there until the first screenshot: look again now and then.</summary>
    void Start()
    {
        if (_over) return;
        try
        {
            _watch?.Dispose();
            var w = new FileSystemWatcher(LaptopShots.Folder) { NotifyFilter = NotifyFilters.FileName };
            w.Created += (_, e) => _ = Look(e.FullPath);
            w.Renamed += (_, e) => _ = Look(e.FullPath); // some tools write under another name first
            w.Error += (_, _) => _retry.Change(5000, Timeout.Infinite);
            w.EnableRaisingEvents = true;
            _watch = w;
        }
        catch { _watch = null; if (!_over) _retry.Change(60_000, Timeout.Infinite); }
    }

    async Task Look(string path)
    {
        lock (_said) { if (_said.Count > 500) _said.Clear(); if (!_said.Add(path)) return; }
        try
        {
            for (int i = 0; i < 4 && !_over; i++) // it may still be being written
            {
                await Task.Delay(_settleMs);
                var f = LaptopShots.Newest().FirstOrDefault(x => string.Equals(x.FullName, path, StringComparison.OrdinalIgnoreCase));
                if (f == null) continue;
                // a picture renamed, restored or synced from elsewhere isn't a screenshot just taken
                if (DateTime.UtcNow - f.LastWriteTimeUtc < TimeSpan.FromMinutes(1) && !_over) _taken(f);
                return;
            }
        }
        catch (Exception ex) { Diag.Log("screenshot: " + ex.Message); }
        finally { lock (_said) if (!File.Exists(path)) _said.Remove(path); }
    }

    public void Dispose() { _over = true; _watch?.Dispose(); _retry.Dispose(); }
}
