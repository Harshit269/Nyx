using System.IO;
using System.Runtime.InteropServices;

// Windows' own DLLs come from Windows' own folder, never from the folder Nyx.exe happens to sit in (Downloads, say)
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace PhoneBridge;

/// <summary>Windows' own tools by full path (a bare name looks next to Nyx.exe first), and safe saving.</summary>
public static class Sys
{
    static string System32 => Environment.GetFolderPath(Environment.SpecialFolder.System);
    public static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
    public static string PowerShell => Path.Combine(System32, "WindowsPowerShell", "v1.0", "powershell.exe");
    public static string Tool(string exe) => Path.Combine(System32, exe);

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
}
