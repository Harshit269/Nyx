using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PhoneBridge;

/// <summary>
/// The phone as a second screen. Windows extends the desktop onto an extra display (a
/// virtual one, from a virtual display driver); Nyx captures that display, compresses it as
/// H.264 video (JPEG pictures for phone apps from before 1.10), encrypts it and streams it to
/// the phone over Wi-Fi. Fingers on the phone come back over Nyx's link as touch on that display.
///
/// Stream format, per message: 4-byte big-endian length, then a 12-byte nonce and the
/// AES-256-GCM ciphertext with its 16-byte tag. With video the plain text is one byte (1: a
/// picture of video, 0: "still here", nothing changed) and the data; with JPEG it's the picture.
/// The key is fresh for every session and only ever travels inside Nyx's own encrypted link.
/// </summary>
public sealed class SecondScreen : IDisposable
{
    public const int MaxWidth = 1920;          // wider frames cost bandwidth the phone can't show anyway
    const int FrameMs = 50;                    // JPEG: about 20 pictures a second
    const int VideoFps = 30;                   // video: 30 a second, and only when something changed
    const long JpegQuality = 65;

    /// <summary>Send H.264 video (the phone said it can play it) rather than JPEG pictures.</summary>
    public bool Video { get; set; }

    readonly byte[] _key;
    readonly CancellationTokenSource _stop = new();
    Rectangle _bounds;                         // the display, in physical pixels
    internal Rectangle Bounds => _bounds;
    volatile string? _why;                     // why it stopped, when it wasn't you or the phone
    /// <summary>The laptop never got through to the phone: why, in words (the phone doesn't know).</summary>
    public string? Problem { get; private set; }
    long _counter;

    public event Action<string>? Status;
    public event Action? Ended;
    public bool Running { get; private set; }
    public byte[] Key => _key;

    public SecondScreen() => _key = RandomNumberGenerator.GetBytes(32);

    // ------------------------------------------------------------ displays

    public sealed record Display(string Name, Rectangle Bounds, string Device = "");

    /// <summary>The display to send: a virtual one, never a real monitor, in physical pixels.</summary>
    public static Display? FindTarget() => Find(main: false);

    /// <summary>The same when somebody has made it the main display in Windows' settings: it's still the phone's.</summary>
    public static Display? FindTargetAnyway() => Find(main: false) ?? Find(main: true);

