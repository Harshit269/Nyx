using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace PhoneBridge;

/// <summary>
/// Nyx in Windows' Share window (Share in File Explorer, Edge, Photos...). Windows starts a
/// fresh Nyx with what was shared: files go to the phone, a web link opens on the phone, and
/// other text lands on the phone's clipboard. Only the installed app can be a share target.
/// </summary>
public static class ShareIn
{
    public sealed record Shared(List<string> Files, string? Link, string? Text);

    /// <summary>What was shared, if Windows started Nyx from the Share window; otherwise null.</summary>
    public static async Task<Shared?> ReadAsync()
    {
        Windows.ApplicationModel.DataTransfer.ShareTarget.ShareOperation? op;
        try
        {
            if (!HandsFree.IsInstalledApp) return null;
            op = (Windows.ApplicationModel.AppInstance.GetActivatedEventArgs() as ShareTargetActivatedEventArgs)?.ShareOperation;
        }
        catch { return null; }
        if (op == null) return null;

        var files = new List<string>();
        string? link = null, text = null;
        try
        {
            var data = op.Data;
            if (data.Contains(StandardDataFormats.StorageItems))
                foreach (var item in await data.GetStorageItemsAsync())
                    if (item is IStorageFile f && !string.IsNullOrEmpty(f.Path) && files.Count < 20) files.Add(f.Path);
            if (files.Count == 0 && data.Contains(StandardDataFormats.WebLink))
                link = (await data.GetWebLinkAsync())?.AbsoluteUri;
            if (files.Count == 0 && link == null && data.Contains(StandardDataFormats.Text))
            {
                text = await data.GetTextAsync();
                if (LinkOpen.Safe(text) is Uri u) { link = u.AbsoluteUri; text = null; }
            }
            if (link != null && LinkOpen.Safe(link) == null) link = null; // only plain web links
            Diag.Log($"share in: {files.Count} file(s), link {link != null}, text {text != null}");
        }
        catch (Exception ex) { Diag.Log("share in: " + ex.Message); }
        finally
        {
            try { op.ReportCompleted(); } catch { } // closes Windows' Share window
        }
        return new Shared(files, link, text);
    }
}
