using System.Windows;
using System.Windows.Media;

namespace PhoneBridge;

/// <summary>
/// The island's own colours: what it's made of (black to start) and its accent (Nyx red to start).
/// Tiles, lines and text follow from them, so any pick stays readable: a light island gets dark
/// text, and an accent you can read text on gets dark text on it.
/// </summary>
public static class IslandColours
{
    public static readonly (string Name, string Hex)[] Bodies =
    {
        ("Black", "#000000"), ("Graphite", "#1C1C1F"), ("Navy", "#0B1630"), ("Forest", "#0B2016"), ("Plum", "#1F0B24"), ("White", "#F4F4F2"),
    };

    public static readonly (string Name, string Hex)[] Accents =
    {
        ("Red", "#EB2F37"), ("White", "#F2F2F2"), ("Blue", "#3D8BFF"), ("Green", "#3DD68C"), ("Amber", "#FFB020"), ("Pink", "#FF5FA2"),
    };

    /// <summary>The sound lines: like the island, like the accent, or a colour of their own.</summary>
    public static readonly (string Name, string Hex)[] WaveColours =
    {
        ("Same as the island", "island"), ("Same as the accent", "accent"),
        ("White", "#F2F2F2"), ("Blue", "#3D8BFF"), ("Green", "#3DD68C"), ("Amber", "#FFB020"), ("Pink", "#FF5FA2"),
    };

    public const string BodyStart = "#000000", AccentStart = "#EB2F37", WavesStart = "island";

    public static Color Body => Parse(AppPrefs.GetText("islandColour", BodyStart)) ?? Colors.Black;
    public static Color Accent => Parse(AppPrefs.GetText("islandAccent", AccentStart)) ?? Color.FromRgb(0xEB, 0x2F, 0x37);

    public static Color Waves => WavesOf(AppPrefs.GetText("islandWavesColour", WavesStart), Body, Accent);

    public static Color WavesOf(string saved, Color body, Color accent) => saved == "accent" ? accent : Parse(saved) ?? body;

    /// <summary>"#RRGGBB", or null.</summary>
    public static Color? Parse(string hex)
    {
        if (hex.Length != 7 || hex[0] != '#' || !int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out int v)) return null;
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8 & 0xFF), (byte)(v & 0xFF));
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    /// <summary>How bright it looks, 0 to 1.</summary>
    public static double Light(Color c)
    {
        static double L(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * L(c.R) + 0.7152 * L(c.G) + 0.0722 * L(c.B);
    }

    public static bool IsLight(Color c) => Light(c) > 0.4;

    /// <summary>How far apart two colours look: 1 (the same) to 21 (black and white).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = Light(a) + 0.05, lb = Light(b) + 0.05;
        return la > lb ? la / lb : lb / la;
    }

    /// <summary>The accent, moved toward black or white just enough to be seen on the island (white on white would vanish).</summary>
    public static Color Readable(Color accent, Color body)
    {
        var to = IsLight(body) ? Colors.Black : Colors.White;
        var c = accent;
        for (int i = 1; i <= 20 && Contrast(c, body) < 2.6; i++) c = Mix(accent, to, i / 20.0);
        return c;
    }

    /// <summary>Part way from a to b.</summary>
    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t), (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>A deep island colour for a hue (the strip's bright colours are for the accent).</summary>
    public static Color Deep(double hue)
    {
        var bright = HueStrip.FromHue(hue);
        return Mix(Colors.Black, bright, 0.2);
    }

    static ResourceDictionary? _dark, _light; // read when first needed (they need the app running)
    static ResourceDictionary DarkSource => _dark ??= new() { Source = new Uri("Colors.Dark.xaml", UriKind.Relative) };
    static ResourceDictionary LightSource => _light ??= new() { Source = new Uri("Colors.Light.xaml", UriKind.Relative) };

    /// <summary>Paints what's inside with the island's colours (the island window, and its copy in Settings).</summary>
    public static Brush Apply(FrameworkElement target) => Apply(target, Body, Accent);

    public static Brush Apply(FrameworkElement target, Color body, Color accent)
    {
        bool light = IsLight(body);
        accent = Readable(accent, body);
        var r = target.Resources;
        r.MergedDictionaries.Clear();
        r.MergedDictionaries.Add(light ? LightSource : DarkSource);
        var toward = light ? Colors.Black : Colors.White;
        void Set(string key, Color c) { var b = new SolidColorBrush(c); b.Freeze(); r[key] = b; }
        Set("Tile", Mix(body, toward, light ? 0.03 : 0.05));
        Set("Tile2", Mix(body, toward, light ? 0.06 : 0.09));
        Set("Hover", Mix(body, toward, light ? 0.10 : 0.13));
        Set("Line", Mix(body, toward, light ? 0.12 : 0.14));
        Set("LineStrong", Mix(body, toward, light ? 0.22 : 0.22));
        Set("DotOff", Mix(body, toward, light ? 0.14 : 0.16));
        Set("Red", accent);
        Set("RedSoft", Mix(body, accent, 0.22));
        Set("OnRed", IsLight(accent) ? Color.FromRgb(0x0A, 0x0A, 0x0A) : Colors.White);
        var bg = new SolidColorBrush(body);
        bg.Freeze();
        return bg;
    }
}
