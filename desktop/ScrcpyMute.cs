using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PhoneBridge;

/// <summary>
/// Sound controls pinned to the top-right corner of the scrcpy mirror window (scrcpy has none
/// of its own): a round speaker button that mutes, and, while the pointer is on it, a volume bar
/// that slides out to its left. Drag or click the bar, or scroll anywhere on the control. It sets
/// only scrcpy's sound on this laptop, through Windows' per-app volume (the same switch as the
/// volume mixer), remembers the level for the next mirror, follows the window and goes with it.
/// </summary>
public sealed class ScrcpyMute : Window
{
    static ScrcpyMute? _current;

    const double Pill = 36, BarW = 104, Open = Pill + 14 + BarW + 6 + 34 + 8; // collapsed / opened widths of the dark pill
    static readonly Color Red = Color.FromRgb(0xEB, 0x2F, 0x37);

    readonly DispatcherTimer _follow = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly DispatcherTimer _collapse = new() { Interval = TimeSpan.FromMilliseconds(900) };
    readonly DispatcherTimer _retry = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly Border _pill = new();
    readonly Grid _bar = new() { Width = BarW, Height = 22, Cursor = Cursors.Hand, Background = Brushes.Transparent };
    readonly Rectangle _fill = new() { Height = 4, RadiusX = 2, RadiusY = 2, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Ellipse _knob = new() { Width = 12, Height = 12, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _pct = new() { Foreground = Brushes.White, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Width = 34,
                                      TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.9, Margin = new Thickness(6, 0, 0, 0) };
    readonly Button _btn = new() { Width = Pill, Height = Pill, Padding = new Thickness(0), Cursor = Cursors.Hand, Focusable = false };
    readonly FrameworkElement _extra;
    IntPtr _target;
    bool _muted, _dragging, _open, _over;
    double _vol = Math.Clamp(AppPrefs.GetText("mirrorVolume", "1") is var v && double.TryParse(v, System.Globalization.NumberStyles.Float,
                      System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : 1, 0, 1);

    /// <summary>Waits (up to 15 s) for the mirror window to appear, then pins the controls to it.</summary>
    public static async void Attach()
    {
        for (int i = 0; i < 30; i++)
        {
            var hwnd = MirrorWindow();
            if (hwnd != IntPtr.Zero)
            {
                if (_current?._target == hwnd) return;
                _current?.Close();
                _current = new ScrcpyMute(hwnd);
                _current.Show();
                return;
            }
            await Task.Delay(500);
        }
    }

    static IntPtr MirrorWindow()
    {
        foreach (var p in Process.GetProcessesByName("scrcpy"))
            using (p)
            {
                p.Refresh();
                if (p.MainWindowHandle != IntPtr.Zero) return p.MainWindowHandle;
            }
        return IntPtr.Zero;
    }

    ScrcpyMute(IntPtr target, bool preview = false)
    {
        _target = target;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent; // see-through pixels let clicks reach the mirror underneath
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = Open + 4;
        Height = Pill + 4;
        UseLayoutRounding = true;

        // the bar: a faint track, a white fill up to the level, and a round knob
        var track = new Rectangle { Height = 4, RadiusX = 2, RadiusY = 2, Fill = new SolidColorBrush(Color.FromArgb(0x4D, 0xFF, 0xFF, 0xFF)) };
        _bar.Children.Add(track);
        _bar.Children.Add(_fill);
        _bar.Children.Add(_knob);
        _bar.MouseLeftButtonDown += (_, e) => { _dragging = true; _bar.CaptureMouse(); FromPointer(e); e.Handled = true; };
        _bar.MouseMove += (_, e) => { if (_dragging) FromPointer(e); };
        _bar.MouseLeftButtonUp += (_, _) => { _dragging = false; _bar.ReleaseMouseCapture(); Save(); if (!_over) _collapse.Start(); };

        var extra = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) };
        extra.Children.Add(_bar);
        extra.Children.Add(_pct);
        _extra = extra;
        _extra.Opacity = 0;
        _extra.IsHitTestVisible = false;

        var row = new DockPanel { LastChildFill = false };
        DockPanel.SetDock(_btn, Dock.Right);
        row.Children.Add(_btn);
        DockPanel.SetDock(_extra, Dock.Right);
        row.Children.Add(_extra);

        _pill.Child = row;
        _pill.Height = Pill;
        _pill.Width = Pill;
        _pill.CornerRadius = new CornerRadius(Pill / 2);
        _pill.HorizontalAlignment = HorizontalAlignment.Right;
        _pill.VerticalAlignment = VerticalAlignment.Center;
        _pill.ClipToBounds = true;
        _pill.Background = new SolidColorBrush(Color.FromArgb(0xC7, 0x10, 0x10, 0x10));
        _pill.BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        _pill.BorderThickness = new Thickness(1);
        _pill.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 1, Opacity = 0.35, Color = Colors.Black };
        Content = new Grid { Children = { _pill }, Margin = new Thickness(2) };

        _btn.Template = RoundTemplate();
        _btn.Click += (_, _) => Toggle();
        // opening and closing follow the pointer's position (checked with the window's position below):
        // this little window never becomes active, so mouse-enter events aren't dependable
        _collapse.Tick += (_, _) => { _collapse.Stop(); if (!_dragging && !_over) Expand(false); };
        // scroll anywhere on the control: 5% a notch
        _pill.MouseWheel += (_, e) => { SetVolume(_vol + (e.Delta > 0 ? 0.05 : -0.05)); Save(); e.Handled = true; };

        Paint();
        // the mirror's sound session only exists once sound flows: keep trying to apply the saved level
        _retry.Tick += (_, _) => { if (Apply()) _retry.Stop(); };
        if (!preview) _retry.Start();

        SourceInitialized += (_, _) =>
        {
            var me = new WindowInteropHelper(this).Handle;
            // owned by the mirror window: always just above it, hidden with it when minimised
            SetWindowLongPtr(me, GWLP_HWNDPARENT, _target);
            long ex = GetWindowLongPtr(me, GWL_EXSTYLE).ToInt64() | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            SetWindowLongPtr(me, GWL_EXSTYLE, new IntPtr(ex));
        };
        _follow.Tick += (_, _) => Follow();
        Loaded += (_, _) => { Follow(); _follow.Start(); };
        Closed += (_, _) => { _follow.Stop(); _retry.Stop(); _collapse.Stop(); if (_current == this) _current = null; };
    }

