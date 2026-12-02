using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace PhoneBridge;

/// <summary>
/// The phone's Mousepad driving this laptop: pointer moves, clicks, drags, scrolling, zooming,
/// typed text, a short list of keys and three window gestures (no shortcuts beyond these). Only from the paired
/// phone, and only while "Allow phone control" is on.
/// </summary>
public static class RemoteInput
{
    public const int MaxMove = 3000, MaxScroll = 1500, MaxZoom = 600, MaxText = 500;

    /// <summary>The keys the phone may press, by name.</summary>
    internal static readonly Dictionary<string, ushort> Keys = new()
    {
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["enter"] = 0x0D, ["backspace"] = 0x08, ["esc"] = 0x1B, ["tab"] = 0x09, ["space"] = 0x20,
        ["f5"] = 0x74, ["b"] = 0x42, ["win"] = 0x5B,
        ["vol_up"] = 0xAF, ["vol_down"] = 0xAE, ["mute"] = 0xAD, ["play_pause"] = 0xB3,
        ["next_track"] = 0xB0, ["prev_track"] = 0xB1,
    };

    /// <summary>What three fingers do: all windows, the next and the previous one. Exactly these.</summary>
    internal static readonly Dictionary<string, ushort[]> Gestures = new()
    {
        ["task_view"] = new ushort[] { 0x5B, 0x09 },        // Win+Tab
        ["app_next"] = new ushort[] { 0x12, 0x09 },         // Alt+Tab
        ["app_prev"] = new ushort[] { 0x12, 0x10, 0x09 },   // Alt+Shift+Tab
    };

    static void Chord(ushort[] keys)
    {
        var l = new List<INPUT>();
        foreach (var k in keys) l.Add(KeyIn(k, 0, Extended(k) ? KEYEVENTF_EXTENDEDKEY : 0));
        foreach (var k in keys.Reverse()) l.Add(KeyIn(k, 0, (Extended(k) ? KEYEVENTF_EXTENDEDKEY : 0) | KEYEVENTF_KEYUP));
        Send(l.ToArray());
    }

    /// <summary>Whether this is a message for the phone's Mousepad.</summary>
    public static bool Is(string? t) => t is "mouse" or "click" or "btn" or "scroll" or "zoom" or "gesture" or "key" or "type" || PhonePad.Is(t);

    /// <summary>Carries out one message. Returns false for something it doesn't do.</summary>
    public static bool Handle(JsonObject m)
    {
        switch (m["t"]?.ToString())
        {
            case "mouse":
                Move(Amount(m, "dx", MaxMove), Amount(m, "dy", MaxMove));
                return true;
            case "zoom":
                // Ctrl and the wheel in one go, so Ctrl is never left down
                int z = Amount(m, "d", MaxZoom);
                if (z != 0) Send(KeyIn(0x11, 0, 0), MouseIn(MOUSEEVENTF_WHEEL, data: z), KeyIn(0x11, 0, KEYEVENTF_KEYUP));
                return true;
            case "gesture":
                if (!Gestures.TryGetValue(m["g"]?.ToString() ?? "", out var chord)) return false;
                Chord(chord);
                return true;
            case "click":
                if (Button(m["b"]?.ToString()) is not { } click) return false;
                Mouse(click.Down); Mouse(click.Up);
                return true;
            case "btn":
                if (Button(m["b"]?.ToString()) is not { } press) return false;
                bool down;
                try { down = m["down"]?.GetValue<bool>() == true; } catch { return false; }
                if (down) Held.Add(press.Up); else Held.Remove(press.Up);
                Mouse(down ? press.Down : press.Up);
                return true;
            case "scroll":
                int dy = Clamp(Int(m, "dy"), MaxScroll), dx = Clamp(Int(m, "dx"), MaxScroll);
                // natural scrolling, like a laptop touchpad: fingers up, page up... content follows the fingers
                if (dy != 0) Wheel(MOUSEEVENTF_WHEEL, dy * 4);
                if (dx != 0) Wheel(MOUSEEVENTF_HWHEEL, -dx * 4);
                return true;
            case "key":
                if (!Keys.TryGetValue(m["k"]?.ToString() ?? "", out var vk)) return false;
                Key(vk);
                return true;
            case "type":
                var text = m["text"]?.ToString();
                if (string.IsNullOrEmpty(text) || text.Length > MaxText) return false;
                Type(text);
                return true;
        }
        return false;
    }

