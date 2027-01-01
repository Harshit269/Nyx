using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using Microsoft.Win32;

namespace PhoneBridge;

/// <summary>
/// Puts Nyx on this laptop properly, for this user only (no admin, no extra download): the exe
/// in %LOCALAPPDATA%\Programs\Nyx, a Start menu entry, and an entry in Windows Settings > Apps
/// so it can be removed like any program. Settings and pairing live in %APPDATA%\Nyx (logs and
/// downloads in %LOCALAPPDATA%\Nyx), so they carry over; the self-updater swaps the installed exe in place.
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
            MakeShortcut(StartMenuLink, InstalledExe, InstalledExe, "Your Android phone on your laptop");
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

    /// <summary>The download the installed copy came from, for it to tidy away ("--tidy=C:\...\Nyx.exe").</summary>
    internal const string TidyArg = "--tidy=";

    /// <summary>
    /// Hands over to the installed copy: it waits until this one has closed (only one Nyx runs at a time), then
    /// tidies the downloaded file away if it's in Downloads. Throws when Windows doesn't start it: this one goes on then.
    /// </summary>
    public static void SwitchToInstalled() => Process.Start(HandOver(Environment.ProcessPath ?? "", KnownFolders.Downloads))?.Dispose();

    internal static ProcessStartInfo HandOver(string me, string downloads)
    {
        var start = new ProcessStartInfo(InstalledExe)
        {
            UseShellExecute = false, WorkingDirectory = Folder, ArgumentList = { "--after-update", Environment.ProcessId.ToString() }
        };
        if (me.StartsWith(downloads + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(TidyArg + me);
        return start;
    }

    /// <summary>In the installed copy, when the download it came from has closed: removes that file, and only if it's the same Nyx.</summary>
    internal static async Task TidyAsync(string download, string installed)
    {
        bool same = false;
        for (int i = 0; i < 20; i++)
            try
            {
                if (!same && !(same = Same(download, installed))) return;
                File.Delete(download);
                Diag.Log("install: the download is tidied away");
                return;
            }
            catch (FileNotFoundException) { return; }
            catch { await Task.Delay(1000); } // Windows or a virus scanner holds it a moment longer
    }

    static bool Same(string a, string b)
    {
        using FileStream x = File.OpenRead(a), y = File.OpenRead(b);
        return x.Length == y.Length && SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }

    /// <summary>Makes or refreshes a shortcut to <paramref name="target"/>, with the folder and the icon of <paramref name="exe"/>.</summary>
    internal static void MakeShortcut(string link, string target, string exe, string description)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("no shell");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic s = shell.CreateShortcut(link);
            s.TargetPath = target;
            s.WorkingDirectory = Path.GetDirectoryName(exe);
            s.Description = description;
            s.IconLocation = exe + ",0";
            s.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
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

    /// <summary>Stops the programs that run from this folder: adb stays on after the mirror closes, and Windows keeps a running program's file.</summary>
    internal static void StopToolsIn(string folder)
    {
        foreach (var p in Process.GetProcesses())
            using (p)
                try
                {
                    if (p.MainModule?.FileName.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) != true) continue;
                    p.Kill();
                    p.WaitForExit(2000);
                }
                catch { } // Windows' own, somebody else's, or closed meanwhile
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
        // both would go on pointing at a Nyx that's gone (it adds them again at its next start if their settings are kept)
        SendToMenu.Remove();
        NativeHost.Unregister();
        try { Task.Run(CallIdentity.RemoveAsync).Wait(15_000); } catch { } // the identity call sound uses
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        string remove = "rmdir /s /q \"" + Folder + "\"";
        if (wipe)
        {
            StopToolsIn(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx"));
            remove += " & rmdir /s /q \"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nyx") + "\"" +
                      " & rmdir /s /q \"" + Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nyx") + "\"";
        }
        MessageBox.Show("Nyx is removed." + (wipe ? "" : " Your settings and pairing are kept.") +
            "\n\nFiles you received stay in Downloads\\Nyx. Anything Nyx added for the webcam, mic, second screen or controller (OBS, VB-Cable, ViGEmBus) is in Settings > Apps, if you'd like to remove it too. The virtual display is in Device Manager, under Display adapters.",
            "Uninstall Nyx", MessageBoxButton.OK, MessageBoxImage.Information);
        // this exe is running from the folder being removed: cmd does it once we've exited, and
        // tries again a few times (Windows or a virus scanner can hold the folder a moment longer)
        string again = "ping -n 3 127.0.0.1 >nul & " + remove;
        Process.Start(new ProcessStartInfo(Sys.Tool("cmd.exe"))
        {
            Arguments = "/c " + again + " & " + again + " & " + again,
            CreateNoWindow = true, UseShellExecute = false,
            WorkingDirectory = Path.GetTempPath(), // never inside the folder it removes
        });
        return 0;
    }
}
