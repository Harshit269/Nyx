using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PhoneBridge;

/// <summary>
/// A virtual Xbox 360 or PS4 controller through the ViGEmBus driver, when that's installed (Nyx
/// doesn't install it). Speaks the driver's own interface (ViGEm/km/BusShared.h).
/// </summary>
public sealed class ViGEmPort : IPadPort
{
    public const string DriverPage = "https://github.com/nefarius/ViGEmBus/releases/latest";

    const uint Plugin = 0x801, UnplugTarget = 0x802, CheckVersion = 0x803, WaitReady = 0x804,
        XusbNotify = 0xA01, XusbSubmit = 0xA02, Ds4Submit = 0xA03, Ds4Notify = 0xA04;

    SafeFileHandle? _bus;
    int _serial;
    PadKind _kind;

    /// <summary>Whether the driver is there and speaks the version Nyx knows.</summary>
    public static bool Installed()
    {
        try { using var h = Open(); return h != null; } catch { return false; }
    }

    public string? Plug(PadKind kind, Action<byte, byte> rumble)
    {
        _bus = Open();
        if (_bus == null) return "driver";
        _kind = kind;
        (ushort vid, ushort pid) = kind == PadKind.Ps4 ? ((ushort)0x054C, (ushort)0x05C4) : ((ushort)0x045E, (ushort)0x028E);
        for (int s = 1; s <= 64 && _serial == 0; s++) // the first number no other app's pad has
        {
            var b = new byte[16];
            Put(b, 0, 16); Put(b, 4, s); Put(b, 8, kind == PadKind.Ps4 ? 2 : 0);
            BitConverter.TryWriteBytes(b.AsSpan(12), vid); BitConverter.TryWriteBytes(b.AsSpan(14), pid);
            if (Io(_bus, Plugin, 2, b)) _serial = s;
        }
        if (_serial == 0) return "failed";
        Io(_bus, WaitReady, 2, Head(8), 5000); // older drivers don't know this one
        var bus = _bus;
        int serial = _serial;
        new Thread(() => Listen(bus, serial, kind, rumble)) { IsBackground = true, Name = "nyx-pad-rumble" }.Start();
        return null;
    }

    public bool Submit(PadState s)
    {
        if (_bus == null || _serial == 0) return false;
        var b = Head(20);
        (_kind == PadKind.Ps4 ? s.Ps4() : s.Xbox()).CopyTo(b, 8);
        return Io(_bus, _kind == PadKind.Ps4 ? Ds4Submit : XusbSubmit, 2, b);
    }

    public void Unplug()
    {
        if (_bus != null && _serial != 0) Io(_bus, UnplugTarget, 2, Head(8));
        _serial = 0;
    }

    public void Dispose()
    {
        if (_bus is { IsInvalid: false, IsClosed: false } h) CancelIoEx(h, IntPtr.Zero);
        _bus?.Dispose();
        _bus = null;
    }

    /// <summary>Passes on what the game shakes, until the pad is out.</summary>
    static void Listen(SafeFileHandle bus, int serial, PadKind kind, Action<byte, byte> rumble)
    {
        try
        {
            int last = -1;
            while (true)
            {
                var b = new byte[kind == PadKind.Ps4 ? 16 : 12];
                Put(b, 0, b.Length); Put(b, 4, serial);
                if (!Io(bus, kind == PadKind.Ps4 ? Ds4Notify : XusbNotify, kind == PadKind.Ps4 ? 2u : 3u, b, -1)) break;
                (byte large, byte small) = kind == PadKind.Ps4 ? (b[9], b[8]) : (b[8], b[9]);
                int now = large << 8 | small;
                if (now == last) continue; // only the light changed
                last = now;
                rumble(large, small);
            }
        }
        catch (Exception ex) when (ex is ObjectDisposedException or Win32Exception) { }
        catch (Exception ex) { Diag.Log("pad rumble: " + ex.Message); }
    }

    byte[] Head(int size) { var b = new byte[size]; Put(b, 0, size); Put(b, 4, _serial); return b; }
    static void Put(byte[] b, int at, int v) => BitConverter.TryWriteBytes(b.AsSpan(at), v);

    static SafeFileHandle? Open()
    {
        var g = new Guid("96E42B22-F5E9-42F8-B043-ED0F932F014F");
        if (CM_Get_Device_Interface_List_SizeW(out int n, ref g, IntPtr.Zero, 0) != 0 || n < 2) return null;
        var list = new char[n];
        if (CM_Get_Device_Interface_ListW(ref g, IntPtr.Zero, list, n, 0) != 0) return null;
        foreach (var path in new string(list).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000080, IntPtr.Zero); // overlapped
            if (!h.IsInvalid)
            {
                var v = new byte[8];
                Put(v, 0, 8); Put(v, 4, 1);
                if (Io(h, CheckVersion, 2, v)) return h;
            }
            h.Dispose();
        }
        return null;
    }

    /// <summary>One request, waited for; the answer comes back in the same bytes.</summary>
    static bool Io(SafeFileHandle h, uint function, uint access, byte[] b, int ms = 3000)
    {
        uint code = 0x2Au << 16 | access << 14 | function << 2;
        using var done = new ManualResetEvent(false);
        IntPtr buf = Marshal.AllocHGlobal(b.Length), ov = Marshal.AllocHGlobal(Marshal.SizeOf<NativeOverlapped>());
        try
        {
            Marshal.Copy(b, 0, buf, b.Length);
            Marshal.StructureToPtr(new NativeOverlapped { EventHandle = done.SafeWaitHandle.DangerousGetHandle() }, ov, false);
            if (!DeviceIoControl(h, code, buf, b.Length, buf, b.Length, IntPtr.Zero, ov))
            {
                if (Marshal.GetLastWin32Error() != 997) return false; // not "pending"
                if (!done.WaitOne(ms)) CancelIoEx(h, ov);
            }
            done.WaitOne(); // the buffers stay until Windows is through with them
            if (!GetOverlappedResult(h, ov, out _, false)) return false;
            Marshal.Copy(buf, b, 0, b.Length);
            return true;
        }
        finally { Marshal.FreeHGlobal(ov); Marshal.FreeHGlobal(buf); }
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_List_SizeW(out int len, ref Guid cls, IntPtr id, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Get_Device_Interface_ListW(ref Guid cls, IntPtr id, [Out] char[] buf, int len, int flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr sec, uint how, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr i, int il, IntPtr o, int ol, IntPtr got, IntPtr ov);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetOverlappedResult(SafeFileHandle h, IntPtr ov, out int got, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CancelIoEx(SafeFileHandle h, IntPtr ov);
}
