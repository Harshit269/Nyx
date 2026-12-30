using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class QrTests
{
    // the worked "HELLO WORLD" example for version 1-M (data codewords -> error correction codewords)
    [Fact]
    public void Error_correction_matches_the_published_example()
    {
        byte[] data = { 32, 91, 11, 120, 209, 114, 220, 77, 67, 64, 236, 17, 236, 17, 236, 17 };
        byte[] expected = { 196, 35, 39, 119, 235, 215, 231, 226, 93, 23 };
        Assert.Equal(expected, Qr.Remainder(data, Qr.Divisor(10)));
    }

    [Theory]
    [InlineData(0, "101010000010010")] // level M, mask 0, from the standard's table
    [InlineData(1, "101000100100101")]
    [InlineData(7, "100101010100000")]
    public void Format_bits_match_the_standard(int mask, string bits)
        => Assert.Equal(bits, Convert.ToString(Qr.FormatBits(mask), 2).PadLeft(15, '0'));

    [Theory]
    [InlineData(1, 16)]
    [InlineData(2, 28)]
    [InlineData(3, 44)]
    [InlineData(7, 124)]
    [InlineData(10, 216)]
    public void Capacity_matches_the_standard(int version, int dataCodewords)
        => Assert.Equal(dataCodewords, Qr.DataCodewords(version));

    [Fact]
    public void Alignment_patterns_sit_where_the_standard_puts_them()
    {
        Assert.Empty(Qr.AlignmentPositions(1));
        Assert.Equal(new[] { 6, 18 }, Qr.AlignmentPositions(2));
        Assert.Equal(new[] { 6, 22, 38 }, Qr.AlignmentPositions(7));
        Assert.Equal(new[] { 6, 28, 50 }, Qr.AlignmentPositions(10));
    }

    [Fact]
    public void The_download_link_fits_a_small_code_with_its_finder_corners()
    {
        var q = Qr.Make("https://harshit269.github.io/Nyx/#android");
        Assert.Equal(29, q.Size); // version 3: 42 bytes plus the header fit in 44
        foreach (var (x, y) in new[] { (0, 0), (q.Size - 7, 0), (0, q.Size - 7) })
        {
            Assert.True(q[x, y]);           // outer ring dark
            Assert.False(q[x + 1, y + 1]);  // then light
            Assert.True(q[x + 3, y + 3]);   // dark centre
        }
        Assert.True(q[8, q.Size - 8]); // the one module that's always dark
    }
}
