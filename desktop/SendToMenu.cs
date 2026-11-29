using System.IO;

namespace PhoneBridge;

/// <summary>
/// "Nyx (your phone)" in File Explorer's right-click Send to menu. The shortcut runs Nyx with
/// the chosen files, and the running Nyx sends them to the phone.
/// </summary>
public static class SendToMenu
{
    const string Name = "Nyx (phone).lnk";

    static string ShortcutPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.SendTo), Name);

    public static bool Exists => File.Exists(ShortcutPath);

    /// <summary>Creates or refreshes the shortcut (Nyx's folder changes when it updates).</summary>
    public static bool Add()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return false;
            // the installed app is started through its alias, so it starts with its package
            // identity (call audio needs that) when Nyx isn't already running
            var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Microsoft", "WindowsApps", "Nyx.exe");
            var target = HandsFree.IsInstalledApp && File.Exists(alias) ? alias : exe;
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType == null) return false;
            dynamic shell = Activator.CreateInstance(shellType)!;
            try
            {
                dynamic lnk = shell.CreateShortcut(ShortcutPath);
                lnk.TargetPath = target;
                lnk.WorkingDirectory = Path.GetDirectoryName(exe);
                lnk.IconLocation = exe + ",0";
                lnk.Description = "Send to your phone with Nyx";
                lnk.Save();
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
            return true;
        }
        catch (Exception ex) { Diag.Log("sendto: " + ex.Message); return false; }
    }

    public static void Remove()
    {
        try { if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath); } catch { }
    }
}
