using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

// Windows' own DLLs come from Windows' own folder, never from the folder Nyx.exe happens to sit in (Downloads, say)
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PhoneBridge;

/// <summary>Windows' own tools by full path (a bare name looks next to Nyx.exe first), safe saving, and the clock.</summary>
public static class Sys
{
    static string System32 => Environment.GetFolderPath(Environment.SpecialFolder.System);
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    public static string PowerShell => Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe");
    public static string Tool(string exe) => Path.Combine(System32, exe);

    /// <summary>Opens the folder a file is in, with the file selected.</summary>
    public static void ShowInFolder(string path) => Process.Start(new ProcessStartInfo(Explorer, Select(path)));

    // Explorer cuts its line at commas, so the path goes in quotes (which no Windows path can contain)
    internal static string Select(string path) => "/select,\"" + path + "\"";

    /// <summary>Saves the whole file or nothing: losing power halfway leaves the old one in place.</summary>
    public static void WriteWhole(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".new";
        using (var f = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            f.Write(System.Text.Encoding.UTF8.GetBytes(text));
            f.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Is Windows set to a 24-hour clock?</summary>
    public static bool Clock24 => CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');

    /// <summary>The time as a clock on screen shows it: 14:05, or 2:05.</summary>
    public static string Clock(DateTime t) => t.ToString(Clock24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
}
