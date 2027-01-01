using System.IO;
using System.Runtime.InteropServices;
using static PhoneBridge.MediaFoundation;

namespace PhoneBridge;

/// <summary>
/// Windows' own H.264 encoder (Media Foundation, part of Windows), for the second screen:
/// 32-bit pixels go in, compressed video (Annex B, the headers in front of each key picture)
/// comes out a picture at a time, with nothing held back. Baseline profile, so every phone
/// can play it. Nothing to install.
/// </summary>
public sealed class H264Encoder : IDisposable
{
    readonly IMFTransform _mft;
    readonly byte[] _nv12;
    IMFSample? _outSample;
    IMFMediaBuffer? _outBuf;
    IntPtr _outSamplePtr;
    int _outSize;
    long _frame;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }

    static bool? _available;
    /// <summary>Whether this PC can encode H.264 (Windows N editions may lack it).</summary>
    public static bool Available
    {
        get
        {
            if (_available is bool b) return b;
            try { using var e = new H264Encoder(640, 360, 30, 2_000_000); _available = true; }
            catch (Exception ex) { Diag.Log("h264 encoder: not available: " + ex.Message); _available = false; }
            return _available.Value;
        }
    }

    /// <summary>The size the encoder takes: even, as video needs (the picture is cut by at most a pixel).</summary>
    public static (int W, int H) Fit(int w, int h) => (Math.Max(2, w & ~1), Math.Max(2, h & ~1));

    public H264Encoder(int width, int height, int fps, int bitrate)
    {
        if (width < 2 || height < 2 || (width & 1) != 0 || (height & 1) != 0) throw new ArgumentException("size must be even");
        Width = width; Height = height; Fps = Math.Clamp(fps, 1, 120);
        _nv12 = new byte[width * height * 3 / 2];
        Check(MFStartup(0x00020070, 0), "MFStartup");
        var type = Type.GetTypeFromCLSID(new Guid("6CA50344-051A-4DED-9779-A43305165E35"), throwOnError: true)!;
        _mft = (IMFTransform)Activator.CreateInstance(type)!;
        try
        {
            if (_mft.GetAttributes(out var attrs) >= 0 && attrs != null)
            {
                var low = LowLatency;
                attrs.SetUINT32(ref low, 1); // a picture out for every picture in
                Marshal.ReleaseComObject(attrs);
            }
            var major = MT_MAJOR; var video = MediaVideo; var sub = MT_SUBTYPE; var il = MT_INTERLACE;
            var fs = MT_FRAME_SIZE; var fr = MT_FRAME_RATE; var par = MT_PIXEL_ASPECT;

            // what comes out first (the encoder wants it in this order)
            Check(MFCreateMediaType(out var output), "MFCreateMediaType");
            var h264 = FormatH264; var br = MT_AVG_BITRATE; var prof = MT_MPEG2_PROFILE;
            output.SetGUID(ref major, ref video);
            output.SetGUID(ref sub, ref h264);
            output.SetUINT32(ref br, (uint)bitrate);
            output.SetUINT64(ref fs, ((ulong)(uint)width << 32) | (uint)height);
            output.SetUINT64(ref fr, ((ulong)(uint)Fps << 32) | 1);
            output.SetUINT64(ref par, (1UL << 32) | 1);
            output.SetUINT32(ref il, 2); // progressive
            output.SetUINT32(ref prof, 66); // baseline: no pictures held back for reordering
            Check(_mft.SetOutputType(0, output, 0), "SetOutputType");
            Marshal.ReleaseComObject(output);

            Check(MFCreateMediaType(out var input), "MFCreateMediaType");
            var nv12 = FormatNV12;
            input.SetGUID(ref major, ref video);
            input.SetGUID(ref sub, ref nv12);
            input.SetUINT64(ref fs, ((ulong)(uint)width << 32) | (uint)height);
            input.SetUINT64(ref fr, ((ulong)(uint)Fps << 32) | 1);
            input.SetUINT64(ref par, (1UL << 32) | 1);
            input.SetUINT32(ref il, 2);
            Check(_mft.SetInputType(0, input, 0), "SetInputType");
            Marshal.ReleaseComObject(input);

            MakeOutSample();
            _mft.ProcessMessage(0x10000000, IntPtr.Zero); // begin streaming
            _mft.ProcessMessage(0x10000003, IntPtr.Zero); // start of stream
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    void MakeOutSample()
    {
        ReleaseOutSample();
        Check(_mft.GetOutputStreamInfo(0, out var info), "GetOutputStreamInfo");
        _outSize = (int)Math.Max(info.Size, (uint)(Width * Height * 3 / 2));
        Check(MFCreateSample(out var s), "MFCreateSample");
        Check(MFCreateMemoryBuffer((uint)_outSize, out var buf), "MFCreateMemoryBuffer");
        s.AddBuffer(buf);
        _outBuf = buf;
        _outSample = s;
        var unk = Marshal.GetIUnknownForObject(s);
        try { var iid = typeof(IMFSample).GUID; Check(Marshal.QueryInterface(unk, in iid, out _outSamplePtr), "QueryInterface"); }
        finally { Marshal.Release(unk); }
    }

    void ReleaseOutSample()
    {
        if (_outSamplePtr != IntPtr.Zero) { Marshal.Release(_outSamplePtr); _outSamplePtr = IntPtr.Zero; }
        if (_outBuf != null) { Marshal.ReleaseComObject(_outBuf); _outBuf = null; }
        if (_outSample != null) { Marshal.ReleaseComObject(_outSample); _outSample = null; }
    }

    /// <summary>
    /// Encodes one picture of 32-bit BGRA pixels (<paramref name="stride"/> bytes a row, exactly
    /// Width×Height). Returns the video for it (possibly empty while the encoder warms up).
    /// </summary>
    public byte[] Encode(IntPtr bgra, int stride)
    {
        ToNv12(bgra, stride, Width, Height, _nv12);
        Check(MFCreateMemoryBuffer((uint)_nv12.Length, out var buf), "MFCreateMemoryBuffer");
        try
        {
            Check(buf.Lock(out var p, out _, out _), "Lock");
            Marshal.Copy(_nv12, 0, p, _nv12.Length);
            buf.Unlock();
            buf.SetCurrentLength((uint)_nv12.Length);
            Check(MFCreateSample(out var sample), "MFCreateSample");
            try
            {
                sample.AddBuffer(buf);
                long dur = 10_000_000L / Fps;
                sample.SetSampleTime(_frame * dur);
                sample.SetSampleDuration(dur);
                _frame++;
                using var outp = new MemoryStream();
                int hr = _mft.ProcessInput(0, sample, 0);
                if (hr == MF_E_NOTACCEPTING) { Drain(outp); hr = _mft.ProcessInput(0, sample, 0); }
                Check(hr, "ProcessInput");
                Drain(outp);
                return outp.ToArray();
            }
            finally { Marshal.ReleaseComObject(sample); }
        }
        finally { Marshal.ReleaseComObject(buf); }
    }

    void Drain(MemoryStream into)
    {
        while (true)
        {
            _outBuf!.SetCurrentLength(0);
            var ob = new OutBuf { StreamId = 0, Sample = _outSamplePtr };
            int hr = _mft.ProcessOutput(0, 1, ref ob, out _);
            if (ob.Events != IntPtr.Zero) Marshal.Release(ob.Events);
            if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) return;
            if (hr == MF_E_TRANSFORM_STREAM_CHANGE)
            {
                if (_mft.GetOutputAvailableType(0, 0, out var t) >= 0 && t != null)
                {
                    _mft.SetOutputType(0, t, 0);
                    Marshal.ReleaseComObject(t);
                }
                MakeOutSample();
                continue;
            }
            Check(hr, "ProcessOutput");
            Check(_outSample!.ConvertToContiguousBuffer(out var cb), "ConvertToContiguousBuffer");
            try
            {
                Check(cb.Lock(out var p, out _, out uint len), "Lock");
                try
                {
                    var chunk = new byte[len];
                    Marshal.Copy(p, chunk, 0, (int)len);
                    into.Write(chunk);
                }
                finally { cb.Unlock(); }
            }
            finally { Marshal.ReleaseComObject(cb); }
        }
    }

    /// <summary>32-bit BGRA to NV12 (BT.601, video range, as phones expect), split across the CPU's cores.</summary>
    public static unsafe void ToNv12(IntPtr bgra, int stride, int w, int h, byte[] nv12)
    {
        var pin = GCHandle.Alloc(nv12, GCHandleType.Pinned);
        try
        {
            IntPtr dstAt = pin.AddrOfPinnedObject();
            int uvBase = w * h;
            Parallel.For(0, h / 2, pair =>
            {
                byte* src = (byte*)bgra, dst = (byte*)dstAt;
                for (int k = 0; k < 2; k++)
                {
                    int row = pair * 2 + k;
                    byte* s = src + (long)row * stride;
                    byte* y = dst + (long)row * w;
                    for (int x = 0; x < w; x++, s += 4)
                        y[x] = (byte)(((66 * s[2] + 129 * s[1] + 25 * s[0] + 128) >> 8) + 16);
                }
                // one colour sample for each 2x2 block: the average of its four pixels
                byte* a = src + (long)pair * 2 * stride, b2 = a + stride;
                byte* uv = dst + uvBase + (long)pair * w;
                for (int x = 0; x < w; x += 2)
                {
                    int o = x * 4;
                    int bb = a[o] + a[o + 4] + b2[o] + b2[o + 4];
                    int gg = a[o + 1] + a[o + 5] + b2[o + 1] + b2[o + 5];
                    int rr = a[o + 2] + a[o + 6] + b2[o + 2] + b2[o + 6];
                    uv[x] = (byte)(((-38 * rr - 74 * gg + 112 * bb + 512) >> 10) + 128);
                    uv[x + 1] = (byte)(((112 * rr - 94 * gg - 18 * bb + 512) >> 10) + 128);
                }
            });
        }
        finally { pin.Free(); }
    }

    public void Dispose()
    {
        ReleaseOutSample();
        try { if (_mft != null) Marshal.ReleaseComObject(_mft); } catch { }
    }
}
