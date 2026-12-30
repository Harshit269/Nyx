using System.IO;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace PhoneBridge;

/// <summary>Small on/off preferences, kept in %APPDATA%\Nyx\prefs.json.</summary>
public static class AppPrefs
{
    static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Nyx", "prefs.json");

    static readonly object Gate = new();

    // read once, then kept: some settings are looked at many times a second
    static JsonObject? _kept;

    static JsonObject Load()
    {
        if (_kept != null) return _kept;
        try { return _kept = File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? new JsonObject() : new JsonObject(); }
        catch (System.Text.Json.JsonException) { return new JsonObject(); } // damaged: the next change puts it aside
        catch { return new JsonObject(); }                                  // busy right now: look again next time
    }

    /// <summary>Changes one setting and keeps the rest. A file that can't be read right now isn't replaced.</summary>
    static void Change(string key, JsonNode value)
    {
        lock (Gate)
            try
            {
                var o = new JsonObject();
                if (File.Exists(FilePath))
                {
                    var text = File.ReadAllText(FilePath);
                    try { o = JsonNode.Parse(text) as JsonObject ?? o; }
                    catch (System.Text.Json.JsonException) { File.Copy(FilePath, FilePath + ".bad", overwrite: true); }
                }
                if (o[key] is { } had && had.ToJsonString() == value.ToJsonString()) return; // nothing new to write
                o[key] = value;
                Sys.WriteWhole(FilePath, o.ToJsonString());
                _kept = o;
            }
            catch (Exception ex) { Diag.Log("settings: couldn't save (" + ex.GetType().Name + ")"); }
    }

    public static bool Get(string key, bool fallback)
    {
        lock (Gate) try { return Load()[key]?.GetValue<bool>() ?? fallback; } catch { return fallback; }
    }

    public static string GetText(string key, string fallback)
    {
        lock (Gate) try { return Load()[key]?.GetValue<string>() ?? fallback; } catch { return fallback; }
    }

    public static void SetText(string key, string value) => Change(key, value);

    public static void Set(string key, bool value) => Change(key, value);

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string TaskId = "NyxStartup";

    static bool Packaged => HandsFree.IsInstalledApp;

    /// <summary>
    /// Whether Nyx starts (minimised) when you sign in to Windows. The installed app uses
    /// Windows' startup task, so it starts as the installed app (call audio needs that);
    /// a copy run from its build folder falls back to the Run key.
    /// </summary>
    public static bool StartWithWindows
    {
        get
        {
            try
            {
                if (Packaged)
                {
                    var state = Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult().State;
                    return state is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
                }
                using var k = Registry.CurrentUser.OpenSubKey(RunKey);
                return k?.GetValue("Nyx") != null;
            }
            catch { return false; }
        }
        set
        {
            try
            {
                if (Packaged)
                {
                    var task = Windows.ApplicationModel.StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();
                    if (value) task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
                    else task.Disable();
                    // an old Run entry from before would start a second, unpackaged copy
                    using var old = Registry.CurrentUser.CreateSubKey(RunKey);
                    old.DeleteValue("Nyx", false);
                    return;
                }
                using var k = Registry.CurrentUser.CreateSubKey(RunKey);
                if (value) k.SetValue("Nyx", "\"" + Environment.ProcessPath + "\" --minimized");
                else k.DeleteValue("Nyx", false);
            }
            catch { }
        }
    }

    /// <summary>
    /// "Start with Windows" follows the exe: after a new download is opened from somewhere else,
    /// Windows would otherwise keep starting the old file, or nothing once it's deleted.
    /// </summary>
    public static void FixStartPath()
    {
        if (!Updates.IsReleaseExe) return;
        // an old download opened again mustn't take sign-in over from the installed copy
        if (!Installer.RunningInstalled && File.Exists(Installer.InstalledExe)) return;
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            var want = "\"" + Environment.ProcessPath + "\" --minimized";
            if (k?.GetValue("Nyx") is string now && now != want) k.SetValue("Nyx", want);
        }
        catch { }
    }

    /// <summary>True when Windows started Nyx at sign-in: open to the tray, not on screen.</summary>
    public static bool StartedAtSignIn
    {
        get
        {
            try
            {
                return Packaged && Windows.ApplicationModel.AppInstance.GetActivatedEventArgs()?.Kind
                    == Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
            }
            catch { return false; }
        }
    }
}
