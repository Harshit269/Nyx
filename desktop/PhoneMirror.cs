using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PhoneBridge;

/// <summary>
/// The phone's screen in a window, over Wi-Fi, without developer options: the phone shares
/// its screen (Android asks first, every time), seals JPEG frames with AES-256-GCM under a
/// fresh key sent inside Nyx's link, and streams them. Clicks become taps on the phone.
/// </summary>
public sealed class PhoneMirror : IDisposable
{
    const int MaxFrame = 8 * 1024 * 1024;
    readonly CancellationTokenSource _stop = new();
    TcpClient? _tcp;

    public byte[] Key { get; } = RandomNumberGenerator.GetBytes(32);
    public bool Running { get; private set; }
    /// <summary>"h264": video from the phone's encoder; otherwise a JPEG per frame (older phones).</summary>
    public string Codec { get; set; } = "jpeg";
    public event Action<BitmapSource>? Frame;
    /// <summary>A decoded video picture: 32-bit pixels, width, height. Lock the array while reading it.</summary>
    public event Action<byte[], int, int>? Picture;
    /// <summary>Pictures shown per second, for the window's corner (updated once a second).</summary>
    public int Fps { get; private set; }
    public event Action? Ended;
    /// <summary>The phone's picture has a way here (before this, nothing is being mirrored yet).</summary>
    public event Action? Began;
    /// <summary>Why it never started, in words; null if it did.</summary>
    public string? Problem { get; private set; }

    public async Task RunAsync(string phoneIp, int port)
    {
        Running = true;
        try
        {
            using var tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 1 << 18 }; // (more would only be older pictures waiting)
            _tcp = tcp;
            await StreamDoor.ConnectAsync(tcp, phoneIp, port, _stop.Token);
            // a still screen sends little: without a word for 15 seconds, is the phone there at all?
            tcp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, 5);
            tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, 1);
            tcp.Client.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, 10);
            Began?.Invoke();
            var net = tcp.GetStream();
            await Task.Factory.StartNew(() => Pump(net), _stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (StreamDoor.Closed ex) { Problem = ex.Message; }
        catch (Exception ex) when (!_stop.IsCancellationRequested) { Diag.Log("mirror: stopped by " + ex.GetType().Name + ": " + ex.Message); }
        catch { }
        finally
        {
            Running = false;
            Ended?.Invoke();
        }
    }

    void Pump(NetworkStream net)
    {
        if (Codec == "h264") { PumpVideo(net); return; }
        using var gcm = new AesGcm(Key, 16);
        var lenBytes = new byte[4];
        long last = 0;
        while (!_stop.IsCancellationRequested)
        {
            net.ReadExactly(lenBytes);
            int len = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(lenBytes);
            if (len < 12 + 16 + 2 || len > MaxFrame) throw new IOException("bad frame");
            var buf = new byte[len];
            net.ReadExactly(buf);
            var jpeg = PhoneCamera.Open(gcm, buf, ref last);
            if (jpeg.Length < 2) continue;
            _jpegCount++;
            long tick = Environment.TickCount64;
            if (tick - _jpegSecond >= 1000)
            {
                Fps = _jpegCount; _jpegCount = 0; _jpegSecond = tick;
                if (++_logTick % 10 == 0) Diag.Log($"mirror: pictures {Fps} fps");
            }
            var img = new BitmapImage();
            img.BeginInit();
            img.CacheOption = BitmapCacheOption.OnLoad;
            img.StreamSource = new MemoryStream(jpeg);
            img.EndInit();
            img.Freeze(); // decoded here, shown on the window's thread
            Frame?.Invoke(img);
        }
    }

    /// <summary>Video: each piece is [1 = keyframe][8-byte time, microseconds][H.264], sealed like the rest.</summary>
    void PumpVideo(NetworkStream net)
    {
        using var gcm = new AesGcm(Key, 16);
        using var decoder = new H264Decoder();
        var lenBytes = new byte[4];
        long last = 0;
        // two picture buffers: the window copies one while the next is being decoded into the other
        var bufs = new byte[2][];
        int which = 0, count = 0;
        long second = Environment.TickCount64;
        while (!_stop.IsCancellationRequested)
        {
            net.ReadExactly(lenBytes);
            int len = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(lenBytes);
            if (len < 12 + 16 + 10 || len > MaxFrame) throw new IOException("bad frame");
            var buf = new byte[len];
            net.ReadExactly(buf);
            var piece = PhoneCamera.Open(gcm, buf, ref last);
            if (piece.Length < 10) continue;
            long us = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(piece.AsSpan(1, 8));
            var target = bufs[which];
            bool made = false;
            void Got(byte[] px, int w, int h)
            {
                bufs[which] = px; // reused next time round (or replaced if the size changed)
                made = true;
                count++;
                Picture?.Invoke(px, w, h);
            }
            if (target != null) lock (target) decoder.Push(piece, 9, piece.Length - 9, us * 10, target, Got);
            else decoder.Push(piece, 9, piece.Length - 9, us * 10, null, Got); // a brand-new array, not shared yet
            if (made) which ^= 1;
            long now = Environment.TickCount64;
            if (now - second >= 1000)
            {
                Fps = count; count = 0; second = now;
                if (++_logTick % 10 == 0) Diag.Log($"mirror: video {Fps} fps, {decoder.Width}x{decoder.Height}");
            }
        }
    }

    public void Stop()
    {
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        try { _tcp?.Close(); } catch { }
        Running = false;
    }

    public void Dispose() => Stop();

    int _jpegCount, _logTick;
    long _jpegSecond = Environment.TickCount64;

    /// <summary>A click or drag in the window as a command for the phone (x, y run 0..1).</summary>
    public static JsonObject Gesture(Point down, Point up, TimeSpan held, Size area)
    {
        double x = Clamp(down.X / area.Width), y = Clamp(down.Y / area.Height);
        double x2 = Clamp(up.X / area.Width), y2 = Clamp(up.Y / area.Height);
        bool moved = Math.Abs(up.X - down.X) > 6 || Math.Abs(up.Y - down.Y) > 6;
        if (!moved)
            return new JsonObject { ["t"] = "mirror_input", ["a"] = held.TotalMilliseconds >= 500 ? "long" : "tap", ["x"] = x, ["y"] = y };
        return new JsonObject
        {
            ["t"] = "mirror_input", ["a"] = "swipe", ["x"] = x, ["y"] = y, ["x2"] = x2, ["y2"] = y2,
            ["ms"] = (int)Math.Clamp(held.TotalMilliseconds, 80, 1500)
        };
    }

    static double Clamp(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0.5;
}