    static Display? Find(bool main)
    {
        using var _ = PerMonitorDpi();
        var s = System.Windows.Forms.Screen.AllScreens.FirstOrDefault(x => x.Primary == main && IsVirtual(x.DeviceName));
        return s == null ? null : new Display(s.DeviceName.Replace(@"\\.\", ""), s.Bounds, s.DeviceName);
    }

    /// <summary>
    /// The size to give the extra display, from the sizes it offers: wide like the phone, and
    /// no bigger than 1366 across so text stays readable on a phone. Null to leave it be
    /// (it's already a sensible size, or nothing suits).
    /// </summary>
    public static (int W, int H)? PickSize(int currentW, int currentH, IEnumerable<(int W, int H)> offered)
    {
        bool sensible = currentW >= 1280 && currentW > currentH && (double)currentW / currentH >= 1.5;
        if (sensible) return null;
        var wide = offered.Where(m => m.W > m.H && (double)m.W / m.H >= 1.5).Distinct().ToList();
        if (wide.Count == 0) return null;
        var fits = wide.Where(m => m.W <= 1366).OrderByDescending(m => m.W).ToList();
        return fits.Count > 0 ? fits[0] : wide.OrderBy(m => m.W).First();
    }

    /// <summary>The sizes a display offers.</summary>
    public static List<(int W, int H)> SizesOf(string device)
    {
        var list = new List<(int, int)>();
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        for (int i = 0; EnumDisplaySettings(device, i, ref dm); i++) list.Add((dm.dmPelsWidth, dm.dmPelsHeight));
        return list.Distinct().ToList();
    }

    /// <summary>
    /// Gives the extra display a phone-friendly size if it has an odd one (a virtual display
    /// starts at 800×600). Only ever that display; the laptop's own screen is never touched.
    /// </summary>
    public static Display? PrepareTarget()
    {
        var t = ExtendAndFind();
        if (t == null || t.Device.Length == 0) return t;
        var size = PickSize(t.Bounds.Width, t.Bounds.Height, SizesOf(t.Device));
        if (size == null) return t;
        var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
        if (!EnumDisplaySettings(t.Device, -1, ref dm)) return t; // ENUM_CURRENT_SETTINGS
        dm.dmPelsWidth = size.Value.W;
        dm.dmPelsHeight = size.Value.H;
        dm.dmFields = 0x80000 | 0x100000; // DM_PELSWIDTH | DM_PELSHEIGHT
        int r = ChangeDisplaySettingsEx(t.Device, ref dm, IntPtr.Zero, 0x01, IntPtr.Zero); // CDS_UPDATEREGISTRY
        if (r != 0) return t;
        Thread.Sleep(400); // Windows moves things around; let it settle
        return FindTarget() ?? t;
    }

    // ------------------------------------------------------------ streaming

    /// <summary>Connects to the phone's viewer and streams until stopped or the phone goes away.</summary>
    public async Task RunAsync(string phoneIp, int port, Display target)
    {
        _bounds = target.Bounds;
        Running = true;
        // you may move the extra display (Arrange displays), resize it, or plug in a monitor
        // while it's on the phone: follow it, rather than send the wrong part of the desktop
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaysChanged;
        try
        {
            // small on purpose: a big buffer lets seconds of old pictures pile up behind a Wi-Fi
            // hiccup, which the phone then plays late (lag that comes and goes). With a small one
            // the sender waits instead, and the next picture it grabs is the screen as it is now.
            using var tcp = new TcpClient { NoDelay = true, SendBufferSize = 128 * 1024 };
            _tcp = tcp;
            await StreamDoor.ConnectAsync(tcp, phoneIp, port, _stop.Token);
            var net = tcp.GetStream();
            Status?.Invoke("On your phone: " + target.Name + ", " + target.Bounds.Width + "×" + target.Bounds.Height);

            // what's opened from the phone appears on the phone (Windows would put it on the main screen)
            _ = Task.Factory.StartNew(Follow, _stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            // capture on a thread of its own (no awaits inside), aware of each monitor's real pixels
            await Task.Factory.StartNew(() => { if (Video) PumpVideo(net); else Pump(net); }, _stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            Status?.Invoke(_why ?? (_stop.IsCancellationRequested ? "Stopped." : "The phone closed the second screen."));
        }
        catch (StreamDoor.Closed ex) { Problem = ex.Message; Status?.Invoke(ex.Message); }
        catch (Exception ex)
        {
            Diag.Log("second screen: " + ex);
            Status?.Invoke("Second screen stopped: " + ErrorText.Plain(ex));
        }
        finally
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaysChanged;
            Running = false;
            Ended?.Invoke();
        }
    }

    void OnDisplaysChanged(object? sender, EventArgs e)
    {
        try
        {
            var t = FindTargetAnyway();
            if (t == null)
            {
                _why = "The extra display was switched off in Windows, so the second screen stopped.";
                Status?.Invoke(_why);
                Stop();
                return;
            }
            if (t.Bounds != _bounds) Diag.Log("second screen: the display moved or changed size, following it");
            _bounds = t.Bounds;
        }
        catch { }
    }

    void Pump(NetworkStream net)
    {
        using var _ = PerMonitorDpi();
        var jpeg = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var opts = new EncoderParameters(1);
        opts.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, JpegQuality);
        byte[]? last = null;
        var lastSent = DateTime.MinValue;
        var clock = System.Diagnostics.Stopwatch.StartNew();

        while (!_stop.IsCancellationRequested)
        {
            long started = clock.ElapsedMilliseconds;
            var b = _bounds;
            byte[] frame;
            using (var shot = new Bitmap(b.Width, b.Height, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(shot))
                {
                    g.CopyFromScreen(b.Left, b.Top, 0, 0, b.Size, CopyPixelOperation.SourceCopy);
                    DrawCursor(g, b);
                }
                using var ms = new MemoryStream();
                if (b.Width > MaxWidth)
                {
                    int h = (int)Math.Round(b.Height * (double)MaxWidth / b.Width);
                    using var small = new Bitmap(shot, MaxWidth, h);
                    small.Save(ms, jpeg, opts);
                }
                else shot.Save(ms, jpeg, opts);
                frame = ms.ToArray();
            }

            // an unchanged screen isn't sent again, except now and then so the phone knows we're here
            bool same = last != null && frame.AsSpan().SequenceEqual(last);
            if (!same || DateTime.UtcNow - lastSent > TimeSpan.FromSeconds(2))
            {
                Send(net, frame);
                last = frame;
                lastSent = DateTime.UtcNow;
            }

            int wait = FrameMs - (int)(clock.ElapsedMilliseconds - started);
            if (wait > 0) _stop.Token.WaitHandle.WaitOne(wait);
        }
    }

    /// <summary>
    /// Video: the display grabbed into one reused buffer, compared with the last picture (a
    /// still screen costs almost nothing), and only changes encoded and sent.
    /// </summary>
    void PumpVideo(NetworkStream net)
    {
        DesktopDup? dup = null;
        try { PumpVideo(net, ref dup); }
        finally { dup?.Dispose(); } // however it ends: Windows gives a display's quick grab out only once
    }

    void PumpVideo(NetworkStream net, ref DesktopDup? dup)
    {
        using var _ = PerMonitorDpi();
        var b = _bounds;
        // wider than the phone can use: scaled down while grabbing
        int w = b.Width, h = b.Height;
        if (w > MaxWidth) { h = (int)Math.Round(h * (double)MaxWidth / w); w = MaxWidth; }
        (w, h) = H264Encoder.Fit(w, h);
        using var grab = new ScreenGrab(w, h);
        // straight from the graphics card when it can (same size, no scaling), else copied out on a timer
        int dupFailures = 0, dupGood = 0;
        if (w == b.Width && h == b.Height)
            try { dup = new DesktopDup(b); }
            catch (Exception ex) { Diag.Log("second screen: the quick grab isn't available here (" + ex.Message + "), using the steady one"); }
        using var enc = new H264Encoder(w, h, dup != null ? 60 : VideoFps, Math.Clamp(w * h * 8, 2_000_000, 16_000_000));
        Diag.Log("second screen: " + w + "x" + h + (dup != null ? ", straight from the graphics card, up to 60 a second" : ", up to " + VideoFps + " a second"));
        var last = new byte[w * h * 4];
        bool first = true;
        var lastSent = DateTime.UtcNow;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long sent = 0, frames = 0, spent = 0, lastChange = 0, lastFrameAt = -1000;

        long dupRetryAt = 0;
        int blackDup = 0;
        int owed = 0; // how often the still picture goes out once more, to sharpen it
        bool dupBlack = false;
        while (!_stop.IsCancellationRequested)
        {
            long started = clock.ElapsedMilliseconds;
            var nb = _bounds;
            if (nb != b)
            {
                // moved: grab from its new place
                if (nb.Size != b.Size)
                {
                    // the phone's player was set up for the old size: start again cleanly
                    Diag.Log("second screen: new size " + nb.Width + "x" + nb.Height);
                    _why = "The extra display's size changed in Windows. Press Extend to phone again to use the new size.";
                    Status?.Invoke(_why);
                    Stop();
                    return;
                }
                b = nb;
                dup?.Dispose(); dup = null; dupFailures = 0;
                if (w == b.Width && h == b.Height) try { dup = new DesktopDup(b); } catch { }
            }
            // a lock screen or UAC prompt knocked the quick grab out: try it again now and then
            if (dup == null && !dupBlack && w == b.Width && h == b.Height && started >= dupRetryAt && dupRetryAt > 0)
            {
                try { dup = new DesktopDup(b); dupFailures = 0; Diag.Log("second screen: the quick grab is back"); } catch { }
                dupRetryAt = started + 5000;
            }
            bool got;
            if (dup != null)
            {
                // waits for the display to change (the pointer moving counts): no polling
                bool sharpening = owed > 0 && started - lastChange >= StillMs;
                int hr = dup.Next(first ? 500 : sharpening ? 16 : 100, grab); // a still display can take a moment to hand over its first picture
                if (hr == 0)
                {
                    got = true;
                    if (++dupGood > 200) dupFailures = 0; // it has worked for a while: forget earlier trouble
                    // some setups (a VM, Remote Desktop, some drivers) hand over black pictures of a
                    // virtual display. Black for a while? Compare with the steady grab, and if that
                    // one shows something, use it from now on.
                    if (IsBlack(grab.Pixels)) blackDup++; else blackDup = 0;
                    if (blackDup == 1 || blackDup == 30) // the first black one, and again if it stays black
                    {
                        grab.Grab(b);
                        if (!IsBlack(grab.Pixels))
                        {
                            Diag.Log("second screen: the quick grab only gives black pictures here, using the steady one");
                            dup.Dispose(); dup = null; dupRetryAt = 0; dupBlack = true;
                        }
                    }
                }
                else if (hr == DesktopDup.Timeout && !first) got = false;
                else if (hr == DesktopDup.NotPlain)
                {
                    Diag.Log("second screen: the quick grab can't take this display's colours (HDR), using the steady one");
                    dup.Dispose(); dup = null; dupRetryAt = 0; dupBlack = true;
                    continue;
                }
                else
                {
                    // the lock screen, a resize, a full-screen game: start the duplication again, or fall back
                    dup.Dispose(); dup = null;
                    dupGood = 0;
                    if (++dupFailures <= 5)
                    {
                        _stop.Token.WaitHandle.WaitOne(300);
                        try { dup = new DesktopDup(b); } catch { }
                    }
                    if (dup == null) { Diag.Log("second screen: the quick grab stopped (0x" + hr.ToString("X8") + "), using the steady one"); dupRetryAt = clock.ElapsedMilliseconds + 5000; }
                    continue;
                }
                if (got) DrawCursorOn(grab.Dc, b, w, h);
            }
            else
            {
                grab.Grab(b);
                DrawCursorOn(grab.Dc, b, w, h);
                got = true;
            }

            bool changed = got && (first || !grab.Pixels.SequenceEqual(last));
            bool again = !changed && !first && owed > 0 && clock.ElapsedMilliseconds - lastChange >= StillMs;
            if (changed) owed = Math.Max(owed, Repeats(grab.Pixels, last, grab.Stride));
            if (changed || again)
            {
                if (changed) grab.Pixels.CopyTo(last); else owed--;
                var au = enc.Encode(grab.Bits, grab.Stride);
                if (au.Length > 0) { Send(net, 1, au); sent += au.Length; frames++; lastSent = DateTime.UtcNow; }
                first = false;
                if (changed) lastChange = clock.ElapsedMilliseconds;
            }
            else if (DateTime.UtcNow - lastSent > TimeSpan.FromSeconds(2))
            {
                Send(net, 0, Array.Empty<byte>()); // still here, nothing changed
                lastSent = DateTime.UtcNow;
            }
            spent += clock.ElapsedMilliseconds - started;
            if (frames > 0 && frames % 300 == 0 && changed)
                Diag.Log($"second screen: {frames} pictures, {sent / frames / 1024} KB each, {spent / Math.Max(1, frames)} ms of work a picture");

            long now = clock.ElapsedMilliseconds;
            if (dup != null)
            {
                // at most 60 a second: a burst of changes doesn't flood the Wi-Fi
                if (changed) { int gap = 16 - (int)(now - lastFrameAt); lastFrameAt = now; if (gap > 0) _stop.Token.WaitHandle.WaitOne(gap); }
                continue;
            }
            // the steady way: still for a second and nobody touching it, look ten times a second instead of thirty
            bool quiet = now - lastChange > 1000 && Environment.TickCount64 - Interlocked.Read(ref _touchedAt) > 1000;
            int wait = (quiet ? 100 : 1000 / VideoFps) - (int)(now - started);
            if (wait > 0) _stop.Token.WaitHandle.WaitOne(wait);
        }
    }

    const int StillMs = 90;

    /// <summary>
    /// A big change (scrolling, another window) doesn't fit in one picture: the encoder sends it blurred and sharpens it
    /// with the pictures after it. When nothing moves any more there are none, and text stayed blurred. So the still
    /// picture goes out again: for about a second after a big change, a few times after a small one (a blinking cursor).
    /// </summary>
    internal static int Repeats(ReadOnlySpan<byte> now, ReadOnlySpan<byte> last, int stride)
    {
        int rows = now.Length / stride, changed = 0;
        for (int y = 0; y < rows; y++)
            if (!now.Slice(y * stride, stride).SequenceEqual(last.Slice(y * stride, stride))) changed++;
        return changed * 20 > rows ? 60 : 4;
    }

    /// <summary>True when every sampled pixel is black (a picture the quick grab got wrong, or a truly black screen).</summary>
    static bool IsBlack(ReadOnlySpan<byte> px)
    {
        int step = Math.Max(4, (px.Length / 2000) & ~3);
        for (int i = 0; i + 2 < px.Length; i += step)
            if (px[i] > 8 || px[i + 1] > 8 || px[i + 2] > 8) return false;
        return true;
    }

    long _touchedAt;
    long _expectUntil;

    /// <summary>A new window in the next while is the phone's: an app opened from its Apps, or a tap on its screen.</summary>
    public void Expect(TimeSpan forHowLong)
    {
        long until = Environment.TickCount64 + (long)forHowLong.TotalMilliseconds;
        long was;
        do { was = Interlocked.Read(ref _expectUntil); if (was >= until) return; }
        while (Interlocked.CompareExchange(ref _expectUntil, until, was) != was);
    }

    /// <summary>
    /// Watches for new app windows. One that opens while the phone is expecting it (just after
    /// a tap there, or an app opened from it) and lands on another screen is moved onto the
    /// phone's, the way a window opens on the monitor you started it from.
    /// </summary>
    void Follow()
    {
        var known = new HashSet<long>();
        try { foreach (var w in ListWindows(_bounds)) known.Add(w.Id); } catch { }
        while (!_stop.IsCancellationRequested)
        {
            _stop.Token.WaitHandle.WaitOne(250);
            try
            {
                var now = ListWindows(_bounds);
                bool expecting = Environment.TickCount64 < Interlocked.Read(ref _expectUntil);
                foreach (var w in now)
                {
                    if (!known.Add(w.Id) || w.OnPhone || !expecting) continue;
                    if (string.Equals(w.Exe, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue; // Nyx's own window stays put
                    if (MoveWindow(w.Id, _bounds, toPhone: true)) Diag.Log("second screen: moved a window opened from the phone onto it");
                }
                known.IntersectWith(now.Select(w => w.Id));
            }
            catch (Exception ex) { Diag.Log("second screen: follow: " + ex.Message); }
        }
    }

    void Send(NetworkStream net, byte kind, byte[] data)
    {
        var plain = new byte[1 + data.Length];
        plain[0] = kind;
        data.CopyTo(plain, 1);
        Send(net, plain);
    }

    void Send(NetworkStream net, byte[] plain)
    {
        byte[] sealedFrame = Seal(_key, Interlocked.Increment(ref _counter), plain);
        var len = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(len, sealedFrame.Length);
        net.Write(len);
        net.Write(sealedFrame);
    }

    /// <summary>nonce (4 zero bytes + 8-byte counter) ‖ ciphertext ‖ tag. A counter never repeats under one key.</summary>
    public static byte[] Seal(byte[] key, long counter, byte[] plain)
    {
        var nonce = new byte[12];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4), counter);
        var output = new byte[12 + plain.Length + 16];
        nonce.CopyTo(output, 0);
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(nonce, plain, output.AsSpan(12, plain.Length), output.AsSpan(12 + plain.Length, 16));
        return output;
    }

    TcpClient? _tcp;
    volatile bool _mouseDown;

    public void Stop()
    {
        try { LiftAll(); } catch { }
        if (_mouseDown) { _mouseDown = false; try { Mouse(MOUSEEVENTF_LEFTUP); GoHome(); } catch { } } // the link died mid-press
        if (!_stop.IsCancellationRequested) _stop.Cancel();
        try { _tcp?.Close(); } catch { } // unblocks a write the phone stopped reading
        Running = false;
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------ touch

    /// <summary>A point given as 0..1 across the phone's picture, as a pixel on the display.</summary>
    public static Point Map(Rectangle bounds, double x, double y)
    {
        x = double.IsFinite(x) ? Math.Clamp(x, 0, 1) : 0.5;
        y = double.IsFinite(y) ? Math.Clamp(y, 0, 1) : 0.5;
        return new Point(bounds.Left + (int)Math.Round(x * (bounds.Width - 1)),
                         bounds.Top + (int)Math.Round(y * (bounds.Height - 1)));
    }

    /// <summary>
    /// A touch from the phone: "down"/"move"/"up" (a drag), "click", "right" (long press)
    /// or "scroll" (two fingers; <paramref name="amount"/> is up/down in screen heights).
    /// Only while a session runs, and only ever on the extra display.
    /// </summary>
    public void Touch(string action, double x, double y, double amount)
    {
        if (!Running) return;
        Interlocked.Exchange(ref _touchedAt, Environment.TickCount64);
        using var _ = PerMonitorDpi();
        var p = Map(_bounds, x, y);
        // Windows has one mouse pointer. A touch borrows it for a moment, then it goes back to
        // where it was on the laptop, so the laptop stays usable while the phone is in use.
        if (_home == null && action is "down" or "click" or "right" or "scroll" or "move")
            _home = GetCursorPos(out var was) ? new Point(was.X, was.Y) : null;
        switch (action)
        {
            case "move": SetCursorPos(p.X, p.Y); break;
            case "down": SetCursorPos(p.X, p.Y); _mouseDown = true; Mouse(MOUSEEVENTF_LEFTDOWN); break;
            case "up": SetCursorPos(p.X, p.Y); Mouse(MOUSEEVENTF_LEFTUP); _mouseDown = false; GoHome(); break;
            case "click": SetCursorPos(p.X, p.Y); Mouse(MOUSEEVENTF_LEFTDOWN); Mouse(MOUSEEVENTF_LEFTUP); GoHome(); break;
            case "right": SetCursorPos(p.X, p.Y); Mouse(MOUSEEVENTF_RIGHTDOWN); Mouse(MOUSEEVENTF_RIGHTUP); GoHome(); break;
            case "scroll":
                SetCursorPos(p.X, p.Y);
                if (double.IsFinite(amount))
                    Mouse(MOUSEEVENTF_WHEEL, (int)Math.Clamp(amount * 1200, -2400, 2400));
                GoHome();
                break;
        }
    }

    Point? _home;

    // ------------------------------------------------------------ real touch

    static int _touchReady; // 0 unknown, 1 yes, -1 no
    readonly HashSet<int> _down = new();

    /// <summary>Whether Windows accepts touch input from Nyx (it does from Windows 8 on, without a touchscreen).</summary>
    static bool TouchReady()
    {
        if (_touchReady == 0)
        {
            try { _touchReady = InitializeTouchInjection(10, 1 /* TOUCH_FEEDBACK_DEFAULT */) ? 1 : -1; }
            catch { _touchReady = -1; }
        }
        return _touchReady == 1;
    }

    /// <summary>
    /// The phone's fingers as real touch on the extra display, so it behaves like a
    /// touchscreen: swipe scrolls, pinch zooms, long-press right-clicks, and the laptop's own
    /// mouse pointer never moves. <paramref name="action"/> is "down"/"up" for finger
    /// <paramref name="changed"/>, "move", or "cancel"; <paramref name="fingers"/> lists every
    /// finger on the glass as (id, x 0..1, y 0..1).
    /// </summary>
    public void Fingers(string action, int changed, IReadOnlyList<(int Id, double X, double Y)> fingers)
    {
        if (!Running) return;
        Interlocked.Exchange(ref _touchedAt, Environment.TickCount64); // something's about to change: look often
        if (action == "down") Expect(TimeSpan.FromSeconds(4)); // a tap that opens something opens it here
        lock (_down)
        {
            // Windows moves the one mouse pointer to where a touch lands, and leaves it there.
            // Note where the laptop's user had it, and put it back once every finger is up.
            if (action == "down" && _down.Count == 0 && _fingerHome == null)
                using (PerMonitorDpi()) // in real pixels, like the display's bounds: they differ where the scaling does
                    if (GetCursorPos(out var was) && !_bounds.Contains(was.X, was.Y)) _fingerHome = new Point(was.X, was.Y);
            FingersLocked(action, changed, fingers);
            if (_down.Count == 0 && action is "up" or "cancel" && _fingerHome is Point home)
            {
                _fingerHome = null;
                _ = Task.Delay(80).ContinueWith(_ =>
                {
                    lock (_down) if (_down.Count == 0) { using var dpi = PerMonitorDpi(); SetCursorPos(home.X, home.Y); }
                });
            }
        }
    }

    Point? _fingerHome;

    void FingersLocked(string action, int changed, IReadOnlyList<(int Id, double X, double Y)> fingers)
    {
        var valid = fingers.Where(f => f.Id is >= 0 and < 10).GroupBy(f => f.Id).Select(g => g.First()).ToList();
        if (!TouchReady())
        {
            // no touch injection: one finger as the mouse
            if (valid.Count == 0) return;
            var f = valid.FirstOrDefault(v => v.Id == changed);
            if (f == default) f = valid[0];
            Touch(action == "cancel" ? "up" : action, f.X, f.Y, 0);
            return;
        }
        using var _ = PerMonitorDpi();
        var infos = new List<POINTER_TOUCH_INFO>();
        foreach (var f in valid)
        {
            int flags;
            if (action == "cancel") { if (!_down.Contains(f.Id)) continue; flags = PF_UP | PF_CANCELED; }
            else if (action == "down" && f.Id == changed && !_down.Contains(f.Id)) flags = PF_DOWN | PF_INRANGE | PF_INCONTACT;
            else if (action == "up" && f.Id == changed) { if (!_down.Contains(f.Id)) continue; flags = PF_UP; }
            else if (_down.Contains(f.Id)) flags = PF_UPDATE | PF_INRANGE | PF_INCONTACT;
            else continue; // a finger Windows hasn't seen go down
            infos.Add(Contact(f.Id, Map(_bounds, f.X, f.Y), flags));
        }
        if (infos.Count == 0) return;
        if (InjectTouchInput((uint)infos.Count, infos.ToArray()))
            foreach (var i in infos)
            {
                if ((i.pointerInfo.pointerFlags & PF_DOWN) != 0) _down.Add((int)i.pointerInfo.pointerId);
                if ((i.pointerInfo.pointerFlags & PF_UP) != 0) _down.Remove((int)i.pointerInfo.pointerId);
            }
        else if (action is "up" or "cancel") _down.Clear(); // never leave a finger stuck down
    }

    /// <summary>Lifts any finger still down (the session ended mid-touch).</summary>
    void LiftAll()
    {
        lock (_down) LiftAllLocked();
    }

    void LiftAllLocked()
    {
        if (_down.Count == 0 || _touchReady != 1) return;
        using var _ = PerMonitorDpi();
        var infos = _down.Select(id => Contact(id, new Point(_bounds.Left + 1, _bounds.Top + 1), PF_UP | PF_CANCELED)).ToArray();
        try { InjectTouchInput((uint)infos.Length, infos); } catch { }
        _down.Clear();
    }

    static POINTER_TOUCH_INFO Contact(int id, Point p, int flags) => new()
    {
        pointerInfo = new POINTER_INFO
        {
            pointerType = 2, // PT_TOUCH
            pointerId = (uint)id,
            pointerFlags = flags,
            ptPixelLocation = new POINT { X = p.X, Y = p.Y }
        },
        touchMask = 0x7, // contact area, orientation, pressure: some apps ignore touch without them
        rcContact = new RECT { Left = p.X - 2, Top = p.Y - 2, Right = p.X + 2, Bottom = p.Y + 2 },
        orientation = 90,
        pressure = 32000
    };

    const int PF_INRANGE = 0x2, PF_INCONTACT = 0x4, PF_CANCELED = 0x8000, PF_DOWN = 0x10000, PF_UPDATE = 0x20000, PF_UP = 0x40000;

    [StructLayout(LayoutKind.Sequential)]
    struct POINTER_INFO
    {
        public int pointerType; public uint pointerId, frameId; public int pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public POINT ptPixelLocation, ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw;
        public uint dwTime, historyCount; public int InputData; public uint dwKeyStates;
        public ulong PerformanceCount; public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public int touchFlags, touchMask;
        public RECT rcContact, rcContactRaw;
        public uint orientation, pressure;
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool InitializeTouchInjection(uint maxCount, uint mode);
    [DllImport("user32.dll", SetLastError = true)] static extern bool InjectTouchInput(uint count, [In] POINTER_TOUCH_INFO[] contacts);

    /// <summary>The pointer back where the laptop's user left it (unless they had it on the phone's screen themselves).</summary>
    void GoHome()
    {
        if (_home is Point h && !_bounds.Contains(h))
        {
            Thread.Sleep(30); // let the click land before the pointer leaves
            SetCursorPos(h.X, h.Y);
        }
        _home = null;
    }

    // ------------------------------------------------------------ cleaning up

    /// <summary>
    /// After a session: windows on the phone's display come back to the main screen, the
    /// pointer too, and a virtual display (one Nyx extended onto) is switched off again so
    /// nothing can get lost on a screen nobody can see. A real monitor is never touched.
    /// </summary>
    public static void Tidy(Display target)
    {
        try
        {
            using var dpi = PerMonitorDpi();
            if (Home(target.Device) is not { } home) return; // the only screen there is (the lid is closed, say): it stays
            // made the main display in Windows' settings: Windows doesn't switch that one off, so another is first
            if (System.Windows.Forms.Screen.PrimaryScreen?.DeviceName == target.Device && MakeMain(home.DeviceName))
            {
                Thread.Sleep(400);
                target = FindTarget() ?? target;
                home = Home(target.Device) ?? home;
            }
            // a program that hangs also holds up whoever moves its window: that mustn't keep the display on
            bool late = false; // then Windows has moved them itself, and you may have put them elsewhere since
            var moving = Task.Run(() =>
            {
                using var _ = PerMonitorDpi();
                foreach (var w in ListWindows(target.Bounds).Where(w => w.OnPhone))
                {
                    var others = Companions(new IntPtr(w.Id), target.Bounds, toPhone: false);
                    if (Volatile.Read(ref late)) return;
                    MoveWindowBack(w.Id, home.WorkingArea);
                    foreach (var o in others) if (!Volatile.Read(ref late)) Place(o, home.WorkingArea);
                }
            });
            try
            {
                if (!moving.Wait(4000)) { Volatile.Write(ref late, true); Diag.Log("second screen: a window is slow to come back, going on without it"); }
            }
            catch (AggregateException) { }
            if (GetCursorPos(out var c) && target.Bounds.Contains(c.X, c.Y))
                SetCursorPos(home.Bounds.Left + home.Bounds.Width / 2, home.Bounds.Top + home.Bounds.Height / 2);
            // switch off just the virtual display: "PC screen only" would also blank a real
            // monitor someone works on (or the only screen with the lid closed)
            if (IsVirtual(target.Device) && !Detach(target.Device) && System.Windows.Forms.Screen.AllScreens.Length == 2
                && System.Windows.Forms.Screen.PrimaryScreen?.DeviceName != target.Device)
                RunDisplaySwitch("/internal"); // the old way, only if that failed and the virtual one is the only other
            DisplayLayout.PutBack();
        }
        catch { }
    }

    /// <summary>Where things from the phone's display go: the main screen, or if that's the phone's, a real one beside it.</summary>
    static System.Windows.Forms.Screen? Home(string phone)
    {
        if (System.Windows.Forms.Screen.PrimaryScreen is { } main && main.DeviceName != phone) return main;
        var others = System.Windows.Forms.Screen.AllScreens.Where(s => s.DeviceName != phone).ToList();
        return others.FirstOrDefault(s => !IsVirtual(s.DeviceName)) ?? others.FirstOrDefault();
    }

    /// <summary>Makes a screen Windows' main one. The main one is always at 0,0, so all the others move along.</summary>
    static bool MakeMain(string device)
    {
        var all = System.Windows.Forms.Screen.AllScreens.OrderByDescending(s => s.DeviceName == device).ToList();
        var to = all[0].Bounds.Location;
        foreach (var s in all)
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (!EnumDisplaySettings(s.DeviceName, -1, ref dm)) return false; // ENUM_CURRENT_SETTINGS
            dm.dmFields = 0x20; // DM_POSITION
            dm.dmPositionX -= to.X; dm.dmPositionY -= to.Y;
            int flags = 0x01 | 0x10000000 | (s.DeviceName == device ? 0x10 : 0); // CDS_UPDATEREGISTRY | CDS_NORESET | CDS_SET_PRIMARY
            if (ChangeDisplaySettingsEx(s.DeviceName, ref dm, IntPtr.Zero, flags, IntPtr.Zero) != 0) return false;
        }
        int r = ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero); // apply
        Diag.Log("second screen: the laptop's own screen is the main one again (" + r + ")");
        return r == 0;
    }

    static void MoveWindowBack(long id, Rectangle d)
    {
        var h = new IntPtr(id);
        if (!IsWindow(h)) return;
        bool wasMax = IsZoomed(h);
        ShowWindow(h, 9);
        GetWindowRect(h, out var r);
        int w = Math.Min(r.Right - r.Left, d.Width), hgt = Math.Min(r.Bottom - r.Top, d.Height);
        SetWindowPos(h, IntPtr.Zero, d.Left + (d.Width - w) / 2, d.Top + (d.Height - hgt) / 2, w, hgt, 0x0014 /* NOZORDER|NOACTIVATE */);
        if (wasMax) ShowWindow(h, 3);
    }

    /// <summary>
    /// Takes one display out of the desktop (Windows' way: give it no size), leaving every other
    /// screen exactly as it was. True when Windows took it.
    /// </summary>
    public static bool Detach(string device)
    {
        try
        {
            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>(), dmDeviceName = device };
            dm.dmFields = 0x20 | 0x80000 | 0x100000; // DM_POSITION | DM_PELSWIDTH | DM_PELSHEIGHT
            dm.dmPelsWidth = 0; dm.dmPelsHeight = 0; dm.dmPositionX = 0; dm.dmPositionY = 0;
            int r = ChangeDisplaySettingsEx(device, ref dm, IntPtr.Zero, 0x01 | 0x10000000, IntPtr.Zero); // CDS_UPDATEREGISTRY | CDS_NORESET
            if (r != 0) return false;
            r = ChangeDisplaySettingsEx(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero); // apply
            Thread.Sleep(400);
            bool gone = !System.Windows.Forms.Screen.AllScreens.Any(s => s.DeviceName == device);
            Diag.Log("second screen: virtual display " + (gone ? "switched off" : "still on (" + r + ")"));
            return gone;
        }
        catch { return false; }
    }

    /// <summary>A display from a virtual display driver (Virtual Display Driver's monitor id is MTT1337).</summary>
    public static bool IsVirtual(string device)
    {
        if (device.Length == 0) return false;
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(device, i, ref dd, 0); i++)
            if (dd.DeviceID.Contains("MTT1337", StringComparison.OrdinalIgnoreCase)) return true;
        return Adapters().Any(a => a.Device == device && IsVirtualName(a.Name));
    }

