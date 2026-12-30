using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class MediaPickTests
{
    static readonly DateTime T0 = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
    static MediaPick.Side S(bool has, bool playing, double minute = 0, double pausedMinute = double.NaN) =>
        new(has, playing, T0.AddMinutes(minute), double.IsNaN(pausedMinute) ? default : T0.AddMinutes(pausedMinute));
    static string Pick(MediaPick.Side phone, MediaPick.Side laptop, string shown, double nowMinute = 20) =>
        MediaPick.Choose(phone, laptop, shown, T0.AddMinutes(nowMinute));

    [Fact] public void Nothing_anywhere() => Assert.Equal("", Pick(S(false, false), S(false, false), ""));
    [Fact] public void Only_the_laptop() => Assert.Equal("laptop", Pick(S(false, false), S(true, true), ""));
    [Fact] public void Only_the_phone() => Assert.Equal("phone", Pick(S(true, false), S(false, false), ""));
    [Fact] public void The_playing_one_wins() => Assert.Equal("laptop", Pick(S(true, false, 9), S(true, true, 1), "phone"));
    [Fact] public void Both_playing_the_newest_wins() => Assert.Equal("phone", Pick(S(true, true, 5), S(true, true, 2), "laptop"));
    [Fact] public void Both_paused_the_card_stays() => Assert.Equal("laptop", Pick(S(true, false, 9), S(true, false, 1), "laptop"));
    [Fact] public void Both_paused_nothing_shown_yet_the_newest() => Assert.Equal("phone", Pick(S(true, false, 9), S(true, false, 1), ""));

    // paused on the card while the laptop's song plays on: the play button should bring it back
    [Fact] public void Just_paused_stays_on_the_card() =>
        Assert.Equal("phone", Pick(S(true, false, 5, pausedMinute: 19.5), S(true, true, 1), "phone"));
    [Fact] public void Paused_a_minute_ago_gives_way() =>
        Assert.Equal("laptop", Pick(S(true, false, 5, pausedMinute: 18), S(true, true, 1), "phone"));
    [Fact] public void Something_started_after_the_pause_takes_over() =>
        Assert.Equal("laptop", Pick(S(true, false, 5, pausedMinute: 19.5), S(true, true, 19.7), "phone"));
    [Fact] public void A_paused_song_not_on_the_card_doesnt_come_back() =>
        Assert.Equal("laptop", Pick(S(true, false, 5, pausedMinute: 19.9), S(true, true, 1), "laptop"));
}

public class LaptopAppNameTests
{
    [Theory]
    [InlineData("Microsoft.ZuneMusic_8wekyb3d8bbwe!Microsoft.ZuneMusic", "Media Player")]
    [InlineData("Spotify.exe", "Spotify")]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", "Spotify")]
    [InlineData("Chrome", "Chrome")]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", "VLC")]
    [InlineData("MSEdge", "Edge")]
    public void Names_apps_plainly(string aumid, string name) => Assert.Equal(name, LaptopMedia.AppName(aumid));
}

public class TitleOnlySongTests
{
    [Theory]
    [InlineData("The Weeknd - Blinding Lights", "", "Blinding Lights", "The Weeknd")]
    [InlineData("Dua Lipa – Levitating (Official Music Video)", "", "Levitating", "Dua Lipa")]
    [InlineData("Arijit Singh - Kesariya [Lyrics] | Brahmastra", "", "Kesariya", "Arijit Singh")]
    [InlineData("Blinding Lights", "", "Blinding Lights", "")]                       // no dash: nothing to split
    [InlineData("Song - Remix", "Someone", "Song - Remix", "Someone")]              // the artist is known: the title stays
    public void Takes_the_artist_from_the_title_only_when_there_is_none(string title, string artist, string t, string a) =>
        Assert.Equal((t, a), Lyrics.Split(title, artist));
}
