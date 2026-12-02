using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace PhoneBridge;

/// <summary>
/// Is something being watched or listened to on this laptop? Playing in Windows' media
/// controls, sound coming out, or a full-screen app in front. The walk-away lock waits for
/// all of them: watching a video means no keyboard or mouse for a long time.
/// </summary>
public static class MediaWatcher
{
    static GlobalSystemMediaTransportControlsSessionManager? _mgr;
    static bool _asked;

    /// <summary>Gets Windows' media list ready (it takes a moment the first time).</summary>
    public static async void Prepare()
    {
        if (_asked) return;
        _asked = true;
        try { _mgr = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        catch (Exception ex) { Diag.Log("media watch: " + ex.Message); }
    }

    /// <summary>Why the laptop counts as in use, or null when nothing is going on.</summary>
    public static string? InUse()
    {
        if (Playing()) return "media playing";
        if (SoundOut()) return "sound";
        if (Quiet.FullScreenAppInFront()) return "full screen";
        return null;
    }

    static bool Playing()
    {
        try
        {
            return _mgr != null && _mgr.GetSessions().Any(s =>
                !s.SourceAppUserModelId.Contains("Nyx", StringComparison.OrdinalIgnoreCase) && // the phone's music, shown by Nyx
                s.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
        }
        catch { return false; }
    }

    static bool SoundOut()
    {
        object? en = null, dev = null, meter = null;
        try
        {
            en = new DeviceEnumerator();
            if (((IMMDeviceEnumerator)en).GetDefaultAudioEndpoint(0 /* speakers */, 1 /* multimedia */, out var d) != 0) return false;
            dev = d;
            var iid = typeof(IAudioMeterInformation).GUID;
            if (d.Activate(ref iid, 23, IntPtr.Zero, out meter) != 0) return false;
            return ((IAudioMeterInformation)meter).GetPeakValue(out float peak) == 0 && peak > 0.0005f;
        }
        catch { return false; } // no speakers
        finally
        {
            if (meter != null) Marshal.ReleaseComObject(meter);
            if (dev != null) Marshal.ReleaseComObject(dev);
            if (en != null) Marshal.ReleaseComObject(en);
        }
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr options, [MarshalAs(UnmanagedType.IUnknown)] out object o);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }
}