    /// <summary>A display adapter that only exists in software, by its name.</summary>
    public static bool IsVirtualName(string adapter) =>
        adapter.Contains("Virtual Display", StringComparison.OrdinalIgnoreCase) ||
        adapter.Contains("IddSampleDriver", StringComparison.OrdinalIgnoreCase);

    /// <summary>The virtual display's driver is here, even while Windows has the display switched off.</summary>
    public static bool HasDriver() => Adapters().Any(a => IsVirtualName(a.Name));

    static List<(string Device, string Name)> Adapters()
    {
        var list = new List<(string, string)>();
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++) list.Add((dd.DeviceName, dd.DeviceString));
        return list;
    }

    static void RunDisplaySwitch(string arg)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "DisplaySwitch.exe"), arg)
            { UseShellExecute = false, CreateNoWindow = true });
        p?.WaitForExit(5000);
    }

    // ------------------------------------------------------------ windows

    public sealed record WindowItem(long Id, string Title, bool OnPhone, string Exe = "");

    /// <summary>
    /// The laptop's open app windows (what Alt+Tab shows), and whether each sits on the
    /// phone's display. Each id is only good until the next list.
    /// </summary>
    public static List<WindowItem> ListWindows(Rectangle phone)
    {
        using var _ = PerMonitorDpi();
        var list = new List<WindowItem>();
        uint self = (uint)Environment.ProcessId;
        // Windows calls this directly: an error escaping it would end Nyx outright, so it's guarded
        EnumWindows((h, _) => { try { return Visit(h); } catch { return true; } }, IntPtr.Zero);
        return list.Take(40).ToList();

        bool Visit(IntPtr h)
        {
            if (!IsWindowVisible(h) || GetWindow(h, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            long ex = GetWindowLongPtr(h, -20).ToInt64(); // GWL_EXSTYLE
            if ((ex & 0x80) != 0) return true;            // WS_EX_TOOLWINDOW
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return true;
            int n = GetWindowTextLength(h);
            if (n == 0) return true;
            var sb = new System.Text.StringBuilder(n + 1);
            GetWindowText(h, sb, sb.Capacity);
            string title = sb.ToString();
            if (title == "Program Manager") return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self && title != "Nyx") return true; // Nyx's own pop-ups
            GetWindowRect(h, out var r);
            var centre = new Point((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
            list.Add(new WindowItem(h.ToInt64(), title.Length > 80 ? title[..80] + "…" : title, phone.Contains(centre), ExeOf(pid)));
            return true;
        }
    }

    /// <summary>Where a process's program file is ("" if Windows won't say, as for some system processes).</summary>
    internal static string ExeOf(uint pid)
    {
        IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int n = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    /// <summary>Moves a window onto the phone's display (or back to the main screen) and maximises it there.</summary>
    public static bool MoveWindow(long id, Rectangle phone, bool toPhone)
    {
        using var _ = PerMonitorDpi();
        var h = new IntPtr(id);
        if (!IsWindow(h)) return false;
        Rectangle dest = phone;
        if (!toPhone)
        {
            var main = System.Windows.Forms.Screen.PrimaryScreen;
            if (main == null) return false;
            dest = main.WorkingArea;
        }
        var others = Companions(h, phone, toPhone);
        ShowWindow(h, 9);  // SW_RESTORE: a maximised window can't be moved
        GetWindowRect(h, out var r);
        int w = Math.Min(r.Right - r.Left, dest.Width), hgt = Math.Min(r.Bottom - r.Top, dest.Height);
        SetWindowPos(h, IntPtr.Zero, dest.Left + (dest.Width - w) / 2, dest.Top + (dest.Height - hgt) / 2, w, hgt, 0x0004 /* NOZORDER */);
        ShowWindow(h, 3);  // SW_MAXIMIZE, on the display it now sits on
        foreach (var o in others) Place(o, dest);
        SetForegroundWindow(h);
        // a window of a program run as administrator doesn't take orders from Nyx
        return OnDisplay(h, phone) == toPhone && !others.Any(o => IsWindow(o) && OnDisplay(o, phone) != toPhone);
    }

    /// <summary>The phone's Windows button: a window over to the phone, or back to the laptop. False when it wouldn't go.</summary>
    public bool Carry(long id, bool toPhone)
    {
        // sent back: what that app opens next belongs on the laptop too, so a tap just before doesn't count
        if (!toPhone) Interlocked.Exchange(ref _expectUntil, 0);
        if (MoveWindow(id, _bounds, toPhone)) return true;
        Thread.Sleep(300); // a busy app can be slow to follow: once more
        bool ok = MoveWindow(id, _bounds, toPhone);
        if (!ok) Diag.Log("second screen: a window wouldn't go " + (toPhone ? "to the phone" : "back to the laptop"));
        return ok;
    }

    /// <summary>
    /// What has to travel with a window: its dialogs, which Windows doesn't move along with it.
    /// On the way back also the app's small windows the phone's list doesn't show (a mini player,
    /// a tool palette): left behind, there'd be no way to send them.
    /// </summary>
    static List<IntPtr> Companions(IntPtr main, Rectangle phone, bool toPhone)
    {
        var found = new List<IntPtr>();
        GetWindowThreadProcessId(main, out uint app);
        GetWindowThreadProcessId(GetShellWindow(), out uint shell); // its taskbar and desktop stay where they are
        bool wholeApp = !toPhone && app != shell && app != (uint)Environment.ProcessId;
        EnumWindows((h, _) => { try { if (Goes(h)) found.Add(h); } catch { } return true; }, IntPtr.Zero);
        return found;

        bool Goes(IntPtr h)
        {
            if (h == main || !IsWindowVisible(h) || OnDisplay(h, phone) == toPhone) return false;
            if (DwmGetWindowAttribute(h, 14 /* DWMWA_CLOAKED */, out int cloaked, 4) == 0 && cloaked != 0) return false;
            GetWindowRect(h, out var r);
            if (r.Right - r.Left < 40 || r.Bottom - r.Top < 40) return false;
            var owner = GetWindow(h, 4 /* GW_OWNER */);
            for (int i = 0; i < 8 && owner != IntPtr.Zero; i++, owner = GetWindow(owner, 4)) if (owner == main) return true;
            if (!wholeApp || GetWindow(h, 4) != IntPtr.Zero) return false;
            GetWindowThreadProcessId(h, out uint pid);
            bool listed = (GetWindowLongPtr(h, -20).ToInt64() & 0x80) == 0 && GetWindowTextLength(h) > 0;
            return pid == app && !listed;
        }
    }

    static bool OnDisplay(IntPtr h, Rectangle display)
    {
        GetWindowRect(h, out var r);
        return display.Contains((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
    }

    /// <summary>Puts a dialog or small window in the middle of a display, its size kept where it fits.</summary>
    static void Place(IntPtr h, Rectangle d)
    {
        GetWindowRect(h, out var r);
        int w = Math.Min(r.Right - r.Left, d.Width), hgt = Math.Min(r.Bottom - r.Top, d.Height);
        SetWindowPos(h, IntPtr.Zero, d.Left + (d.Width - w) / 2, d.Top + (d.Height - hgt) / 2, w, hgt, 0x0014 /* NOZORDER|NOACTIVATE */);
    }

    /// <summary>Asks Windows to extend the desktop again (it falls back to one screen after sleep or a restart).</summary>
    public static Display? ExtendAndFind()
    {
        var t = FindTarget();
        if (t != null) return t;
        if (!Adapters().Any(a => IsVirtualName(a.Name))) return null; // nothing to extend onto: leave real monitors as they are
        DisplayLayout.Remember(); // Windows extends onto everything, also onto a projector that showed the same as this screen
        try { RunDisplaySwitch("/extend"); }
        catch { return null; }
        for (int i = 0; i < 10 && t == null; i++) { Thread.Sleep(400); t = FindTarget(); }
        DisplayLayout.Extended();
        return t;
    }

    // ------------------------------------------------------------ Win32

    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, System.Text.StringBuilder s, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE dd, uint flags);

    /// <summary>The pointer, when it shows on this display: where on it, and which spot of its picture points there.</summary>
    static (IntPtr Icon, int X, int Y, int SpotX, int SpotY)? PointerOn(Rectangle b)
    {
        var ci = new CURSORINFO { cbSize = Marshal.SizeOf<CURSORINFO>() };
        if (!GetCursorInfo(ref ci) || (ci.flags & 1) == 0) return null;
        if (!b.Contains(ci.ptScreenPos.X, ci.ptScreenPos.Y)) return null;
        int hx = 0, hy = 0;
        if (GetIconInfo(ci.hCursor, out var ii))
        {
            hx = ii.xHotspot; hy = ii.yHotspot;
            if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
            if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
        }
        return (ci.hCursor, ci.ptScreenPos.X - b.Left, ci.ptScreenPos.Y - b.Top, hx, hy);
    }

    static void DrawCursor(Graphics g, Rectangle b)
    {
        if (PointerOn(b) is not { } p) return;
        var hdc = g.GetHdc();
        try { DrawIconEx(hdc, p.X - p.SpotX, p.Y - p.SpotY, p.Icon, 0, 0, 0, IntPtr.Zero, 3); }
        finally { g.ReleaseHdc(hdc); }
    }

    /// <summary>The same, into the grabbed picture (scaled like it).</summary>
    static void DrawCursorOn(IntPtr dc, Rectangle b, int w, int h)
    {
        if (PointerOn(b) is not { } p) return;
        int x = (int)(p.X * (double)w / b.Width), y = (int)(p.Y * (double)h / b.Height);
        DrawIconEx(dc, x - p.SpotX, y - p.SpotY, p.Icon, 0, 0, 0, IntPtr.Zero, 3);
    }

    static void Mouse(uint flags, int data = 0)
    {
        var input = new INPUT { type = 0, mi = new MOUSEINPUT { dwFlags = flags, mouseData = data } };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    /// <summary>Real pixels on every monitor for the current thread, undone on Dispose.</summary>
    internal static IDisposable PerMonitorDpi()
    {
        IntPtr old = IntPtr.Zero;
        try { old = SetThreadDpiAwarenessContext(new IntPtr(-4)); } catch { } // PER_MONITOR_AWARE_V2
        return new Restore(old);
    }

    sealed class Restore(IntPtr old) : IDisposable
    {
        public void Dispose() { if (old != IntPtr.Zero) try { SetThreadDpiAwarenessContext(old); } catch { } }
    }

    const uint MOUSEEVENTF_LEFTDOWN = 0x02, MOUSEEVENTF_LEFTUP = 0x04,
               MOUSEEVENTF_RIGHTDOWN = 0x08, MOUSEEVENTF_RIGHTUP = 0x10, MOUSEEVENTF_WHEEL = 0x800;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT ptScreenPos; }
    [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy, mouseData; public uint dwFlags, time; public IntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit)] struct INPUT { [FieldOffset(0)] public int type; [FieldOffset(8)] public MOUSEINPUT mi; }

    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO pci);
    [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
    [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr hIcon, int cx, int cy, int step, IntPtr brush, int flags);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string? device, IntPtr dm, IntPtr hwnd, int flags, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsEx(string device, ref DEVMODE dm, IntPtr hwnd, int flags, IntPtr param);
}