    /// <summary>For the tests: the control drawn as a picture, opened or not, at a level.</summary>
    internal static System.Windows.Media.Imaging.BitmapSource Preview(bool open, double vol, bool muted)
    {
        var m = new ScrcpyMute(IntPtr.Zero, preview: true) { _vol = vol, _muted = muted };
        m.Paint();
        m._pill.Width = open ? Open : Pill;
        m._extra.Opacity = open ? 1 : 0;
        var root = (FrameworkElement)m.Content;
        m.Content = null;
        var host = new Border { Background = new SolidColorBrush(Color.FromRgb(0x5A, 0x6B, 0x7C)), Padding = new Thickness(12), Child = root };
        host.Measure(new Size(Open + 40, Pill + 40));
        host.Arrange(new Rect(0, 0, Open + 40, Pill + 40));
        host.UpdateLayout();
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)((Open + 40) * 2), (int)((Pill + 40) * 2), 192, 192, PixelFormats.Pbgra32);
        bmp.Render(host);
        return bmp;
    }

    void Expand(bool open)
    {
        if (open == _open) return;
        _open = open;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(open ? 220 : 180);
        _pill.BeginAnimation(WidthProperty, new DoubleAnimation(open ? Open : Pill, dur) { EasingFunction = ease });
        _extra.BeginAnimation(OpacityProperty, new DoubleAnimation(open ? 1 : 0, TimeSpan.FromMilliseconds(open ? 200 : 120))
            { BeginTime = open ? TimeSpan.FromMilliseconds(60) : TimeSpan.Zero });
        _extra.IsHitTestVisible = open;
    }

    void Follow()
    {
        if (!IsWindow(_target)) { Close(); return; }
        if (IsIconic(_target)) { if (IsVisible) Hide(); return; }
        if (!GetWindowRect(_target, out var r)) return;
        var me = new WindowInteropHelper(this).Handle;
        if (me == IntPtr.Zero || !GetWindowRect(me, out var mine)) return;
        // in screen pixels on both sides, so display scaling can't put it in the wrong place:
        // inside the top-right corner, below the window's own title bar buttons
        int w = mine.Right - mine.Left, h = mine.Bottom - mine.Top;
        int x = r.Right - w - h / 3, y = r.Top + (int)(h * 1.25);
        if (x != mine.Left || y != mine.Top)
            SetWindowPos(me, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        if (!IsVisible) Show();

        // is the pointer on the pill (its current width, from the right edge)?
        if (GetCursorPos(out var c) && ActualWidth > 0)
        {
            double px = w / ActualWidth; // screen pixels per WPF unit
            int pillLeft = x + w - (int)((_pill.ActualWidth + 2) * px) - 4;
            bool over = c.X >= pillLeft && c.X <= x + w && c.Y >= y && c.Y <= y + h;
            if (over && !_over) { _collapse.Stop(); Expand(true); }
            if (!over && _over && !_dragging) _collapse.Start();
            _over = over;
        }
    }

    void FromPointer(MouseEventArgs e)
    {
        double x = e.GetPosition(_bar).X;
        SetVolume((x - 6) / (BarW - 12));
    }

    void SetVolume(double v)
    {
        _vol = Math.Round(Math.Clamp(v, 0, 1), 2);
        if (_muted && _vol > 0) _muted = false; // turning it up unmutes, like Windows' own slider
        Apply();
        Paint();
    }

    void Toggle()
    {
        _muted = !_muted;
        if (!_muted && _vol < 0.05) _vol = 0.3; // unmuting a bar at zero would still be silent
        if (!Apply()) _btn.ToolTip = "No mirror sound yet. Play something on the phone, then try again.";
        Paint();
    }

    /// <summary>Puts the level and mute on scrcpy's sound. False while it has no sound session yet.</summary>
    bool Apply()
    {
        bool ok = ForEachScrcpySession(vol =>
        {
            var ctx = Guid.Empty;
            vol.SetMasterVolume((float)_vol, ref ctx);
            vol.SetMute(_muted || _vol <= 0, ref ctx);
        });
        return ok;
    }

    void Save() => AppPrefs.SetText("mirrorVolume", _vol.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));

    void Paint()
    {
        bool silent = _muted || _vol <= 0;
        // the speaker: crossed out and red when silent, one or two waves by level
        string waves = _vol < 0.34 ? "" : _vol < 0.67 ? " M15.5 8.5a5 5 0 0 1 0 7" : " M15.5 8.5a5 5 0 0 1 0 7 M19 5a10 10 0 0 1 0 14";
        _btn.Content = new Path
        {
            Data = Geometry.Parse("M11 5 6 9H2v6h4l5 4V5z" + (silent ? " M22 9l-6 6 M16 9l6 6" : waves)),
            Stroke = silent ? new SolidColorBrush(Red) : Brushes.White,
            StrokeThickness = 1.8, StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
            Width = 16, Height = 16, Stretch = Stretch.Uniform
        };
        _btn.ToolTip = silent ? "Muted on the laptop. Click to hear the phone here" : "Click to mute the phone's sound on the laptop";
        double span = BarW - 12;
        _fill.Width = Math.Max(0, 6 + span * _vol);
        _fill.Fill = silent ? new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)) : Brushes.White;
        _knob.Margin = new Thickness(span * _vol, 0, 0, 0);
        _knob.Fill = silent ? new SolidColorBrush(Color.FromArgb(0xB3, 0xFF, 0xFF, 0xFF)) : Brushes.White;
        _pct.Text = silent ? "Off" : Math.Round(_vol * 100) + "%";
        _bar.ToolTip = "Mirror volume: drag, click or scroll";
    }

    static ControlTemplate RoundTemplate()
    {
        var t = new ControlTemplate(typeof(Button));
        var border = new FrameworkElementFactory(typeof(Border), "Face");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(Pill / 2));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(content);
        t.VisualTree = border;
        // a soft light under the pointer, a little darker while pressed
        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)), "Face"));
        var press = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
        press.Setters.Add(new Setter(Border.BackgroundProperty, new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), "Face"));
        t.Triggers.Add(hover);
        t.Triggers.Add(press);
        return t;
    }

    // ------------------------------------------------------------------ Windows' per-app volume

    /// <summary>Mutes or unmutes every sound session scrcpy has open. False if it has none yet.</summary>
    public static bool SetScrcpyMuted(bool muted) =>
        ForEachScrcpySession(v => { var ctx = Guid.Empty; v.SetMute(muted, ref ctx); });

    /// <summary>Runs <paramref name="act"/> on each of scrcpy's sound sessions. False if it has none yet.</summary>
    static bool ForEachScrcpySession(Action<ISimpleAudioVolume> act)
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("scrcpy")) using (p) pids.Add((uint)p.Id);
        if (pids.Count == 0) return false;
        bool any = false;
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (en.EnumAudioEndpoints(0 /* render */, 1 /* active */, out var devices) != 0) return false;
            devices.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (devices.Item(i, out var dev) != 0) continue;
                var iid = typeof(IAudioSessionManager2).GUID;
                if (dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out var o) != 0) continue;
                var mgr = (IAudioSessionManager2)o;
                if (mgr.GetSessionEnumerator(out var sessions) != 0) continue;
                sessions.GetCount(out int count);
                for (int s = 0; s < count; s++)
                {
                    if (sessions.GetSession(s, out var ctl) != 0) continue;
                    if (ctl is IAudioSessionControl2 c2 && c2.GetProcessId(out uint pid) == 0 && pids.Contains(pid) && ctl is ISimpleAudioVolume vol)
                    {
                        act(vol);
                        any = true;
                    }
                }
            }
        }
        catch (Exception ex) { Diag.Log("mirror sound: " + ex.Message); }
        return any;
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl { }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        // IAudioSessionControl first (9 methods), then IAudioSessionControl2's own
        [PreserveSig] int GetState(out int s);
        [PreserveSig] int GetDisplayName(out IntPtr p);
        [PreserveSig] int SetDisplayName(IntPtr v, ref Guid c);
        [PreserveSig] int GetIconPath(out IntPtr p);
        [PreserveSig] int SetIconPath(IntPtr v, ref Guid c);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid c);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
        [PreserveSig] int GetSessionIdentifier(out IntPtr p);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr p);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    // ------------------------------------------------------------------ window following

    const int GWLP_HWNDPARENT = -8, GWL_EXSTYLE = -20;
    const long WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
}
