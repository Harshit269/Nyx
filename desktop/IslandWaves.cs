using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// How loud the music is right now, a few bands at a time, measured against how loud it has been
/// lately: a beat stands tall, a steady sound sits midway and a quiet part drops low (so a quiet
/// song moves as much as a loud one, and nothing sits pinned at the top). Rises at once with a
/// beat and falls back slowly.
/// </summary>
public sealed class SoundLevels
{
    readonly float[] _db = new float[SoundBands.Count];
    readonly double[] _shown, _peak, _avg;
    readonly int _count;
    double _phase;

    public SoundLevels(int count)
    {
        _count = count;
        _shown = new double[count];
        _peak = new double[count];
        _avg = Enumerable.Repeat(double.NaN, count).ToArray();
    }

    public double this[int i] => _shown[i];

    /// <summary>One step (about a frame): reads the sound, or sways gently when there's none to hear.</summary>
    public void Step()
    {
        bool live = SoundBands.Live;
        if (live) SoundBands.ReadDb(_db);
        _phase += 0.09; // (all these per step are for 20 steps a second)
        for (int i = 0; i < _count; i++)
        {
            double target;
            // low notes first: each level takes its share of the bands, as loudness in dB
            int from = i * SoundBands.Count / _count, to = Math.Max(from + 1, (i + 1) * SoundBands.Count / _count);
            double sum = 0;
            for (int k = from; k < to; k++) sum += _db[k];
            double db = sum / (to - from);
            if (live && db > SoundBands.Silent + 1)
            {
                if (double.IsNaN(_avg[i])) { _avg[i] = db; _peak[i] = db + 6; }
                _avg[i] = _avg[i] * 0.955 + db * 0.045;                             // about the last second
                _peak[i] = Math.Max(db, Math.Max(_avg[i] + 6, _peak[i] - 0.06));    // forgets a loud part over a few seconds
                target = Normalised(db, _avg[i], _peak[i]);
            }
            else target = 0.1 + 0.06 * Math.Sin(_phase + i * 0.7); // nothing to hear: barely moving
            _shown[i] = target > _shown[i] ? _shown[i] + (target - _shown[i]) * 0.6 : _shown[i] * 0.83 + target * 0.17;
        }
    }

    /// <summary>One band's height (0 to 0.95) for its loudness now, its recent average and its recent loudest (all in dB).</summary>
    public static double Normalised(double db, double avg, double peak)
    {
        double floor = avg - 3, top = Math.Max(Math.Max(peak, avg + 6), db);
        return Math.Pow(Math.Clamp((db - floor) / (top - floor), 0, 1), 0.8) * 0.95;
    }
}

/// <summary>
/// Thin lines hanging from the top of the screen on both sides of the island while music plays,
/// moving with it: tallest beside the island, shorter further out. A window of its own that every
/// click passes straight through.
/// </summary>
public sealed class IslandWaves : Window
{
    public const int PerSide = 22;
    const double Spacing = 9, MaxHigh = 46, Thick = 2.2;

    readonly Lines _lines = new();
    readonly SoundLevels _levels = new(PerSide);
    readonly DispatcherTimer _frame;
    IDisposable? _bands;
    double _centre, _half, _k = 1;
    Color _colour = Colors.Black;
    Brush _fill = Brushes.Black;
    Pen _edge = new(Brushes.Gray, 0.7);

    public IslandWaves()
    {
        Title = "Nyx island sound";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        Content = _lines;
        Left = 0;
        Top = 0;
        Height = MaxHigh + 8;
        Width = 10; // Follow sizes it to the lines
        _frame = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) }; // as the pill's bars
        _frame.Tick += (_, _) => { _levels.Step(); _lines.InvalidateVisual(); };
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            long ex = GetWindowLongPtr(h, -20).ToInt64() | 0x20 /* TRANSPARENT: clicks go through */ | 0x08000000 /* NOACTIVATE */ | 0x80 /* TOOLWINDOW */;
            SetWindowLongPtr(h, -20, new IntPtr(ex));
        };
        Closed += (_, _) => Stop();
    }

    /// <summary>Where the island is (its middle and half its width, in screen units) and its colour.</summary>
    public void Follow(double centre, double half, Color colour, double scale)
    {
        _centre = centre;
        _half = half;
        if (colour != _colour || _fill == Brushes.Black)
        {
            _colour = colour;
            _fill = new SolidColorBrush(colour) { Opacity = 0.92 };
            _fill.Freeze();
            _edge = new Pen(new SolidColorBrush(IslandColours.Mix(colour, IslandColours.IsLight(colour) ? Colors.Black : Colors.White, 0.28)), 0.7);
            _edge.Freeze();
        }
        _k = scale;
        // only as wide as the lines reach: a screen-wide see-through window redrawn 30 times a
        // second took a third of a processor core and made everything stutter
        double reach = (10 + (PerSide - 1) * Spacing + Thick + 6) * scale;
        double left = Math.Floor(centre - half - reach), width = Math.Ceiling(2 * (half + reach));
        if (Math.Abs(Left - left) > 0.5) Left = left;
        if (Math.Abs(Width - width) > 0.5) Width = width;
        Height = (MaxHigh + 8) * scale;
        if (!IsVisible) Show();
        _bands ??= SoundBands.Watch();
        if (!_frame.IsEnabled) _frame.Start();
    }

    public void Stop()
    {
        _frame.Stop();
        _bands?.Dispose();
        _bands = null;
        if (IsVisible) Hide();
    }

    sealed class Lines : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            if (Window.GetWindow(this) is not IslandWaves w) return;
            var fill = w._fill;
            var edge = w._edge;
            double k = w._k;
            for (int i = 0; i < PerSide; i++)
            {
                double fade = 1 - 0.65 * i / (PerSide - 1); // shorter further out
                double h = Math.Max(2, w._levels[i] * MaxHigh * fade) * k;
                double off = w._half + (10 + i * Spacing) * k, mid = w._centre - w.Left; // (screen units to this window's)
                foreach (double x in new[] { mid - off, mid + off })
                    dc.DrawRoundedRectangle(fill, null, new Rect(x - Thick * k / 2, -Thick, Thick * k, h + Thick), Thick * k / 2, Thick * k / 2);
            }
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
}
