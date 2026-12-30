using System.Text;
using System.Windows;
using System.Windows.Media;

namespace PhoneBridge;

/// <summary>
/// A small QR code maker for short text (the download link the phone scans): byte mode,
/// error correction level M, versions 1 to 10. Follows ISO/IEC 18004, laid out like
/// Project Nayuki's reference implementation (MIT).
/// </summary>
public sealed class Qr
{
    public int Size { get; }
    readonly bool[,] _dark;   // [y, x]
    readonly bool[,] _fixed;  // function patterns: not data, not masked

    public bool this[int x, int y] => _dark[y, x];

    // level M, versions 1..10: error-correction codewords per block, and number of blocks
    static readonly int[] EccPerBlock = { 0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26 };
    static readonly int[] Blocks = { 0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5 };

    Qr(int version)
    {
        Size = version * 4 + 17;
        _dark = new bool[Size, Size];
        _fixed = new bool[Size, Size];
    }

    public static Qr Make(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        for (int v = 1; v <= 10; v++)
        {
            int capacityBits = DataCodewords(v) * 8;
            int needBits = 4 + (v < 10 ? 8 : 16) + data.Length * 8;
            if (needBits <= capacityBits) return Build(v, data);
        }
        throw new ArgumentException("Too long for a small QR code.");
    }

    static int RawModules(int v)
    {
        int r = (16 * v + 128) * v + 64;
        if (v >= 2) { int n = v / 7 + 2; r -= (25 * n - 10) * n - 55; if (v >= 7) r -= 36; }
        return r;
    }

    internal static int DataCodewords(int v) => RawModules(v) / 8 - EccPerBlock[v] * Blocks[v];

