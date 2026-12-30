namespace PhoneBridge;

/// <summary>What the dial pad takes from the keyboard.</summary>
public static class Dialer
{
    /// <summary>Digits and the pad's own keys (* # +).</summary>
    public static bool IsDialChar(char c) => c is >= '0' and <= '9' or '*' or '#' or '+';

    /// <summary>The digit a number-pad key means when Num Lock is off (it then reports End, Down and so on).</summary>
    public static char? NumPadWithoutNumLock(System.Windows.Input.Key k) => k switch
    {
        System.Windows.Input.Key.Insert => '0', System.Windows.Input.Key.End => '1', System.Windows.Input.Key.Down => '2',
        System.Windows.Input.Key.PageDown => '3', System.Windows.Input.Key.Left => '4', System.Windows.Input.Key.Clear => '5',
        System.Windows.Input.Key.Right => '6', System.Windows.Input.Key.Home => '7', System.Windows.Input.Key.Up => '8',
        System.Windows.Input.Key.PageUp => '9', _ => null,
    };
}
