using System.Windows.Threading;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class TrayIconTests
{
    [Fact]
    public void SameExeSameId_OtherPlaceOtherId()
    {
        Assert.Equal(TrayIcon.IdFor(@"C:\Apps\Nyx\Nyx.exe"), TrayIcon.IdFor(@"c:\apps\nyx\NYX.EXE"));
        Assert.NotEqual(TrayIcon.IdFor(@"C:\Apps\Nyx\Nyx.exe"), TrayIcon.IdFor(@"D:\Nyx\Nyx.exe"));
    }

    /// <summary>
    /// An icon left behind (here: one never removed) is taken over by the next one with the
    /// same id, instead of a second icon appearing beside it.
    /// </summary>
    [Fact]
    public void LeftoverIconIsTakenOver()
    {
        Exception? failed = null;
        var t = new Thread(() =>
        {
            try
            {
                string exe = @"C:\NyxTrayTest\" + Guid.NewGuid().ToString("N") + @"\Nyx.exe";
                var leftover = new TrayIcon("Nyx test", null, exe);
                Assert.True(leftover.Shown);
                Assert.True(leftover.ByGuid);
                var next = new TrayIcon("Nyx test", null, exe);
                Assert.True(next.ByGuid); // got the id: the leftover had to go first
                next.Dispose();
                leftover.Dispose();
            }
            catch (Exception x) { failed = x; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failed != null) throw failed;
    }
}
