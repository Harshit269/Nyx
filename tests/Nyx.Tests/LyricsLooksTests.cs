using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class LyricsLooksTests
{
    static Lyrics.Line Line(string text, int start, int end, params int[] wordStarts)
    {
        var parts = text.Split(' ');
        var words = wordStarts.Length == 0 ? Array.Empty<Lyrics.Word>()
            : parts.Select((w, i) => new Lyrics.Word(i < parts.Length - 1 ? w + " " : w, wordStarts[i])).ToArray();
        return new Lyrics.Line(text, start, end, words);
    }

    [Fact]
    public void WordTimesAreKept_AndTrimmed()
    {
        var t = LyricsLook.Timing(Line("one two three", 1000, 4000, 1000, 1400, 2100));
        Assert.Equal(new[] { ("one", 1000), ("two", 1400), ("three", 2100) }, t);
    }

    [Fact]
    public void LineTimedWords_AreSpreadOverTheLine_InOrder()
    {
        var t = LyricsLook.Timing(Line("a b c d", 2000, 6000));
        Assert.Equal(4, t.Count);
        Assert.Equal(2000, t[0].Start);
        Assert.True(t.Zip(t.Skip(1)).All(p => p.Second.Start > p.First.Start));
        Assert.True(t[^1].Start < 6000);
        Assert.Empty(LyricsLook.Timing(Line("", 0, 1000)));
    }

    [Fact]
    public void LongGaps_ShowNothing_ShortOnesKeepTheLine()
    {
        var l = new Lyrics { Timed = true, Lines = new[] { Line("first", 1000, 3000), Line("second", 20000, 22000), Line("third", 22500, 24000) } };
        Assert.Equal(-1, LyricsLook.Showing(l, 500));     // before the first line
        Assert.Equal(0, LyricsLook.Showing(l, 2000));     // being sung
        Assert.Equal(0, LyricsLook.Showing(l, 3500));     // just ended: lingers a moment
        Assert.Equal(-1, LyricsLook.Showing(l, 10000));   // a long instrumental break
        Assert.Equal(1, LyricsLook.Showing(l, 22200));    // the next starts soon: no gap
        Assert.Equal(-1, LyricsLook.Showing(l, 30000));   // after the last line: nothing
        Assert.Equal(-1, LyricsLook.Showing(new Lyrics { Timed = true }, 1000));
    }

    [Fact]
    public void AWordTooWideIsCut_LetterByLetter_IntoPiecesThatFit()
    {
        var words = new List<(string, int)> { ("short", 100), ("我能想到最浪漫的事就是和你一起慢慢变老", 200) };
        var got = LyricsLook.Fitting(words, t => t.Length * 10.0, 60);
        Assert.Equal(("short", 100), got[0]);
        Assert.True(got.Count > 3);
        Assert.All(got.Skip(1), p => { Assert.True(p.Item1.Length * 10 <= 60); Assert.Equal(200, p.Item2); });
        Assert.Equal("我能想到最浪漫的事就是和你一起慢慢变老", string.Concat(got.Skip(1).Select(p => p.Item1)));
    }

    [Fact]
    public void LettersMadeOfSeveralCharacters_StayWhole()
    {
        // a flag emoji and a letter with a combining accent are one letter each
        var got = LyricsLook.Fitting(new List<(string, int)> { ("🇮🇳🇮🇳éé", 0) }, t => System.Globalization.StringInfo.ParseCombiningCharacters(t).Length * 10.0, 10);
        Assert.Equal(new[] { "🇮🇳", "🇮🇳", "é", "é" }, got.Select(p => p.Item1));
    }

    [Fact]
    public void Fft_FindsAToneWhereItIs()
    {
        int n = 2048, bin = 100;
        var re = new float[n];
        var im = new float[n];
        for (int i = 0; i < n; i++) re[i] = MathF.Sin(2 * MathF.PI * bin * i / n);
        SoundBands.Fft(re, im);
        int loudest = Enumerable.Range(1, n / 2 - 1).MaxBy(k => re[k] * re[k] + im[k] * im[k]);
        Assert.Equal(bin, loudest);
    }

    [Fact]
    public void Bands_RunLowToHigh_WithoutGaps()
    {
        var e = SoundBands.Edges();
        Assert.Equal(SoundBands.Count + 1, e.Length);
        Assert.True(e.Zip(e.Skip(1)).All(p => p.Second > p.First));
        Assert.True(e[0] >= 1 && e[^1] <= 1023);
    }

    static BitmapSource Solid(byte r, byte g, byte b)
    {
        var px = new byte[16 * 16 * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = b; px[i + 1] = g; px[i + 2] = r; px[i + 3] = 255; }
        return BitmapSource.Create(16, 16, 96, 96, PixelFormats.Bgra32, null, px, 16 * 4);
    }

    [Fact]
    public void TheCoversColour_BrightEnoughToGlow()
    {
        var c = LyricsView.AccentOf(Solid(40, 60, 160))!.Value; // a deep blue cover
        Assert.True(c.B > c.R && c.B > c.G);
        Assert.True(Math.Max(c.R, Math.Max(c.G, c.B)) > 230);
        Assert.Null(LyricsView.AccentOf(Solid(128, 128, 128))); // grey: no colour to take
        Assert.Null(LyricsView.AccentOf(Solid(5, 5, 5)));       // black: neither
    }

    [Fact]
    public void CustomColours_ReadBack_AndJunkIsIgnored()
    {
        Assert.Equal(Color.FromRgb(0x2E, 0xC4, 0xD6), IslandColours.Parse("#2EC4D6"));
        Assert.Null(IslandColours.Parse("2EC4D6"));
        Assert.Null(IslandColours.Parse("#2EC4"));
        Assert.Null(IslandColours.Parse("#GGGGGG"));
        Assert.Null(IslandColours.Parse(""));
    }

    [Fact]
    public void TheColourStrip_RunsRoundTheRainbow()
    {
        var red = HueStrip.FromHue(0);
        Assert.True(red.R == 255 && red.G < 80 && red.B < 80);
        var green = HueStrip.FromHue(120);
        Assert.True(green.G == 255 && green.R < 80);
        var blue = HueStrip.FromHue(240);
        Assert.True(blue.B == 255 && blue.G < 80);
        Assert.Equal(HueStrip.FromHue(0), HueStrip.FromHue(360));
    }

    [Fact]
    public void TheColourStrip_LetsGo_WhenItLosesTheMouse() => Sta.Run(() =>
    {
        var strip = new HueStrip();
        int picked = 0;
        strip.Picked += _ => picked++;
        void Mouse(RoutedEvent what) => strip.RaiseEvent(new MouseButtonEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = what });
        Mouse(UIElement.MouseLeftButtonDownEvent);
        Mouse(UIElement.MouseLeftButtonUpEvent);
        Assert.Equal(1, picked);
        Mouse(UIElement.MouseLeftButtonDownEvent);
        strip.RaiseEvent(new MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.LostMouseCaptureEvent }); // Alt+Tab, say
        Mouse(UIElement.MouseLeftButtonUpEvent); // a click that ends here later
        Assert.Equal(1, picked);
    });
}
