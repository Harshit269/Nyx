using System.Text;
using System.Windows.Media;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

/// <summary>One test for each thing the 1.11 audit found that can be checked without a phone.</summary>
public class ReleaseAuditTests
{
    static string Desktop([System.Runtime.CompilerServices.CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "desktop"));

    /// <summary>A bare name ("netsh.exe") is looked for next to Nyx.exe first: in Downloads that could be anybody's file.</summary>
    [Fact]
    public void Every_program_Nyx_starts_is_named_by_its_full_path()
    {
        var bare = Directory.EnumerateFiles(Desktop(), "*.cs")
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(f), "(ProcessStartInfo|Process\\.Start)\\(\"(?!ms-)"))
            .Select(Path.GetFileName);
        Assert.Empty(bare);
    }

    [Theory]
    [InlineData("holiday\u202Egpj.exe", "holidaygpj.exe")] // reads "holidayexe.jpg" with the hidden mark in
    [InlineData("a\u200Bb.txt", "ab.txt")]
    [InlineData("मेरी फोटो.jpg", "मेरी फोटो.jpg")]
    [InlineData("写真 1.jpg", "写真 1.jpg")]
    public void Hidden_marks_cant_disguise_a_file(string sent, string saved) => Assert.Equal(saved, FileTransfer.SafeName(sent));

    [Fact]
    public void Old_half_files_are_cleaned_and_new_ones_kept()
    {
        var dir = Directory.CreateTempSubdirectory("nyx-parts").FullName;
        try
        {
            string old = Path.Combine(dir, "film.mp4.part"), fresh = Path.Combine(dir, "now.mp4.part"), yours = Path.Combine(dir, "report.docx");
            foreach (var f in new[] { old, fresh, yours }) File.WriteAllText(f, "x");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            File.SetLastWriteTimeUtc(yours, DateTime.UtcNow.AddDays(-300));
            FileTransfer.CleanLeftovers(dir);
            Assert.False(File.Exists(old));
            Assert.True(File.Exists(fresh));
            Assert.True(File.Exists(yours));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("#F4F4F2", "#F2F2F2")] // white on white
    [InlineData("#F4F4F2", "#FFB020")]
    [InlineData("#000000", "#0B0B0B")]
    [InlineData("#330B0B", "#550000")]
    public void Any_accent_can_be_seen_on_any_island(string body, string accent)
    {
        var b = IslandColours.Parse(body)!.Value;
        Assert.True(IslandColours.Contrast(IslandColours.Readable(IslandColours.Parse(accent)!.Value, b), b) >= 2.6);
    }

    [Fact]
    public void A_good_accent_is_left_alone()
    {
        var red = IslandColours.Parse("#EB2F37")!.Value;
        Assert.Equal(red, IslandColours.Readable(red, Colors.Black));
        Assert.InRange(IslandColours.Contrast(Colors.White, Colors.Black), 20.9, 21.1);
    }

    [Fact]
    public void A_tiny_file_that_unpacks_huge_is_refused()
    {
        // a 30000 x 30000 PNG of nothing is only a few kilobytes
        Assert.Null(PhoneMedia.Picture(Convert.ToBase64String(Png(30000, 30000))));
        Assert.NotNull(PhoneMedia.Picture(Convert.ToBase64String(Png(64, 64))));
    }

    static byte[] Png(int w, int h)
    {
        var ms = new MemoryStream();
        void Chunk(string type, byte[] data)
        {
            var body = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            void Be(uint v) { ms.WriteByte((byte)(v >> 24)); ms.WriteByte((byte)(v >> 16)); ms.WriteByte((byte)(v >> 8)); ms.WriteByte((byte)v); }
            Be((uint)data.Length);
            ms.Write(body);
            uint c = 0xFFFFFFFF;
            foreach (var b in body) { c ^= b; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
            Be(~c);
        }
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Chunk("IHDR", new byte[] { (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h, 1, 0, 0, 0, 0 });
        var z = new MemoryStream();
        using (var d = new System.IO.Compression.ZLibStream(z, System.IO.Compression.CompressionLevel.SmallestSize, true))
        {
            var row = new byte[1 + (w + 7) / 8];
            for (int y = 0; y < h; y++) d.Write(row);
        }
        Chunk("IDAT", z.ToArray());
        Chunk("IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    [Fact]
    public void A_notification_from_another_day_says_which()
    {
        Assert.Matches("^\\d\\d:\\d\\d$", new NotifItem { Time = DateTime.Today.AddHours(9) }.TimeText);
        Assert.Contains(DateTime.Today.AddDays(-3).ToString("d MMM"), new NotifItem { Time = DateTime.Today.AddDays(-3) }.TimeText);
    }
}
