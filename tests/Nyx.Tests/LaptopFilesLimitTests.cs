using System.Diagnostics;
using System.IO;
using PhoneBridge;
using Xunit;

public class LaptopFilesLimitTests
{
    [Fact]
    public void Odd_names_deep_paths_and_big_folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "nyxlim" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            Directory.CreateDirectory(root);
            string[] names = { "हिंदी फ़ाइल.txt", "emoji 😀 file.txt", "spaces  twice.txt", "UPPER.TXT", "a'b\"c.txt".Replace("\"", ""), "#hash%pct&amp.txt", "trailing.dots.name.txt", "مرحبا.txt" };
            foreach (var n in names) File.WriteAllText(Path.Combine(root, n), "x");
            foreach (var n in names) Assert.NotNull(LaptopFiles.Get(new[] { root }, 0, n, out _));
            // deeper than Windows' old 260-character limit
            var deep = root; var way = "";
            for (int i = 0; i < 14; i++) { var part = "folder-with-a-long-name-" + i; deep = Path.Combine(deep, part); way = way.Length == 0 ? part : way + "/" + part; }
            Directory.CreateDirectory(deep);
            File.WriteAllText(Path.Combine(deep, "deep.txt"), "x");
            Assert.True(Path.Combine(deep, "deep.txt").Length > 300);
            Assert.NotNull(LaptopFiles.Get(new[] { root }, 0, way + "/deep.txt", out var why1));
            Assert.Single(LaptopFiles.List(new[] { root }, 0, way)["items"]!.AsArray());
            // a big folder: the first 800, said so, quickly
            var big = Path.Combine(root, "big"); Directory.CreateDirectory(big);
            for (int i = 0; i < 3000; i++) File.WriteAllText(Path.Combine(big, $"f{i:0000}.txt"), "");
            var sw = Stopwatch.StartNew();
            var o = LaptopFiles.List(new[] { root }, 0, "big");
            Assert.Equal(800, o["items"]!.AsArray().Count);
            Assert.True((bool)o["more"]!);
            Assert.True(sw.ElapsedMilliseconds < 3000, sw.ElapsedMilliseconds + " ms");
            Assert.True(o.ToJsonString().Length < 200_000);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
