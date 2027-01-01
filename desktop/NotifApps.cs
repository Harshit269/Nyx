using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace PhoneBridge;

/// <summary>
/// Which phone apps' notifications come to this laptop. Every app pops up until you make it
/// quiet (see <see cref="QuietList"/>) or switch it off in Settings. The list goes to the phone too, so a switched-off app's notifications
/// never leave the phone.
/// </summary>
public static class NotifApps
{
    static HashSet<string>? _muted;

    public static HashSet<string> Muted => _muted ??= Parse(AppPrefs.GetText("notifMuted", ""));

    /// <summary>Package names only (letters, digits, dots, underscores), so the list can't carry anything else.</summary>
    public static bool Valid(string pkg) =>
        pkg.Length is >= 1 and <= 200 && pkg.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_');

    public static HashSet<string> Parse(string text) =>
        text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(Valid).ToHashSet();

    public static bool IsMuted(string pkg) => pkg.Length > 0 && Muted.Contains(pkg);

    public static void Set(IEnumerable<string> pkgs, bool on)
    {
        foreach (var pkg in pkgs.Where(Valid))
            if (on) Muted.Remove(pkg); else Muted.Add(pkg);
        AppPrefs.SetText("notifMuted", string.Join(",", Muted.OrderBy(p => p)));
    }
}

public enum NotifLevel
{
    /// <summary>On the screen, as it comes in.</summary>
    PopUp,
    /// <summary>In Notifications as usual, without a pop-up.</summary>
    Quiet,
    /// <summary>Stays on the phone.</summary>
    Off
}

/// <summary>One app in Settings > Notifications from apps.</summary>
public sealed class NotifAppRow : INotifyPropertyChanged
{
    NotifLevel _level;
    string _note = "";
    public string Pkg { get; init; } = "";
    public string Name { get; init; } = "";
    public string Code => AppTag.Code(Name);
    public NotifLevel Level
    {
        get => _level;
        set
        {
            // told even when it's the same: a clicked button has already moved by itself
            _level = value;
            Changed(nameof(IsPopUp)); Changed(nameof(IsQuiet)); Changed(nameof(IsOff));
        }
    }
    public bool IsPopUp => _level == NotifLevel.PopUp;
    public bool IsQuiet => _level == NotifLevel.Quiet;
    public bool IsOff => _level == NotifLevel.Off;
    /// <summary>"until 21:40" while it's only quiet for a time.</summary>
    public string Note { get => _note; set { if (_note != value) { _note = value; Changed(); } } }
    // what a screen reader says for each of the three
    public string PopUpName => Name + ": pop up";
    public string QuietName => Name + ": quiet, only in Notifications";
    public string OffName => Name + ": off, stays on the phone";
    public override string ToString() => Name;

    public event PropertyChangedEventHandler? PropertyChanged;
    void Changed([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}