/// <summary>
/// The mouse wheel, or two fingers on a touchpad, as swipes on the phone. A touchpad sends dozens of tiny turns a
/// second, and Android drops a swipe as soon as the next one begins: so they're added up, one swipe at a time.
/// </summary>
internal sealed class WheelSwipes
{
    public const int SwipeMs = 200, EveryMs = 240;
    double _sum;

    public void Add(int delta) => _sum = Math.Sign(delta) == -Math.Sign(_sum) ? delta : _sum + delta;

    /// <summary>The next swipe, as heights on the phone (0 top, 1 bottom); null while it's too little to move anything.</summary>
    public (double From, double To)? Take()
    {
        if (Math.Abs(_sum) < 15) return null;
        // wheel up = see what's above = finger moves down the screen
        double half = Math.Sign(_sum) * Math.Min(0.6, 0.3 * Math.Abs(_sum) / 120) / 2;
        _sum = 0;
        return (0.5 - half, 0.5 + half);
    }
}

/// <summary>The window that shows the phone, nothing else: click to tap, drag to swipe, wheel to scroll, right-click for Back.</summary>
public sealed class MirrorWindow : Window
{
    readonly Image _screen = new() { Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
    readonly TextBlock _note;
    readonly Func<JsonObject, Task> _send;
    Point _down;
    DateTime _downAt;
    bool _pressed;
    bool _sized;

    public MirrorWindow(Func<JsonObject, Task> send, bool canControl)
    {
        _send = send;
        Title = "Your phone";
        Foreground = Theme.Paint("Ink");
        FontFamily = Theme.Font("UiFont");
        var area = SystemParameters.WorkArea;
        Height = Math.Round(area.Height * 0.86);
        Width = Math.Round(Height * 9 / 20);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ThemeManager.ApplyTitleBar(this);

        _note = new TextBlock
        {
            Text = canControl ? "Waiting for your phone…" : "Waiting for your phone… (view only: " + NoControl + ")",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(24), Foreground = Theme.Paint("Ink2"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center
        };

        // just the phone, edge to edge: swipe up for Home, in from the side for Back, as on the
        // phone, or right-click for Back
        Background = Brushes.Black;
        RenderOptions.SetBitmapScalingMode(_screen, BitmapScalingMode.HighQuality);
        _stage.Children.Add(_note);
        _stage.Children.Add(_screen);
        _stage.Children.Add(Sound);
        _stage.Children.Add(_hint);
        Content = _stage;
        SourceInitialized += (_, _) =>
            System.Windows.Interop.HwndSource.FromHwnd(new System.Windows.Interop.WindowInteropHelper(this).Handle)?.AddHook(KeepShape);

        // view only until the phone allows control (which can happen mid-mirror): a click then says
        // how to turn it on, instead of doing nothing
        _control = canControl;
        _screen.MouseLeftButtonDown += (_, e) =>
        {
            if (!_control) return;
            _down = e.GetPosition(_screen); _downAt = DateTime.UtcNow; _pressed = true; _screen.CaptureMouse();
        };
        _screen.MouseLeftButtonUp += async (_, e) =>
        {
            if (!_control) { Hint("Clicks can't reach the phone yet. " + NoControl); return; }
            if (!_pressed) return;
            _pressed = false;
            _screen.ReleaseMouseCapture();
            var size = new Size(_screen.ActualWidth, _screen.ActualHeight);
            if (size.Width < 1 || size.Height < 1) return;
            await _send(PhoneMirror.Gesture(_down, e.GetPosition(_screen), DateTime.UtcNow - _downAt, size));
        };
        _screen.MouseRightButtonUp += async (_, _) => { if (_control) await _send(new JsonObject { ["t"] = "mirror_input", ["a"] = "back" }); };
        StateChanged += (_, _) => Dispatcher.BeginInvoke(() => { if (_picture.H > 0) FitTo(_picture.W, _picture.H); }); // (it turned meanwhile)
        var wheel = new WheelSwipes();
        double wheelX = 0.5;
        var next = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(WheelSwipes.EveryMs) };
        async Task Swipe()
        {
            if (wheel.Take() is not { } s) { next.Stop(); return; }
            next.Start();
            await _send(new JsonObject { ["t"] = "mirror_input", ["a"] = "swipe", ["x"] = wheelX, ["y"] = s.From, ["x2"] = wheelX, ["y2"] = s.To, ["ms"] = WheelSwipes.SwipeMs });
        }
        next.Tick += async (_, _) => await Swipe();
        Closed += (_, _) => next.Stop();
        _screen.MouseWheel += async (_, e) =>
        {
            if (!_control) return;
            var p = e.GetPosition(_screen);
            wheelX = _screen.ActualWidth > 0 ? Math.Clamp(p.X / _screen.ActualWidth, 0, 1) : 0.5;
            wheel.Add(e.Delta);
            if (!next.IsEnabled) await Swipe();
        };
    }

    readonly Grid _stage = new();
    bool _control;
    public bool Control => _control;

    /// <summary>The phone just allowed control: clicks work from now on, no restart needed.</summary>
    public void ControlOn()
    {
        if (_control) return;
        _control = true;
        if (_note.Text.Contains("view only")) _note.Text = "Waiting for your phone…";
        Hint("Control is on: click to tap, drag to swipe, right-click for Back.");
    }

    // ---- a short note along the bottom (e.g. this app's sound can't be shared)
    readonly Border _hint = new()
    {
        Margin = new Thickness(12, 0, 12, 14), Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(10),
        Background = new SolidColorBrush(Color.FromArgb(0xD9, 0, 0, 0)), VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed, IsHitTestVisible = false,
        Child = new TextBlock { Foreground = Brushes.White, FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center }
    };
    System.Windows.Threading.DispatcherTimer? _hintTimer;

    /// <summary>The two ways to let the laptop press things on the phone.</summary>
    public const string NoControl = "On the phone, open Nyx > Settings > Allow laptop control and follow it. Or plug the phone in by USB once, " +
                                    "with USB debugging on, and Nyx sets it up by itself.";

    /// <summary>Shows a note over the bottom of the phone for a few seconds; null hides it.</summary>
    public void Hint(string? text)
    {
        _hintTimer?.Stop();
        if (text == null) { _hint.Visibility = Visibility.Collapsed; return; }
        ((TextBlock)_hint.Child).Text = text;
        _hint.Visibility = Visibility.Visible;
        _hintTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        _hintTimer.Tick += (_, _) => { _hintTimer?.Stop(); _hint.Visibility = Visibility.Collapsed; };
        _hintTimer.Start();
    }

    /// <summary>The speaker button with its volume bar, top-right over the phone, only while sound comes through.</summary>
    public SoundPill Sound { get; } = new("Sound plays here. Click to send it back to the phone", "Silent here. Click to hear the phone on this laptop")
        { Margin = new Thickness(0, 10, 10, 0), VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed };

    /// <summary>Shows the speaker button (sound is coming through) or hides it.</summary>
    public void ShowSound(bool on) => Sound.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    double _ratio;     // phone width / height

    WriteableBitmap? _canvas;

    /// <summary>A video picture (32-bit pixels): copied into one bitmap that's reused while the size stays.</summary>
    public void ShowPixels(byte[] px, int w, int h)
    {
        if (w <= 0 || h <= 0 || px.Length < w * h * 4) return;
        if (_canvas == null || _canvas.PixelWidth != w || _canvas.PixelHeight != h)
        {
            _canvas = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgr32, null);
            _screen.Source = _canvas;
        }
        lock (px) _canvas.WritePixels(new Int32Rect(0, 0, w, h), px, w * 4, 0);
        _note.Visibility = Visibility.Collapsed;
        FitTo(w, h);
    }

