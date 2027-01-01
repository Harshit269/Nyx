using System.Diagnostics;
using System.IO;
using System.Windows;

namespace PhoneBridge;

/// <summary>The daily look for a newer Nyx, the notice about it, and Update.</summary>
public partial class MainWindow
{
    NyxRelease? _update;
    bool _checkingUpdate, _updating, _updateHidden;

    void InitUpdates()
    {
        UpdatesBox.IsChecked = AppPrefs.Get("updates", true);
        ShowUpdateState();
        if (_demo)
        {
            // "--demo --show-update" shows what the notice looks like
            if (_args.Contains("--show-update"))
            {
                _update = new NyxRelease(new Version(Updates.Current.Major, Updates.Current.Minor + 1, 0), "", "", 1, "");
                ShowUpdateState();
            }
            return;
        }
        if (Updates.IsReleaseExe && Environment.ProcessPath is { } exe) _ = Task.Run(() => Updates.CleanUp(exe));

        // soon after opening, then every hour: it only asks GitHub when a day has passed
        var first = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        first.Tick += (_, _) => { first.Interval = TimeSpan.FromHours(1); if (UpdatesBox.IsChecked == true && UpdateDue()) _ = CheckUpdates(byHand: false); };
        first.Start();
    }

    /// <summary>A day since the last answer (and always once per start when a newer one was already known).</summary>
    bool UpdateDue()
    {
        if (_update == null && Updates.Tag(AppPrefs.GetText("updateTold", "")) is { } told && told > Updates.Current) return true;
        return LastUpdateCheck() is not { } at || DateTime.UtcNow - at > TimeSpan.FromHours(23) || at > DateTime.UtcNow.AddMinutes(5);
    }

    static DateTime? LastUpdateCheck() =>
        long.TryParse(AppPrefs.GetText("updateChecked", ""), out long s) && s is > 0 and < 100_000_000_000
            ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime : null;

    async Task CheckUpdates(bool byHand)
    {
        if (_checkingUpdate || _updating) return;
        _checkingUpdate = true;
        UpdateCheckBtn.IsEnabled = false;
        if (byHand) UpdateState.Text = "Checking…";
        string? problem = null;
        try
        {
            var r = await Updates.CheckAsync();
            AppPrefs.SetText("updateChecked", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
            _update = r != null && Updates.Newer(r) ? r : null;
            if (byHand) _updateHidden = false;
            if (_update != null)
            {
                var v = Text(_update.Version);
                Diag.Log("update: " + v + " is available");
                // told once per version; the notice in the window stays
                if (AppPrefs.GetText("updateTold", "") != v && (byHand || Quiet.PopUpsAllowed()))
                {
                    AppPrefs.SetText("updateTold", v);
                    if (!byHand) ToastWindow.Show("Nyx " + v + " is available", "Click to open Nyx and update.", null, 12);
                }
            }
        }
        catch (Exception ex)
        {
            Diag.Log("update check: " + ex.Message);
            if (byHand) problem = "Couldn't reach GitHub. Check the internet connection and try again.";
        }
        finally
        {
            _checkingUpdate = false;
            UpdateCheckBtn.IsEnabled = true;
        }
        ShowUpdateState();
        if (problem != null) UpdateState.Text = problem;
    }

    static string Text(Version v) => v.Build > 0 ? v.ToString(3) : v.ToString(2);

    void ShowUpdateState()
    {
        bool has = _update != null;
        UpdateNotice.Visibility = has && !_updateHidden ? Visibility.Visible : Visibility.Collapsed;
        if (has)
        {
            UpdateTitle.Text = "Nyx " + Text(_update!.Version) + " is available";
            if (!_updating)
                UpdateSub.Text = Updates.IsReleaseExe || _demo
                    ? "You have " + Text(Updates.Current) + ". Your phone, pairing and settings stay as they are."
                    : "You have " + Text(Updates.Current) + ". This copy was built on this PC, so get the new one from GitHub.";
            UpdateBtn.Content = Updates.IsReleaseExe || _demo ? "Update" : "Get it";
        }
        UpdateState.Text = has ? "Nyx " + Text(_update!.Version) + " is available. You have " + Text(Updates.Current) + "."
            : LastUpdateCheck() is { } at
                ? "Nyx " + Text(Updates.Current) + " is up to date. Last checked " + at.ToLocalTime().ToString("d MMM, HH:mm") + "."
                : "You have Nyx " + Text(Updates.Current) + ".";
    }

    void Updates_Click(object sender, RoutedEventArgs e) => AppPrefs.Set("updates", UpdatesBox.IsChecked == true);

    async void UpdateCheck_Click(object sender, RoutedEventArgs e) => await CheckUpdates(byHand: true);

    void UpdateNews_Click(object sender, RoutedEventArgs e) { if (_update is { Page.Length: > 0 }) OpenLink(_update.Page); }

    void UpdateLater_Click(object sender, RoutedEventArgs e)
    {
        _updateHidden = true; // until Nyx is next opened; Settings still says so
        ShowUpdateState();
    }

    async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_update is not { } r || _updating || _demo) return;
        if (!Updates.IsReleaseExe || Environment.ProcessPath is not { } exe) { OpenLink(r.Page); return; }
        if (_sendingFiles) { UpdateSub.Text = "Files are still being sent. Update when they're done."; return; }
        if (CallBanner.Visibility == Visibility.Visible) { UpdateSub.Text = "You're on a call. Update when it's over."; return; }

        _updating = true;
        UpdateBtn.IsEnabled = UpdateLaterBtn.IsEnabled = false;
        var temp = Updates.TempFor(exe);
        string? problem = null;
        try
        {
            UpdateSub.Text = "Downloading…";
            await Updates.DownloadAsync(r, temp, new Progress<double>(p =>
            {
                if (_updating) UpdateSub.Text = p < 1 ? $"Downloading… {p * 100:0}%" : "Checking…";
            }));
            Updates.Swap(exe, temp);
            UpdateSub.Text = "Starting the new version…";
            try
            {
                await Task.Run(() => // (away from the window: Windows checks the new file for viruses first)
                {
                    using var p = Process.Start(new ProcessStartInfo(exe)
                    {
                        UseShellExecute = false, ArgumentList = { "--after-update", Environment.ProcessId.ToString() }
                    });
                    if (p == null) throw new IOException("Windows didn't start the new version.");
                });
            }
            catch { Updates.SwapBack(exe); throw; }
            Diag.Log("update: " + Text(r.Version) + " in place, restarting");
            QuitFromTray();
            return;
        }
        catch (System.Net.Http.HttpRequestException) { problem = "Couldn't reach GitHub. Check the internet connection and try again."; }
        catch (OperationCanceledException) { problem = "The download took too long. Try again."; }
        catch (InvalidDataException ex) { problem = ex.Message; }
        catch (UnauthorizedAccessException) { problem = "Nyx can't write to its own folder. Move Nyx somewhere like Downloads, or get the new version with What's new."; }
        catch (Exception ex) { Diag.Log("update: " + ex.Message); problem = "Couldn't update: " + ErrorText.Plain(ex) + "."; }
        _updating = false;
        UpdateBtn.IsEnabled = UpdateLaterBtn.IsEnabled = true;
        try { File.Delete(temp); } catch { }
        Diag.Log("update: " + problem);
        UpdateSub.Text = problem;
    }
}
