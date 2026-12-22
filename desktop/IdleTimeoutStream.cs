using System.IO;

namespace PhoneBridge;

/// <summary>
/// A download stream that gives up when nothing arrives for a while. HttpClient's own timeout
/// stops counting once the headers are in, so a connection that stalls mid-file (Wi-Fi drops,
/// a captive portal) would otherwise leave "Downloading… 43%" on screen for good.
/// </summary>
public sealed class IdleTimeoutStream : Stream
{
    readonly Stream _inner;
    readonly TimeSpan _idle;

    public IdleTimeoutStream(Stream inner, TimeSpan idle) { _inner = inner; _idle = idle; }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        using var t = CancellationTokenSource.CreateLinkedTokenSource(ct);
        t.CancelAfter(_idle);
        try { return await _inner.ReadAsync(buffer, t.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("The download stalled: nothing arrived for " + (int)_idle.TotalSeconds + " seconds. Check the internet connection and try again.");
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) _inner.Dispose(); base.Dispose(disposing); }
    public override async ValueTask DisposeAsync() { await _inner.DisposeAsync(); await base.DisposeAsync(); }
}