    static Qr Build(int v, byte[] data)
    {
        // the bits: mode (byte), length, the bytes, end marker, padding
        var bits = new List<bool>();
        void Put(int value, int count) { for (int i = count - 1; i >= 0; i--) bits.Add(((value >> i) & 1) != 0); }
        Put(0b0100, 4);
        Put(data.Length, v < 10 ? 8 : 16);
        foreach (var b in data) Put(b, 8);
        int capacity = DataCodewords(v) * 8;
        Put(0, Math.Min(4, capacity - bits.Count));
        Put(0, (8 - bits.Count % 8) % 8);
        for (int pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11) Put(pad, 8);
        var codewords = new byte[bits.Count / 8];
        for (int i = 0; i < bits.Count; i++) if (bits[i]) codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));

        var qr = new Qr(v);
        qr.DrawFunctionPatterns(v);
        qr.DrawCodewords(AddEcc(v, codewords));
        // pick the mask that's easiest for cameras to read
        int best = 0; long bestScore = long.MaxValue;
        for (int m = 0; m < 8; m++)
        {
            qr.ApplyMask(m); qr.DrawFormat(m);
            long score = qr.Penalty();
            if (score < bestScore) { best = m; bestScore = score; }
            qr.ApplyMask(m); // undo
        }
        qr.ApplyMask(best); qr.DrawFormat(best);
        return qr;
    }

    // ------------------------------------------------------------ patterns

    void Set(int x, int y, bool dark) { _dark[y, x] = dark; _fixed[y, x] = true; }

    void DrawFunctionPatterns(int v)
    {
        for (int i = 0; i < Size; i++) { Set(6, i, i % 2 == 0); Set(i, 6, i % 2 == 0); }
        Finder(3, 3); Finder(Size - 4, 3); Finder(3, Size - 4);
        var pos = AlignmentPositions(v);
        int n = pos.Length;
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
                if (!(i == 0 && j == 0 || i == 0 && j == n - 1 || i == n - 1 && j == 0)) Alignment(pos[i], pos[j]);
        DrawFormat(0); // reserves the spots; drawn for real once the mask is chosen
        if (v >= 7)
        {
            int rem = v;
            for (int i = 0; i < 12; i++) rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            long vbits = (long)v << 12 | (uint)rem;
            for (int i = 0; i < 18; i++)
            {
                bool bit = ((vbits >> i) & 1) != 0;
                int a = Size - 11 + i % 3, b = i / 3;
                Set(a, b, bit); Set(b, a, bit);
            }
        }
    }

    void Finder(int cx, int cy)
    {
        for (int dy = -4; dy <= 4; dy++)
            for (int dx = -4; dx <= 4; dx++)
            {
                int d = Math.Max(Math.Abs(dx), Math.Abs(dy)), x = cx + dx, y = cy + dy;
                if (x >= 0 && x < Size && y >= 0 && y < Size) Set(x, y, d != 2 && d != 4);
            }
    }

    void Alignment(int cx, int cy)
    {
        for (int dy = -2; dy <= 2; dy++)
            for (int dx = -2; dx <= 2; dx++)
                Set(cx + dx, cy + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
    }

    internal static int[] AlignmentPositions(int v)
    {
        if (v == 1) return Array.Empty<int>();
        int n = v / 7 + 2;
        int step = (v * 4 + n * 2 + 1) / (n * 2 - 2) * 2;
        var r = new int[n];
        r[0] = 6;
        for (int i = n - 1, p = v * 4 + 10; i >= 1; i--, p -= step) r[i] = p;
        return r;
    }

    /// <summary>15 format bits: level M (00) and the mask, with their error correction.</summary>
    internal static int FormatBits(int mask)
    {
        int data = (0 << 3) | mask; // level M = 0b00
        int rem = data;
        for (int i = 0; i < 10; i++) rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        return ((data << 10) | rem) ^ 0x5412;
    }

    void DrawFormat(int mask)
    {
        int bits = FormatBits(mask);
        bool B(int i) => ((bits >> i) & 1) != 0;
        for (int i = 0; i <= 5; i++) Set(8, i, B(i));
        Set(8, 7, B(6)); Set(8, 8, B(7)); Set(7, 8, B(8));
        for (int i = 9; i < 15; i++) Set(14 - i, 8, B(i));
        for (int i = 0; i < 8; i++) Set(Size - 1 - i, 8, B(i));
        for (int i = 8; i < 15; i++) Set(8, Size - 15 + i, B(i));
        Set(8, Size - 8, true); // always dark
    }

    // ------------------------------------------------------------ data

    static byte[] AddEcc(int v, byte[] data)
    {
        int nBlocks = Blocks[v], eccLen = EccPerBlock[v];
        int raw = RawModules(v) / 8;
        int shortCount = nBlocks - raw % nBlocks, shortLen = raw / nBlocks;
        var divisor = Divisor(eccLen);
        var blocks = new List<byte[]>();
        for (int i = 0, k = 0; i < nBlocks; i++)
        {
            int len = shortLen - eccLen + (i < shortCount ? 0 : 1);
            var dat = data.AsSpan(k, len).ToArray();
            k += len;
            var ecc = Remainder(dat, divisor);
            var block = new byte[shortLen + 1];
            dat.CopyTo(block, 0);
            ecc.CopyTo(block, shortLen + 1 - eccLen);
            blocks.Add(block);
        }
        var result = new List<byte>(raw);
        for (int i = 0; i < shortLen + 1; i++)
            for (int j = 0; j < blocks.Count; j++)
                if (i != shortLen - eccLen || j >= shortCount) result.Add(blocks[j][i]);
        return result.ToArray();
    }

    static byte Mul(int x, int y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--) { z = (z << 1) ^ ((z >> 7) * 0x11D); z ^= ((y >> i) & 1) * x; }
        return (byte)z;
    }

    internal static byte[] Divisor(int degree)
    {
        var r = new byte[degree];
        r[degree - 1] = 1;
        int root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                r[j] = Mul(r[j], root);
                if (j + 1 < degree) r[j] ^= r[j + 1];
            }
            root = Mul(root, 0x02);
        }
        return r;
    }

    internal static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var r = new byte[divisor.Length];
        foreach (var b in data)
        {
            int factor = b ^ r[0];
            Array.Copy(r, 1, r, 0, r.Length - 1);
            r[^1] = 0;
            for (int i = 0; i < r.Length; i++) r[i] ^= Mul(divisor[i], factor);
        }
        return r;
    }

    void DrawCodewords(byte[] data)
    {
        int i = 0;
        for (int right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (int vert = 0; vert < Size; vert++)
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? Size - 1 - vert : vert;
                    if (!_fixed[y, x] && i < data.Length * 8)
                    {
                        _dark[y, x] = ((data[i >> 3] >> (7 - (i & 7))) & 1) != 0;
                        i++;
                    }
                }
        }
    }

    void ApplyMask(int mask)
    {
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                if (_fixed[y, x]) continue;
                bool flip = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (flip) _dark[y, x] = !_dark[y, x];
            }
    }

    /// <summary>A simplified version of the standard's penalty: long runs, 2x2 blocks, finder look-alikes, balance.</summary>
    long Penalty()
    {
        long p = 0;
        for (int pass = 0; pass < 2; pass++)
            for (int a = 0; a < Size; a++)
            {
                int run = 1;
                for (int b = 1; b <= Size; b++)
                {
                    bool same = b < Size && At(pass, a, b) == At(pass, a, b - 1);
                    if (same) run++;
                    else { if (run >= 5) p += run - 2; run = 1; }
                }
                for (int b = 0; b + 6 < Size; b++)
                    if (At(pass, a, b) && !At(pass, a, b + 1) && At(pass, a, b + 2) && At(pass, a, b + 3) && At(pass, a, b + 4) && !At(pass, a, b + 5) && At(pass, a, b + 6))
                        p += 40;
            }
        for (int y = 0; y + 1 < Size; y++)
            for (int x = 0; x + 1 < Size; x++)
            {
                bool c = _dark[y, x];
                if (c == _dark[y, x + 1] && c == _dark[y + 1, x] && c == _dark[y + 1, x + 1]) p += 3;
            }
        int dark = 0;
        foreach (var d in _dark) if (d) dark++;
        p += Math.Abs(dark * 20 - Size * Size * 10) / (Size * Size) * 10;
        return p;
    }

    bool At(int pass, int a, int b) => pass == 0 ? _dark[a, b] : _dark[b, a];

    /// <summary>The code as a picture for WPF: dark squares on white, with the quiet border scanners need.</summary>
    public ImageSource ToImage(Brush? dark = null)
    {
        var g = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
                if (_dark[y, x]) g.Children.Add(new RectangleGeometry(new Rect(x + 4, y + 4, 1, 1)));
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, Size + 8, Size + 8))));
        group.Children.Add(new GeometryDrawing(dark ?? Brushes.Black, null, g));
        group.Freeze();
        var img = new DrawingImage(group);
        img.Freeze();
        return img;
    }
}