    /// <summary>Buttons the phone is holding down (a drag), by what lets them go.</summary>
    internal static readonly HashSet<uint> Held = new();

    /// <summary>The phone is gone: let go of anything it was dragging.</summary>
    public static void ReleaseAll()
    {
        foreach (var up in Held.ToList()) Mouse(up);
        Held.Clear();
    }

    internal static int Int(JsonObject m, string k) { try { return m[k]?.GetValue<int>() ?? 0; } catch { return 0; } }
    internal static int Amount(JsonObject m, string k, int max) => Clamp(Int(m, k), max);
    internal static int Clamp(int v, int max) => Math.Clamp(v, -max, max);

    static (uint Down, uint Up)? Button(string? b) => b switch
    {
        "left" => (MOUSEEVENTF_LEFTDOWN, MOUSEEVENTF_LEFTUP),
        "right" => (MOUSEEVENTF_RIGHTDOWN, MOUSEEVENTF_RIGHTUP),
        "middle" => (MOUSEEVENTF_MIDDLEDOWN, MOUSEEVENTF_MIDDLEUP),
        _ => null,
    };

    // ------------------------------------------------------------------ SendInput

    const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    const uint MOUSEEVENTF_MOVE = 0x0001, MOUSEEVENTF_LEFTDOWN = 0x0002, MOUSEEVENTF_LEFTUP = 0x0004,
        MOUSEEVENTF_RIGHTDOWN = 0x0008, MOUSEEVENTF_RIGHTUP = 0x0010, MOUSEEVENTF_MIDDLEDOWN = 0x0020,
        MOUSEEVENTF_MIDDLEUP = 0x0040, MOUSEEVENTF_WHEEL = 0x0800, MOUSEEVENTF_HWHEEL = 0x1000;
    const uint KEYEVENTF_EXTENDEDKEY = 0x0001, KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint n, INPUT[] inputs, int size);

    static void Send(params INPUT[] inputs) => SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());

    static INPUT MouseIn(uint flags, int dx = 0, int dy = 0, int data = 0) =>
        new() { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dx = dx, dy = dy, mouseData = unchecked((uint)data), dwFlags = flags } } };

    internal static void Move(int dx, int dy) { if (dx != 0 || dy != 0) Send(MouseIn(MOUSEEVENTF_MOVE, dx, dy)); }
    static void Mouse(uint flags) => Send(MouseIn(flags));
    static void Wheel(uint flags, int amount) => Send(MouseIn(flags, data: amount));

    static INPUT KeyIn(ushort vk, ushort scan, uint flags) =>
        new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } };

    static bool Extended(ushort vk) => vk is >= 0x21 and <= 0x2E or 0x5B or >= 0xA6 and <= 0xB7;

    static void Key(ushort vk)
    {
        uint ext = Extended(vk) ? KEYEVENTF_EXTENDEDKEY : 0;
        Send(KeyIn(vk, 0, ext), KeyIn(vk, 0, ext | KEYEVENTF_KEYUP));
    }

    /// <summary>Types text as characters (any language, emoji included), not as key presses.</summary>
    static void Type(string text)
    {
        var list = new List<INPUT>(text.Length * 2);
        foreach (char c in text)
        {
            if (c == '\r') continue;
            if (c == '\n') { if (list.Count > 0) { Send(list.ToArray()); list.Clear(); } Key(0x0D); continue; }
            list.Add(KeyIn(0, c, KEYEVENTF_UNICODE));
            list.Add(KeyIn(0, c, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP));
        }
        if (list.Count > 0) Send(list.ToArray());
    }
}