    public void Show(BitmapSource frame)
    {
        _screen.Source = frame;
        _canvas = null;
        _note.Visibility = Visibility.Collapsed;
        if (frame.PixelHeight <= 0) return;
        FitTo(frame.PixelWidth, frame.PixelHeight);
    }

    void FitTo(int pw, int ph)
    {
        if (ph <= 0) return;
        _picture = (pw, ph);
        if (WindowState != WindowState.Normal) return; // (maximised: its turn comes when it's a window again)
        double ratio = (double)pw / ph;
        if (_sized && Math.Abs(ratio - _ratio) < 0.01) return;
        // the window takes the phone's exact shape (again if the phone turns sideways)
        var px = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        var area = new Rect(px.X / dpi.DpiScaleX, px.Y / dpi.DpiScaleY, px.Width / dpi.DpiScaleX, px.Height / dpi.DpiScaleY);
        var chrome = new Size(Math.Max(0, ActualWidth - _stage.ActualWidth), Math.Max(0, ActualHeight - _stage.ActualHeight));
        // where you put it and as big as you made it; the middle of the screen until then
        if (!_sized) _mid = Middle(area);
        else
        {
            var now = new Rect(Left, Top, ActualWidth, ActualHeight);
            if ((Middle(now) - Middle(_placed)).Length > 3) _mid = Middle(now);
            if (Math.Abs(now.Height - _placed.Height) > 3) _scale = (now.Height - chrome.Height) / Usual(area, _ratio);
        }
        _placed = Place(area, chrome, ratio, _scale, _mid);
        _sized = true;
        _ratio = ratio;
        (Width, Height, Left, Top) = (_placed.Width, _placed.Height, _placed.Left, _placed.Top);
    }

