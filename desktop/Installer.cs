using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace PhoneBridge;

/// <summary>
/// Puts Nyx on this laptop properly, for this user only (no admin, no extra download): the exe
/// in %LOCALAPPDATA%\Programs\Nyx, a Start menu entry, and an entry in Windows Settings > Apps
/// so it can be removed like any program. Settings and pairing already live in %APPDATA%\Nyx
/// and %LOCALAPPDATA%\Nyx, so they carry over; the self-updater swaps the installed exe in place.
/// </summary>
public static class Installer
{
    public const string UninstallArg = "--uninstall";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Nyx";

    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Nyx");
    public static string InstalledExe => Path.Combine(Folder, "Nyx.exe");
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Nyx.lnk");

    /// <summary>This copy is the installed one.</summary>
    public static bool RunningInstalled =>
        string.Equals(Environment.ProcessPath, InstalledExe, StringComparison.OrdinalIgnoreCase);

    /// <summary>Worth offering: a downloaded release copy that isn't the installed one.</summary>
    public static bool ShouldOffer =>
        Updates.IsReleaseExe && !RunningInstalled && !AppPrefs.Get("installDeclined", false);

    /// <summary>Copies this exe into place, adds the Start menu entry and the Apps entry, and starts the installed copy. Null = done.</summary>
    public static string? Install()
    {
        var me = Environment.ProcessPath;
        if (me == null) return "Couldn't find Nyx itself.";
        try
        {
            Directory.CreateDirectory(Folder);
            File.Copy(me, InstalledExe, overwrite: true);
            MakeShortcut(StartMenuLink, InstalledExe);
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", "Nyx");
                k.SetValue("DisplayVersion", Updates.Current.ToString(3));
                k.SetValue("Publisher", "Nyx");
                k.SetValue("DisplayIcon", InstalledExe);
                k.SetValue("InstallLocation", Folder);
                k.SetValue("UninstallString", "\"" + InstalledExe + "\" " + UninstallArg);
                k.SetValue("URLInfoAbout", "https://harshit269.github.io/Nyx/");
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
            }
            // calls and texts should keep arriving after a restart, like Phone Link: start at sign-in,
            // unless you already chose in Settings (Settings turns it off again any time)
            if (!AppPrefs.Get("startChosen", false))
                try
                {
                    using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                    run.SetValue("Nyx", "\"" + InstalledExe + "\" --minimized");
                }
                catch { }
            Diag.Log("install: put in " + Folder);
            return null;
        }
        catch (Exception ex) { Diag.Log("install: " + ex.Message); return "Couldn't install: " + ErrorText.Plain(ex) + "."; }
    }

    /// <summary>
    /// Hands over to the installed copy once this one has closed (only one Nyx runs at a time),
    /// and tidies the downloaded file away if it's in Downloads.
    /// </summary>
    public static void SwitchToInstalled()
    {
        var me = Environment.ProcessPath ?? "";
        bool inDownloads = me.StartsWith(KnownFolders.Downloads + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        // cmd waits two seconds (this copy is gone by then), starts the installed one, then removes the download
        string script = "ping -n 3 127.0.0.1 >nul & start \"\" \"" + InstalledExe + "\"" +
                        (inDownloads ? " & del /q \"" + me + "\"" : "");
        Process.Start(new ProcessStartInfo("cmd.exe") { Arguments = "/c " + script, CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }

    static void MakeShortcut(string link, string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("no shell");
        dynamic shell = Activator.CreateInstance(type)!;
        dynamic s = shell.CreateShortcut(link);
        s.TargetPath = target;
        s.WorkingDirectory = Path.GetDirectoryName(target);
        s.Description = "Your Android phone on your laptop";
        s.IconLocation = target + ",0";
        s.Save();
    }

    /// <summary>After a self-update the Apps list should show the new version number.</summary>
    public static void RefreshEntry()
    {
        if (!RunningInstalled) return;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallKey, true);
            k?.SetValue("DisplayVersion", Updates.Current.ToString(3));
        }
        catch { }
    }

    /// <summary>Started from Windows Settings > Apps > Nyx > Uninstall. Returns the exit code.</summary>
    public static int RunUninstall(Action quitRunningNyx)
    {
        if (MessageBox.Show("Remove Nyx from this laptop?", "Uninstall Nyx", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return 1;
        bool wipe = MessageBox.Show("Also remove Nyx's settings and your phone's pairing?\n\nChoose No to keep them, in case you install Nyx again later.",
            "Uninstall Nyx", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

        quitRunningNyx(); // the copy in the tray lets go of its files
        Thread.Sleep(1500);
        try { using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true); run?.DeleteValue("Nyx", false); } catch { }
        try { File.Delete(StartMenuLink); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        string remove = "rmdir /s /q \"" + Folder + "\"";
        if (wipe)
        {
            remove += " & rmdir /s /q \"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nyx") + "\"" +
                      " & rmdir /s /q \"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx") + "\"";
        }
        MessageBox.Show("Nyx is removed." + (wipe ? "" : " Your settings and pairing are kept.") +
            "\n\nFiles you received stay in Downloads\\Nyx. Anything Nyx added for the webcam, mic, second screen or controller (OBS, VB-Cable, the virtual display, ViGEmBus) is in Settings > Apps, if you'd like to remove it too.",
            "Uninstall Nyx", MessageBoxButton.OK, MessageBoxImage.Information);
        // this exe is running from the folder being removed: cmd does it once we've exited, and
        // tries again a few times (Windows or a virus scanner can hold the folder a moment longer)
        string again = "ping -n 3 127.0.0.1 >nul & " + remove;
        Process.Start(new ProcessStartInfo("cmd.exe")
        {
            Arguments = "/c " + again + " & " + again + " & " + again,
            CreateNoWindow = true, UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(), // never inside the folder it removes
        });
        return 0;
    }
}
