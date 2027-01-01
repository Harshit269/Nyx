using System.Runtime.ExceptionServices;
using System.Windows.Threading;

namespace Nyx.Tests;

/// <summary>Runs a test on a thread that windows and controls accept.</summary>
static class Sta
{
    public static void Run(Action test)
    {
        Exception? failed = null;
        var t = new Thread(() =>
        {
            try { test(); }
            catch (Exception x) { failed = x; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failed != null) ExceptionDispatchInfo.Throw(failed);
    }
}
