using System.IO;
using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>Windows' own folders, wherever the person moved them (another drive, OneDrive).</summary>
public static class KnownFolders
{
    /// <summary>The Downloads folder Explorer shows, not just C:\Users\name\Downloads.</summary>
    public static string Downloads
    {
        get
        {
            try
            {
                if (SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0x4000, IntPtr.Zero, out var p) == 0 && !string.IsNullOrEmpty(p))
                    return p;
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out string path);
}
