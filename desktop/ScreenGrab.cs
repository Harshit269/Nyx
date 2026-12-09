using System.Drawing;
using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// A display's picture, grabbed straight into one buffer that's kept for the whole session
/// (no new bitmap, no copy per picture). Scaled while grabbing when the display is bigger.
/// </summary>
public sealed class ScreenGrab : IDisposable
{
    public IntPtr Dc { get; }
    /// <summary>The pixels: 32-bit BGRA, top row first.</summary>
    public IntPtr Bits { get; }
    public int Stride => Width * 4;
    public int Width { get; }
    public int Height { get; }
    readonly IntPtr _bmp, _old;

    public unsafe ReadOnlySpan<byte> Pixels => new((void*)Bits, Stride * Height);

    public ScreenGrab(int width, int height)
    {
        Width = width; Height = height;
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            Dc = CreateCompatibleDC(screen);
            var bmi = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
            _bmp = CreateDIBSection(screen, ref bmi, 0, out var bits, IntPtr.Zero, 0);
            if (_bmp == IntPtr.Zero || bits == IntPtr.Zero) throw new InvalidOperationException("couldn't make a picture buffer");
            Bits = bits;
            _old = SelectObject(Dc, _bmp);
            SetStretchBltMode(Dc, 4); // HALFTONE: smooth when scaling down
            SetBrushOrgEx(Dc, 0, 0, IntPtr.Zero);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>Copies the display's area <paramref name="from"/> (physical pixels) into the buffer.</summary>
    public void Grab(Rectangle from)
    {
        IntPtr screen = GetDC(IntPtr.Zero);
        try
        {
            if (from.Width == Width && from.Height == Height) BitBlt(Dc, 0, 0, Width, Height, screen, from.Left, from.Top, 0x00CC0020);
            else StretchBlt(Dc, 0, 0, Width, Height, screen, from.Left, from.Top, from.Width, from.Height, 0x00CC0020);
        }
        finally { ReleaseDC(IntPtr.Zero, screen); }
        GdiFlush();
    }

    public void Dispose()
    {
        if (_old != IntPtr.Zero) SelectObject(Dc, _old);
        if (_bmp != IntPtr.Zero) DeleteObject(_bmp);
        if (Dc != IntPtr.Zero) DeleteDC(Dc);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight; public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bmi, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] static extern bool StretchBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int sw, int sh, uint rop);
    [DllImport("gdi32.dll")] static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] static extern bool SetBrushOrgEx(IntPtr dc, int x, int y, IntPtr old);
    [DllImport("gdi32.dll")] static extern bool GdiFlush();
}