    (int W, int H) _picture;
    Rect _placed;       // where the window was put, so one you moved is noticed
    Point _mid;
    double _scale = 1;

    static Point Middle(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>How high the picture of a phone of this shape is to begin with.</summary>
    static double Usual(Rect area, double ratio) => ratio < 1 ? area.Height * 0.86 : Math.Min(area.Height * 0.86, area.Width * 0.7 / ratio);

    /// <summary>The window for a phone of this shape, around <paramref name="mid"/>, all of it on the screen.</summary>
    internal static Rect Place(Rect area, Size chrome, double ratio, double scale, Point mid)
    {
        double h = Math.Min(Usual(area, ratio) * scale, Math.Min(area.Height - chrome.Height, (area.Width - chrome.Width) / ratio));
        double w = Math.Round(h * ratio + chrome.Width), full = Math.Round(h + chrome.Height);
        return new Rect(Math.Max(area.Left, Math.Min(mid.X - w / 2, area.Right - w)), Math.Max(area.Top, Math.Min(mid.Y - full / 2, area.Bottom - full)), w, full);
    }

    /// <summary>While resizing, keep the phone's shape, so there are never black bands (like scrcpy).</summary>
    IntPtr KeepShape(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SIZING = 0x0214;
        if (msg != WM_SIZING || _ratio <= 0) return IntPtr.Zero;
        try { return Shape(wParam, lParam, ref handled); } catch { return IntPtr.Zero; } // never break resizing
    }

    IntPtr Shape(IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        double cw = (ActualWidth - _stage.ActualWidth) * dpi.DpiScaleX, ch = (ActualHeight - _stage.ActualHeight) * dpi.DpiScaleY;
        var r = System.Runtime.InteropServices.Marshal.PtrToStructure<RECT>(lParam);
        int edge = wParam.ToInt32(); // 1 left, 2 right, 3 top, 6 bottom, 4/5/7/8 corners
        double w = r.Right - r.Left - cw, h = r.Bottom - r.Top - ch;
        if (edge is 3 or 6) w = h * _ratio;          // dragging top or bottom: width follows
        else h = w / _ratio;                          // sides and corners: height follows
        if (edge is 1 or 4 or 7) r.Left = r.Right - (int)Math.Round(w + cw); else r.Right = r.Left + (int)Math.Round(w + cw);
        if (edge is 3 or 4 or 5) r.Top = r.Bottom - (int)Math.Round(h + ch); else r.Bottom = r.Top + (int)Math.Round(h + ch);
        System.Runtime.InteropServices.Marshal.StructureToPtr(r, lParam, false);
        handled = true;
        return new IntPtr(1);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
}
