using System.IO;
using System.Windows.Media.Imaging;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class MirrorControlPreview
{
    /// <summary>Draws the mirror's sound control in its states (set NYX_PREVIEW_DIR to keep the pictures).</summary>
    [Fact]
    public void DrawsInEveryState()
    {
        var dir = Environment.GetEnvironmentVariable("NYX_PREVIEW_DIR");
        Exception? err = null;
        var t = new Thread(() =>
        {
            try
            {
                foreach (var (name, open, vol, muted) in new[] { ("rest", false, 0.8, false), ("open", true, 0.62, false), ("muted", true, 0.62, true), ("low", true, 0.2, false) })
                {
                    var bmp = ScrcpyMute.Preview(open, vol, muted);
                    Assert.True(bmp.PixelWidth > 0);
                    if (dir == null) continue;
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bmp));
                    using var f = File.Create(Path.Combine(dir, "ctl_" + name + ".png"));
                    enc.Save(f);
                }
            }
            catch (Exception ex) { err = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (err != null) throw err;
    }
}
