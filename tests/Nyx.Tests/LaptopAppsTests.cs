using System.Diagnostics;
using PhoneBridge;
using Xunit;
using Xunit.Abstractions;

namespace Nyx.Tests;

public class LaptopAppsTests(ITestOutputHelper o)
{
    [Fact]
    public void ListsTheStartMenusApps_WithIcons()
    {
        var sw = Stopwatch.StartNew();
        var apps = LaptopApps.List();
        o.WriteLine($"{apps.Count} apps in {sw.ElapsedMilliseconds} ms, {apps.Count(a => a.Icon.Length > 0)} with icons, {apps.Sum(a => a.Icon.Length) / 1024} KB of icons");
        if (apps.Count == 0) return; // a build server without a Start menu
        Assert.True(apps.Count > 5);
        Assert.True(apps.Count(a => a.Icon.Length > 0) > apps.Count * 0.8);
        Assert.Equal(apps.Count, apps.Select(a => a.Id).Distinct().Count());
        Assert.All(apps, a => Assert.False(LaptopApps.Skip(a.Name, a.Parsing)));
        sw.Restart(); LaptopApps.List(); Assert.True(sw.ElapsedMilliseconds < 50, "kept, not read again");
    }

    [Theory]
    [InlineData("Uninstall Foo", @"C:\x\unins000.exe", true)]
    [InlineData("Foo website", "https://foo.example", true)]
    [InlineData("Read me", @"C:\x\readme.txt", true)]
    [InlineData("", "x", true)]
    [InlineData("Calculator", "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App", false)]
    [InlineData("Notepad", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\notepad.exe", false)]
    public void LeavesOutWhatIsntAnApp(string name, string parsing, bool skip) => Assert.Equal(skip, LaptopApps.Skip(name, parsing));
}
