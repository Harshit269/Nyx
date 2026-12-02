using System.Windows.Input;
using PhoneBridge;
using Xunit;

namespace Nyx.Tests;

public class ShotKeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+S")]
    [InlineData("Ctrl+Shift+F9")]
    [InlineData("Ctrl+PrintScreen")]
    [InlineData("Ctrl+Alt+D1")]
    public void Kept_and_read_back(string s) { var k = ShotKey.Parse(s); Assert.NotNull(k); Assert.Equal(s, ShotKey.Text(k!.Value.Key, k.Value.Mods)); }

    [Theory]
    [InlineData("")]
    [InlineData("S")]
    [InlineData("Ctrl+C")]          // would take copying away
    [InlineData("Alt+F4")]
    [InlineData("Alt+Shift+S")]
    [InlineData("Ctrl+Alt+Delete")]
    [InlineData("Ctrl+Alt+nonsense")]
    [InlineData("Ctrl+Alt+LeftCtrl")]
    public void Refused(string s) => Assert.Null(ShotKey.Parse(s));

    [Fact]
    public void Shown() { Assert.Equal("Ctrl + Alt + S", ShotKey.Show(ShotKey.Standard)); Assert.Equal("Ctrl + Alt + 1", ShotKey.Show("Ctrl+Alt+D1")); Assert.Equal("None", ShotKey.Show("")); }
}
