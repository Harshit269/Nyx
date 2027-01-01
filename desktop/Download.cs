using System.IO;
using System.Security.Cryptography;

namespace PhoneBridge;

/// <summary>For downloads whose size and SHA-256 are known beforehand: nothing else is ever used.</summary>
static class Download
{
    /// <summary>
    /// Copies it, and throws, in words for people, unless it's exactly that long and has exactly that
    /// SHA-256 (then the caller deletes what was written). <paramref name="wrong"/> is said about another file.
    /// </summary>
    internal static async Task CopyCheckedAsync(Stream from, Stream to, long size, string sha256, string wrong, IProgress<double>? progress, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[128 * 1024];
        long got = 0;
        int n;
        while ((n = await from.ReadAsync(buf, ct)) > 0)
        {
            got += n;
            if (got > size) throw new InvalidDataException("The download was bigger than it should be, so Nyx threw it away.");
            sha.AppendData(buf, 0, n);
            await to.WriteAsync(buf.AsMemory(0, n), ct);
            progress?.Report((double)got / size);
        }
        if (got != size) throw new InvalidDataException("The download stopped early. Try again.");
        if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(wrong);
    }
}
