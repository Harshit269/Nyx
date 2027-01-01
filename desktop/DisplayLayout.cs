using System.Runtime.InteropServices;

namespace PhoneBridge;

/// <summary>
/// How this laptop's own screens were set up (extended, the same picture on both, only one of them) before the second
/// screen switched its display on: Windows can only extend onto all of them at once. Afterwards it's put back, unless
/// you changed something yourself in between.
/// </summary>
internal static class DisplayLayout
{
    /// <summary>Windows' own description, kept just as it came: paths of 72 bytes, modes of 64.</summary>
    internal sealed record Layout(byte[] Paths, byte[] Modes)
    {
        /// <summary>Which screens are on.</summary>
        public HashSet<string> Screens { get; } = // (a path's screen: its adapter and number, 12 bytes from byte 20)
            Enumerable.Range(0, Paths.Length / 72).Select(i => Convert.ToHexString(Paths, i * 72 + 20, 12)).ToHashSet();
        /// <summary>
        /// How many different pictures they show: fewer than screens means some show the same. Told apart by their place
        /// on the desktop: with two graphics chips the same picture has a number on each.
        /// </summary>
        public int Pictures { get; } = Enumerable.Range(0, Paths.Length / 72).Select(i =>
        {
            uint mode = BitConverter.ToUInt32(Paths, i * 72 + 12);
            return mode < Modes.Length / 64 ? Convert.ToHexString(Modes, (int)mode * 64 + 28, 8) : Convert.ToHexString(Paths, i * 72, 12);
        }).Distinct().Count();

        public bool SameAs(Layout o) => Pictures == o.Pictures && Screens.SetEquals(o.Screens);
        /// <summary>This one, with one more screen that has a picture of its own.</summary>
        public bool PlusOne(Layout o) => o.Pictures == Pictures + 1 && o.Screens.Count == Screens.Count + 1 && Screens.IsSubsetOf(o.Screens);
    }

    static Layout? _before, _extended;

    public static void Remember() => _before ??= Now(); // (still there: the last try wasn't put back, and that's the one to go back to)
    public static void Extended() => _extended = _before == null ? null : Now();

    /// <summary>With the phone's display off again: back to what it was, if extending is all that happened since.</summary>
    public static void PutBack()
    {
        var (before, extended) = (_before, _extended);
        _before = _extended = null;
        if (before == null || extended == null || Now() is not { } now || !Changed(before, extended, now)) return;
        int r = SetDisplayConfig((uint)(before.Paths.Length / 72), before.Paths, (uint)(before.Modes.Length / 64), before.Modes,
            0x20 | 0x80 | 0x200 | 0x400); // USE_SUPPLIED | APPLY | SAVE_TO_DATABASE | ALLOW_CHANGES
        Diag.Log("second screen: the laptop's screens are set up as before (" + r + ")");
    }

    internal static bool Changed(Layout before, Layout extended, Layout now) =>
        !now.SameAs(before) && (now.PlusOne(extended) || now.SameAs(extended)) // (the same: the phone's display never came)
        && before.Screens.IsSubsetOf(now.Screens); // a new display starts as a copy of the main one: don't switch it on again as that

    internal static Layout? Now()
    {
        try
        {
            for (int i = 0; i < 3; i++)
            {
                if (GetDisplayConfigBufferSizes(2 /* ONLY_ACTIVE_PATHS */, out uint np, out uint nm) != 0) return null;
                var paths = new byte[np * 72];
                var modes = new byte[nm * 64];
                int r = QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (r == 0) return new Layout(paths[..(int)(np * 72)], modes[..(int)(nm * 64)]);
                if (r != 122) return null; // 122: it grew in between
            }
        }
        catch (Exception ex) { Diag.Log("second screen: the screens' set-up can't be read: " + ex.Message); }
        return null;
    }

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint numPaths, [Out] byte[] paths, ref uint numModes, [Out] byte[] modes, IntPtr topology);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint numPaths, byte[] paths, uint numModes, byte[] modes, uint flags);
}
