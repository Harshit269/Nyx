using System.IO;
using System.IO.Pipes;
using System.Text;

namespace PhoneBridge;

/// <summary>
/// Files waiting to go to the phone: named at start-up ("Nyx.exe photo.jpg"), or handed over
/// by a second launch while Nyx is already running. The hand-over uses a named pipe that
/// only your own Windows account can open, not a file: an installed (packaged) Nyx can't see
/// files another process writes into AppData.
/// </summary>
public static class SendQueue
{
    const string PipeName = "Nyx.SendFiles";
    static readonly object Gate = new();
    static readonly List<string> _waiting = new();
    static readonly List<(bool IsLink, string Value)> _notes = new();

    // a shared link or text travels down the pipe as one line with one of these in front
    // (a file is always a full path like C:\..., so it can never start with them)
    const string LinkTag = "nyx-link:", TextTag = "nyx-text:";

    /// <summary>A web link or text shared from Windows' Share window, waiting for the phone.</summary>
    public static void AddNote(bool isLink, string value)
    {
        lock (Gate) if (_notes.Count < 10) _notes.Add((isLink, value));
    }

    public static List<(bool IsLink, string Value)> TakeNotes()
    {
        lock (Gate) { var all = _notes.ToList(); _notes.Clear(); return all; }
    }

    // the longest text there is: up to 3 bytes a character in UTF-8, then 4 letters for every 3 bytes in base64
    static readonly int LongestLine = TextTag.Length + ClipSync.MaxChars * 4;

    internal static string TextLine(string text) => TextTag + Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    /// <summary>One pipe line back into a file, link or text.</summary>
    internal static void AddLine(string line, List<string> files)
    {
        if (line.Length == 0 || line.Length > LongestLine) return;
        if (line.StartsWith(LinkTag, StringComparison.Ordinal))
        {
            if (LinkOpen.Safe(line[LinkTag.Length..]) is Uri u) AddNote(true, u.AbsoluteUri);
        }
        else if (line.StartsWith(TextTag, StringComparison.Ordinal))
        {
            try { AddNote(false, Encoding.UTF8.GetString(Convert.FromBase64String(line[TextTag.Length..]))); } catch { }
        }
        else if (line.Length < 1024 && files.Count < 200) files.Add(line);
    }

    /// <summary>Raised (on a background thread) when a second launch handed something over, with the files among it.</summary>
    public static event Action<List<string>>? Arrived;

    public static void Add(IEnumerable<string> paths)
    {
        lock (Gate)
            foreach (var p in paths)
                if (p.Length > 0 && !_waiting.Contains(p, StringComparer.OrdinalIgnoreCase)) _waiting.Add(p);
    }

    /// <summary>The next files to send, 200 at most; the rest wait on. One that's gone by now is forgotten.</summary>
    public static List<string> Take()
    {
        lock (Gate)
        {
            _waiting.RemoveAll(f => !File.Exists(f));
            var first = _waiting.Take(200).ToList();
            _waiting.RemoveRange(0, first.Count);
            return first;
        }
    }

    /// <summary>The running Nyx listens for file lists from later launches.</summary>
    public static void Listen()
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                        PipeOptions.CurrentUserOnly);
                    pipe.WaitForConnection();
                    using var reader = new StreamReader(pipe, Encoding.UTF8);
                    var files = new List<string>();
                    string? line;
                    int lines = 0;
                    while ((line = reader.ReadLine()) != null && ++lines <= 210) // 200 files, a link and a text
                        AddLine(line, files);
                    Add(files);
                    Arrived?.Invoke(files);
                }
                catch { Thread.Sleep(500); }
            }
        }) { IsBackground = true, Name = "Nyx send-files pipe" };
        t.Start();
    }

    /// <summary>A second launch passes its files to the running Nyx. False if none was listening.</summary>
    public static bool HandOver(IReadOnlyList<string> files, string? link = null, string? text = null)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(2000);
            using var writer = new StreamWriter(pipe, new UTF8Encoding(false));
            foreach (var f in files) if (f.IndexOfAny(new[] { '\r', '\n' }) < 0) writer.WriteLine(f);
            if (link != null && LinkOpen.Safe(link) is Uri u) writer.WriteLine(LinkTag + u.AbsoluteUri);
            if (!string.IsNullOrEmpty(text) && text.Length <= ClipSync.MaxChars)
                writer.WriteLine(TextLine(text));
            return true;
        }
        catch { return false; }
    }
}
