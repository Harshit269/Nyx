using System.Runtime.CompilerServices;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

static class Setup
{
    /// <summary>The Nyx in use on this computer keeps its log, settings and pairings to itself: tests write theirs in a folder of their own.</summary>
    [ModuleInitializer]
    internal static void OwnFolder()
    {
        string folder = Directory.CreateTempSubdirectory("nyx-tests-").FullName;
        Diag.Folder = folder;
        AppPrefs.FilePath = Path.Combine(folder, "prefs.json");
        PairStore.UseFileForTests(Path.Combine(folder, "pairs.json"));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => { try { Directory.Delete(folder, true); } catch { } };
    }
}

public class SetupTests
{
    [Fact]
    public void What_tests_write_stays_out_of_the_Nyx_in_use()
    {
        string real = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + @"\AppData\Local\Nyx";
        Assert.False(Diag.Folder.StartsWith(real, StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith(Diag.Folder, AppPrefs.FilePath);
    }
}

/// <summary>
/// A test on the real screen, taskbar or speakers: a window comes to the front, or the sound goes off for
/// two seconds. It only runs with NYX_HANDS_ON=1 (GitHub sets it), never by surprise while someone uses the computer.
/// </summary>
public sealed class HandsOnFactAttribute : FactAttribute
{
    public HandsOnFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("NYX_HANDS_ON") != "1") Skip = "Uses the real screen, taskbar or speakers: set NYX_HANDS_ON=1 to run it.";
    }
}
