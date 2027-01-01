using System.Drawing;
using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// One display's picture straight from the graphics card (Windows' desktop duplication, what
/// screen sharing uses): a new picture is handed over the moment something on that display
/// changes, in a millisecond or two, instead of being copied out on a timer. The pixels land in
/// a <see cref="ScreenGrab"/>'s buffer, so the pointer can be drawn in and the encoder reads them
/// as before. Anything Windows won't allow (no such output, the lock screen, a resize) throws or
/// reports it, and the second screen carries on with the slower way.
/// </summary>
public sealed unsafe class DesktopDup : IDisposable
{
    IntPtr _device, _context, _dupl, _staging;
    readonly int _w, _h;

    public const int Timeout = unchecked((int)0x887A0027), AccessLost = unchecked((int)0x887A0026), NotPlain = unchecked((int)0x887A0004);

    /// <summary>Opens the output showing <paramref name="bounds"/> (physical pixels), on whichever graphics adapter has it.</summary>
    public DesktopDup(Rectangle bounds)
    {
        _w = bounds.Width; _h = bounds.Height;
        var iidFactory = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        Check(CreateDXGIFactory1(ref iidFactory, out IntPtr factory), "CreateDXGIFactory1");
        try
        {
            IntPtr output = IntPtr.Zero, adapter = IntPtr.Zero;
            for (uint a = 0; output == IntPtr.Zero && Enum(factory, 12, a, out adapter) >= 0; a++) // EnumAdapters1
            {
                for (uint o = 0; Enum(adapter, 7, o, out IntPtr candidate) >= 0; o++) // EnumOutputs
                {
                    var desc = new OUTPUT_DESC();
                    ((delegate* unmanaged[Stdcall]<IntPtr, OUTPUT_DESC*, int>)Fn(candidate, 7))(candidate, &desc); // GetDesc
                    if (desc.Left == bounds.Left && desc.Top == bounds.Top && desc.Right == bounds.Right && desc.Bottom == bounds.Bottom && desc.Rotation <= 1)
                    { output = candidate; break; }
                    Marshal.Release(candidate);
                }
                if (output == IntPtr.Zero) { Marshal.Release(adapter); adapter = IntPtr.Zero; }
            }
            if (output == IntPtr.Zero) throw new InvalidOperationException("no graphics output shows that display");
            try
            {
                // a device on the adapter that owns the output
                IntPtr dev, ctx;
                int hr = D3D11CreateDevice(adapter, 0 /* UNKNOWN: the adapter given */, IntPtr.Zero, 0x20 /* BGRA_SUPPORT */,
                    IntPtr.Zero, 0, 7 /* SDK version */, out dev, out _, out ctx);
                Check(hr, "D3D11CreateDevice");
                _device = dev; _context = ctx;
                var iidOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
                Check(Marshal.QueryInterface(output, in iidOutput1, out IntPtr output1), "IDXGIOutput1");
                try
                {
                    IntPtr dupl;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Fn(output1, 22))(output1, _device, &dupl), "DuplicateOutput");
                    _dupl = dupl;
                }
                finally { Marshal.Release(output1); }
            }
            finally { Marshal.Release(output); if (adapter != IntPtr.Zero) Marshal.Release(adapter); }

            // where each picture is copied to be read by the processor
            var td = new TEXTURE2D_DESC
            {
                Width = (uint)_w, Height = (uint)_h, MipLevels = 1, ArraySize = 1, Format = 87 /* B8G8R8A8_UNORM */,
                SampleCount = 1, Usage = 3 /* STAGING */, CPUAccessFlags = 0x20000 /* READ */
            };
            IntPtr staging;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, IntPtr, IntPtr*, int>)Fn(_device, 5))(_device, &td, IntPtr.Zero, &staging), "CreateTexture2D");
            _staging = staging;
        }
        catch
        {
            Dispose();
            throw;
        }
        finally { Marshal.Release(factory); }
    }

    /// <summary>
    /// Waits up to <paramref name="waitMs"/> for the display to change, then copies its picture
    /// into <paramref name="into"/>. 0: a new picture; <see cref="Timeout"/>: nothing changed;
    /// <see cref="NotPlain"/>: this display's pictures aren't for this (HDR), and a new one would say the same;
    /// <see cref="AccessLost"/> (or another error): this duplication is over, make a new one.
    /// </summary>
    public int Next(int waitMs, ScreenGrab into)
    {
        FRAME_INFO info;
        IntPtr resource;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, FRAME_INFO*, IntPtr*, int>)Fn(_dupl, 8))(_dupl, (uint)waitMs, &info, &resource);
        if (hr < 0) return hr;
        try
        {
            var iidTex = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
            if (Marshal.QueryInterface(resource, in iidTex, out IntPtr tex) < 0) return unchecked((int)0x80004002);
            try
            {
                // the texture's format: anything but plain 8-bit BGRA (an HDR desktop) is left to the slower way
                var d = new TEXTURE2D_DESC();
                ((delegate* unmanaged[Stdcall]<IntPtr, TEXTURE2D_DESC*, void>)Fn(tex, 10))(tex, &d);
                if (d.Width != _w || d.Height != _h) return AccessLost;
                if (d.Format != 87) return NotPlain;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Fn(_context, 47))(_context, _staging, tex); // CopyResource
            }
            finally { Marshal.Release(tex); }

            MAPPED m;
            hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, int, uint, MAPPED*, int>)Fn(_context, 14))(_context, _staging, 0, 1 /* READ */, 0, &m);
            if (hr < 0) return hr;
            try
            {
                byte* src = (byte*)m.Data, dst = (byte*)into.Bits;
                int row = _w * 4;
                if (m.RowPitch == row) Buffer.MemoryCopy(src, dst, (long)row * _h, (long)row * _h);
                else for (int y = 0; y < _h; y++) Buffer.MemoryCopy(src + (long)y * m.RowPitch, dst + (long)y * into.Stride, row, row);
            }
            finally { ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Fn(_context, 15))(_context, _staging, 0); } // Unmap
            return 0;
        }
        finally
        {
            Marshal.Release(resource);
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Fn(_dupl, 14))(_dupl); // ReleaseFrame
        }
    }

    public void Dispose()
    {
        foreach (var p in new[] { _staging, _dupl, _context, _device })
            if (p != IntPtr.Zero) Marshal.Release(p);
        _staging = _dupl = _context = _device = IntPtr.Zero;
    }

    static IntPtr Fn(IntPtr com, int slot) => (*(IntPtr**)com)[slot];

    /// <summary>An EnumAdapters1/EnumOutputs-style call: (index, out thing).</summary>
    static int Enum(IntPtr com, int slot, uint index, out IntPtr result)
    {
        IntPtr r;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Fn(com, slot))(com, index, &r);
        result = hr >= 0 ? r : IntPtr.Zero;
        return hr;
    }

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"{what} failed (0x{hr:X8})");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop, Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct TEXTURE2D_DESC
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CPUAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct FRAME_INFO
    {
        public long LastPresentTime, LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced, ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize, PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)] struct MAPPED { public IntPtr Data; public uint RowPitch, DepthPitch; }

    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels,
        uint sdk, out IntPtr device, out int level, out IntPtr context);
}
