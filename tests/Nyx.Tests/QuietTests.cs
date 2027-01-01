using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class QuietTests
{
    static Quiet.RECT R(int l, int t, int r, int b) => new() { Left = l, Top = t, Right = r, Bottom = b };

    [Theory]
    [InlineData("WhatsApp", "WhatsApp", "WhatsApp.Root", true)]                       // the Windows app
    [InlineData("WhatsApp", "(3) WhatsApp - Google Chrome", "chrome", true)]          // WhatsApp Web
    [InlineData("Instagram", "Instagram • Chats - Vivaldi", "vivaldi", true)]
    [InlineData("Discord", "#general | Server - Discord", "Discord", true)]
    [InlineData("Telegram", "Telegram (3)", "TelegramDesktop", true)]
    [InlineData("Teams", "Chat | Microsoft Teams", "ms-teams", true)]
    [InlineData("Gmail", "Inbox (12) - Gmail — Mozilla Firefox", "firefox", true)]
    [InlineData("WhatsApp", "(3) WhatsApp and 2 more pages - Personal - Microsoft Edge", "msedge", true)]
    [InlineData("WhatsApp", "WhatsApp and 1 more page - Personal - Microsoft Edge", "msedge", true)]
    [InlineData("Teams", "Chat | Microsoft Teams - Google Chrome", "chrome", true)]
    [InlineData("Calendar", "Google Calendar - Week of 28 December - Google Chrome", "chrome", true)]
    [InlineData("Edge", "News - Personal - Microsoft Edge", "msedge", false)]
    [InlineData("Google", "cats - Google Search - Google Chrome", "chrome", false)]   // only the browser's name
    [InlineData("Phone", "My new phone - YouTube - Vivaldi", "vivaldi", false)]
    [InlineData("Phone", "Phone Link", "PhoneExperienceHost", false)]
    [InlineData("WhatsApp", "Nyx", "Nyx", false)]
    [InlineData("Gmail", "Inbox - Outlook", "olk", false)]
    [InlineData("X", "Xbox", "XboxPcApp", false)]                                     // too short to judge
    public void A_pop_up_is_skipped_only_for_the_app_in_front(string app, string title, string process, bool skip) =>
        Assert.Equal(skip, Quiet.Matches(app, title, process));

    [Fact]
    public void Only_a_window_covering_the_whole_monitor_counts_as_full_screen()
    {
        var monitor = R(0, 0, 1920, 1080);
        Assert.True(Quiet.Covers(R(0, 0, 1920, 1080), monitor));          // borderless game
        Assert.True(Quiet.Covers(R(-8, -8, 1928, 1088), monitor));        // a bit bigger, still covers
        Assert.False(Quiet.Covers(R(-8, -8, 1928, 1040), monitor));       // maximised window: taskbar shows
        Assert.False(Quiet.Covers(R(100, 100, 900, 700), monitor));       // ordinary window
        Assert.False(Quiet.Covers(R(1920, 0, 3286, 768), monitor));       // full on the other screen
    }

    [Theory]
    [InlineData("P~Maker.Game_8wekyb3d8bbwe!App", "Maker.Game_8wekyb3d8bbwe")]
    [InlineData("P~", "")]
    [InlineData("W~something", "")]
    public void A_Store_game_goes_by_its_package(string listed, string package)
    {
        Assert.Equal(package, Quiet.PackageIn(listed));
        if (package.Length > 0) Assert.True(Quiet.OnList(@"C:\Program Files\WindowsApps\x\game.exe", package.ToUpperInvariant(), new[] { package }));
    }

    [Fact]
    public void A_toy_on_the_desktop_is_not_a_game_being_played()
    {
        var work = R(0, 0, 1536, 816);
        Assert.False(Quiet.BigEnough(R(600, 500, 900, 750), work));
        Assert.True(Quiet.BigEnough(R(100, 100, 900, 700), work)); // a game in a window
    }

    [Theory]
    [InlineData(1080, 1080, true, false)]  // maximised where the taskbar hides itself: not full screen
    [InlineData(1080, 1080, false, true)]  // a borderless game there
    [InlineData(1032, 1080, true, true)]   // over a taskbar that shows: full screen, whatever the window calls itself
    [InlineData(1032, 1032, true, false)]  // maximised above the taskbar
    public void Maximised_is_not_full_screen(int workBottom, int windowBottom, bool titled, bool full) =>
        Assert.Equal(full, Quiet.FillsScreen(R(0, 0, 1920, windowBottom), R(0, 0, 1920, 1080), R(0, 0, 1920, workBottom), titled));

    [Theory]
    [InlineData(@"C:\Roblox\Versions\version-1\RobloxPlayerBeta.exe", true)]
    [InlineData(@"c:\roblox\versions\VERSION-2\robloxplayerbeta.exe", true)]   // after an update: another folder
    [InlineData(@"C:\Minecraft\runtime\bin\javaw.exe", true)]                // the game's own Java
    [InlineData(@"C:\Program Files\Java\bin\javaw.exe", false)]              // any other Java program
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
    public void Games_are_known_by_Windows_list(string program, bool game) =>
        Assert.Equal(game, Quiet.OnList(program, "", new[] { @"C:\Roblox\Versions\version-1\RobloxPlayerBeta.exe", @"C:\Minecraft\runtime\bin\javaw.exe" }));
}
