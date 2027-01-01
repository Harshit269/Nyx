using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace PhoneBridge;

public partial class App : Application
{
    static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx", "crash.log");

    // one Nyx per user: two copies would both link to the phone and knock each other off
    static Mutex? _single;
    static EventWaitHandle? _showSignal;
    static RegisteredWaitHandle? _showWait;
    const string SingleName = @"Local\Nyx.SingleInstance";
    const string ShowName = @"Local\Nyx.ShowWindow";
    const string QuitName = @"Local\Nyx.Quit";
    static EventWaitHandle? _quitSignal;
    static RegisteredWaitHandle? _quitWait;

    protected override async void OnStartup(StartupEventArgs e)
    {
        // started by Chrome or Vivaldi for the "open on phone" extension: pass the link on and exit
        if (NativeHost.IsHostLaunch(e.Args))
        {
            NativeHost.Run(e.Args);
            Shutdown(0);
            return;
        }

        // Windows Settings > Apps > Nyx > Uninstall: close the running Nyx, remove this one
        if (e.Args.Length == 1 && e.Args[0] == Installer.UninstallArg)
        {
            Shutdown(Installer.RunUninstall(() => { try { EventWaitHandle.OpenExisting(QuitName).Set(); } catch { } }));
            return;
        }
        // started as admin by "Allow Nyx through the firewall": that one change, nothing else
        if (e.Args.Length == 1 && e.Args[0] == Firewall.Arg)
        {
            Shutdown(Firewall.RunElevated());
            return;
        }
        // started as admin by "Get the virtual display": install the driver, nothing else
        if (e.Args.Length == 2 && e.Args[0] == VirtualDisplay.Arg)
        {
            Shutdown(VirtualDisplay.RunElevated(e.Args[1]));
            return;
        }
        if (e.Args.Length == 3 && e.Args[0] == CallDrivers.CableArg)
        {
            Shutdown(CallDrivers.RunCableElevated(e.Args[1], e.Args[2] == "quiet"));
            return;
        }
        // started as admin by "Set up" for call sound: Nyx's identity, nothing else
        if (e.Args.Length == 2 && e.Args[0] == CallIdentity.Arg)
        {
            Shutdown(CallIdentity.RunElevated(e.Args[1]));
            return;
        }
        // started by the main Nyx, with that identity, to hold the laptop's hands-free role
        if (e.Args.Length == 2 && e.Args[0] == CallSoundHost.Arg)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await CallSoundHost.RunAsync(e.Args[1]);
            Shutdown(0);
            return;
        }
        // started by the main Nyx while this laptop's sound is on the phone: sees to it that nothing stays turned down
        if (e.Args.Length == 2 && e.Args[0] == LaptopSound.GuardArg)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            await LaptopSound.GuardAsync(e.Args[1]);
            Shutdown(0);
            return;
        }
        // started by Windows for "the call's own screen": the running Nyx shows calls already
        if (CallSoundHost.StartedForCallScreen())
        {
            Shutdown(0);
            return;
        }

        await Updates.AfterUpdateAsync(e.Args); // the version this one replaces is still closing

        // started from Windows' Share window: pick up what was shared first
        var shared = await ShareIn.ReadAsync();
        // "Nyx.exe --send-link https://...": open a page on the phone (the browser extension uses it)
        int at = Array.IndexOf(e.Args, "--send-link");
        if (at >= 0 && at + 1 < e.Args.Length && LinkOpen.Safe(e.Args[at + 1]) is Uri cliLink)
            shared = new ShareIn.Shared(shared?.Files ?? new(), cliLink.AbsoluteUri, shared?.Text);
        var files = FilesIn(e.Args);
        if (shared != null) files.AddRange(FilesIn(shared.Files.ToArray()).Where(f => !files.Contains(f)));

        _single = new Mutex(true, SingleName, out bool first);
        // a newer download opened over an older Nyx in the tray: the newer one takes over
        if (!first && await Updates.CloseOlderAsync(() => { try { EventWaitHandle.OpenExisting(QuitName).Set(); } catch { } }))
            for (int i = 0; i < 40 && !first; i++)
            {
                _single.Dispose();
                _single = new Mutex(true, SingleName, out first);
                if (!first) await Task.Delay(100);
            }
        if (!first)
        {
            // already running: hand over anything to send, and bring that window forward
            // instead of starting a second link (at sign-in Nyx was only meant to sit in the tray, and it does)
            if (files.Count > 0 || shared?.Link != null || shared?.Text != null) SendQueue.HandOver(files, shared?.Link, shared?.Text);
            else if (!e.Args.Contains("--minimized") && !AppPrefs.StartedAtSignIn) try { EventWaitHandle.OpenExisting(ShowName).Set(); } catch { }
            Shutdown(0);
            return;
        }
        StartupFiles = files;
        if (shared?.Link != null) SendQueue.AddNote(true, shared.Link);
        if (shared?.Text != null) SendQueue.AddNote(false, shared.Text);
        SendQueue.Listen();
        SendQueue.Arrived += came => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.SendQueuedFiles(came));
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        // keep the registration alive: if it were garbage-collected, the signal would go unheard
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(BringToFront), null, -1, false);

        _quitSignal = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName);
        _quitWait = ThreadPool.RegisterWaitForSingleObject(_quitSignal, (_, _) => Dispatcher.BeginInvoke(() => (MainWindow as MainWindow)?.QuitFromTray()), null, -1, false);
        AppPrefs.FixStartPath();
        Installer.RefreshEntry();

        // anything that would otherwise kill the app silently is written down first
        AppDomain.CurrentDomain.UnhandledException += (_, a) => { Log("unhandled", a.ExceptionObject as Exception); if (a.IsTerminating) TrayIcon.RemoveBeforeCrash(); };
        TaskScheduler.UnobservedTaskException += (_, a) => { Log("unobserved task", a.Exception); a.SetObserved(); };
        DispatcherUnhandledException += OnUiException;
        // travelling, or summer time: every clock in Nyx follows Windows at once, not after a restart
        Microsoft.Win32.SystemEvents.TimeChanged += (_, _) => TimeZoneInfo.ClearCachedData();

        ThemeManager.Initialize(); // palette must exist before the first window loads
        base.OnStartup(e);
        new MainWindow().Show();
    }

    /// <summary>Files named on the command line ("Nyx.exe photo.jpg"): sent to the phone.</summary>
    public static List<string> StartupFiles { get; private set; } = new();

    static List<string> FilesIn(string[] args) =>
        args.Where(a => !a.StartsWith("--") && File.Exists(a)).Select(Path.GetFullPath).Take(200).ToList();

    void BringToFront()
    {
        var w = MainWindow;
        if (w == null) return;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        PhoneBridge.MainWindow.ForceToFront(w);
    }

    /// <summary>
    /// An error on the UI thread (a malformed message, a bad picture) is logged and the app
    /// keeps running; a phone link should never be able to close Nyx.
    /// </summary>
    void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log("ui", e.Exception);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (LaptopSound.Ours) LaptopSound.RestoreAll(); // sound was on the phone: give it back
        // a normal close isn't a crash: only odd exits get written down
        if (e.ApplicationExitCode != 0) Log("exit code " + e.ApplicationExitCode, null);
        base.OnExit(e);
    }

    internal static void Log(string what, Exception? ex)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 512 * 1024) File.Delete(LogPath);
            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {what}: {ex}\n{Environment.StackTrace}\n\n");
        }
        catch { }
    }
}
