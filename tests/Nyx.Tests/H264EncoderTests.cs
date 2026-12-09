using System.Runtime.InteropServices;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class H264EncoderTests
{
    /// <summary>A screen-like picture: a white page, dark text-like bars, a red block that moves.</summary>
    static byte[] Picture(int w, int h, int t)
    {
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int o = (y * w + x) * 4;
                byte v = (byte)((y / 6) % 4 == 0 && x % 40 < 30 ? 30 : 245);
                px[o] = px[o + 1] = px[o + 2] = v; px[o + 3] = 255;
                if (x >= 40 + t * 8 && x < 120 + t * 8 && y >= 60 && y < 140) { px[o] = 30; px[o + 1] = 30; px[o + 2] = 220; }
            }
        return px;
    }

    [Theory]
    [InlineData(1366, 768)]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(1000, 562)]
    public void WhatGoesInComesBackOut(int w, int h)
    {
        if (!H264Encoder.Available || !H264Decoder.Available) return;
        using var enc = new H264Encoder(w, h, 30, 8_000_000);
        using var dec = new H264Decoder();
        var stream = new List<byte[]>();
        byte[]? last = null; int lw = 0, lh = 0, pictures = 0;
        for (int t = 0; t < 12; t++)
        {
            var px = Picture(w, h, t);
            var pin = GCHandle.Alloc(px, GCHandleType.Pinned);
            byte[] au;
            try { au = enc.Encode(pin.AddrOfPinnedObject(), w * 4); }
            finally { pin.Free(); }
            Assert.True(au.Length > 0, "a picture out for every picture in (frame " + t + ")");
            if (t == 0)
            {
                // the first carries the headers a phone needs to start: SPS (7), PPS (8), then a key picture (5)
                var types = Nals(au);
                Assert.Contains(7, types); Assert.Contains(8, types); Assert.Contains(5, types);
            }
            stream.Add(au);
            dec.Push(au, 0, au.Length, t * 333_333, null, (b, pw, ph) => { last = (byte[])b.Clone(); lw = pw; lh = ph; pictures++; });
        }
        Assert.True(pictures >= 10, "decoded " + pictures);
        // Windows' decoder hands out the stored size (rounded up to 16); the headers say what to show
        Assert.True(lw >= w && lw < w + 16 && lh >= h && lh < h + 16, $"{lw}x{lh}");
        Assert.Equal((w, h), ShownSize(stream[0]));
        // the last picture: the red block where it should be, the page white, the bars dark
        var want = Picture(w, h, 11);
        double err = 0; int n = 0;
        for (int y = 0; y < h; y += 7)
            for (int x = 0; x < w; x += 7) { int o = (y * w + x) * 4, q = (y * lw + x) * 4; err += Math.Abs(want[o + 2] - last![q + 2]) + Math.Abs(want[o + 1] - last[q + 1]); n += 2; }
        Assert.True(err / n < 12, "average difference " + err / n);
        // and it's small: a still screen should cost little after the first picture
        Assert.True(stream.Skip(1).Average(a => a.Length) < 60_000, "average " + stream.Skip(1).Average(a => a.Length));
    }

    /// <summary>The picture size a player shows, read from the stream's SPS (its size less the cropping).</summary>
    internal static (int, int) ShownSize(byte[] d)
    {
        int at = -1;
        for (int i = 0; i + 3 < d.Length; i++) if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1 && (d[i + 3] & 0x1F) == 7) { at = i + 4; break; }
        Assert.True(at > 0, "no SPS");
        var rbsp = new List<byte>();
        for (int i = at; i < d.Length; i++)
        {
            if (i + 2 < d.Length && d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1) break;
            if (i >= at + 2 && d[i] == 3 && d[i - 1] == 0 && d[i - 2] == 0) continue; // emulation prevention
            rbsp.Add(d[i]);
        }
        int bit = 0;
        int U(int n) { int v = 0; for (int k = 0; k < n; k++, bit++) v = (v << 1) | ((rbsp[bit >> 3] >> (7 - (bit & 7))) & 1); return v; }
        int Ue() { int z = 0; while (U(1) == 0) z++; return (1 << z) - 1 + U(z); }
        int profile = U(8); U(8); U(8); Ue();
        Assert.Equal(66, profile); // baseline
        Ue(); // log2_max_frame_num
        int poc = Ue(); if (poc == 0) Ue(); else if (poc == 1) { U(1); Ue(); Ue(); int c = Ue(); for (int k = 0; k < c; k++) Ue(); }
        Ue(); U(1);
        int wmb = Ue() + 1, hmu = Ue() + 1;
        int frameOnly = U(1); if (frameOnly == 0) U(1);
        U(1);
        int cl = 0, cr = 0, ct = 0, cb = 0;
        if (U(1) == 1) { cl = Ue(); cr = Ue(); ct = Ue(); cb = Ue(); }
        return (wmb * 16 - 2 * (cl + cr), hmu * 16 * (2 - frameOnly) - 2 * (ct + cb));
    }

    static List<int> Nals(byte[] d)
    {
        var t = new List<int>();
        for (int i = 0; i + 3 < d.Length; i++)
            if (d[i] == 0 && d[i + 1] == 0 && d[i + 2] == 1) { t.Add(d[i + 3] & 0x1F); i += 2; }
        return t;
    }

    [Fact]
    public void OddSizesAreMadeEven()
    {
        Assert.Equal((1366, 768), H264Encoder.Fit(1366, 768));
        Assert.Equal((1364, 766), H264Encoder.Fit(1365, 767));
        Assert.Throws<ArgumentException>(() => new H264Encoder(101, 100, 30, 1_000_000));
    }
}
