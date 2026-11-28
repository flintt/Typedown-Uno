using System.Text.Json;
using System.Text.Json.Serialization;

namespace Typedown.Uno.Services;

/// <summary>
/// The scratchpad's text (Typedown's ScratchpadStore, the user's 33): one for the whole app, every window and tab, in
/// scratchpad.json beside settings.json - not in the settings, so Restore defaults does not take it. Written half a second
/// after the last change (a write a key was too many), and at once when asked (<see cref="FlushAsync"/>: the scratchpad
/// closed, the last window closing, the process ending), each write atomic (SafeFile through
/// <see cref="SerializedFileWriter"/>: the file is the old text or the new, never half of one). A file that cannot be read
/// is kept aside as .bad, not written over by the next change. <see cref="Changed"/> is raised on the thread that made the
/// change, with who made it.
/// </summary>
public sealed class ScratchpadStore
{
    public static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    private static ScratchpadStore? shared;
    private static readonly object sharedGate = new();

    /// <summary>The app's own, in the data folder (Services.CursorMemory.DataFolder).</summary>
    public static ScratchpadStore Shared
    {
        get
        {
            lock (sharedGate)
            {
                if (shared != null) return shared;
                shared = new ScratchpadStore(System.IO.Path.Combine(CursorMemory.DataFolder, "scratchpad.json"));
                ExitCleanup.Add("scratchpad", () => shared.FlushAsync().Wait(TimeSpan.FromSeconds(2)));
                return shared;
            }
        }
    }

    private readonly object gate = new();
    private readonly SerializedFileWriter writer;
    private string? text;
    private bool dirty;
    private Timer? timer;

    public ScratchpadStore(string path)
    {
        Path = path;
        writer = new SerializedFileWriter(path);
    }

    public string Path { get; }

    /// <summary>The text changed; the argument is who changed it (a window's text box, or null).</summary>
    public event Action<object?>? Changed;

    /// <summary>The text, read from the file the first time (it is small).</summary>
    public string Text
    {
        get { lock (gate) return EnsureLoaded(); }
    }

    private string EnsureLoaded() => text ??= Read();

    private string Read()
    {
        try
        {
            if (!File.Exists(Path)) return "";
            return JsonSerializer.Deserialize<Stored>(File.ReadAllText(Path))?.Text ?? "";
        }
        catch (Exception ex)
        {
            Log.Write($"scratchpad: {System.IO.Path.GetFileName(Path)} could not be read ({ex.GetType().Name}); kept as .bad");
            try { File.Copy(Path, Path + ".bad", true); } catch { }
            return "";
        }
    }

    private sealed class Stored
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("text")] public string Text { get; set; } = "";
    }

    /// <summary>The text set (typed in the scratchpad's box: <paramref name="source"/> is that box).</summary>
    public void SetText(string? value, object? source = null)
    {
        value = Lines(value);
        lock (gate)
        {
            if (EnsureLoaded() == value) return;
            text = value;
            SaveSoon();
        }
        RaiseChanged(source);
    }

    /// <summary>Added at the end, a blank line after what is there (the editor's Put in scratchpad). False for nothing to add.</summary>
    public bool Append(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        value = Lines(value);
        lock (gate)
        {
            var trimmed = EnsureLoaded().TrimEnd('\r', '\n', ' ', '\t');
            text = trimmed.Length == 0 ? value : trimmed + "\n\n" + value;
            SaveSoon();
        }
        RaiseChanged(null);
        return true;
    }

    /// <summary>
    /// Its lines ending with \n, whatever gave them: a XAML text box gives every line break back as \r (Typedown's SK01: \n\n
    /// put in came back as \r\r after a restart).
    /// </summary>
    public static string Lines(string? value) => (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Done when the text is on disk (a change waiting for its half second written now).</summary>
    public Task FlushAsync()
    {
        lock (gate)
        {
            if (dirty) SaveNow();
        }
        return writer.FlushAsync();
    }

    /// <summary>The last write's failure, or null (the disk full, the folder not writable).</summary>
    public Exception? LastWriteError => writer.LastWriteError;

    // The text as it reads (not every letter past ASCII as \uXXXX): someone may open the file to get a note back.
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Under the lock.
    private void SaveSoon()
    {
        dirty = true;
        timer ??= new Timer(_ => { lock (gate) if (dirty) SaveNow(); });
        timer.Change(SaveDelay, Timeout.InfiniteTimeSpan);
    }

    // Under the lock.
    private void SaveNow()
    {
        dirty = false;
        timer?.Change(Timeout.Infinite, Timeout.Infinite);
        writer.Queue(JsonSerializer.Serialize(new Stored { Text = text ?? "" }, JsonOptions));
    }

    private void RaiseChanged(object? source)
    {
        try { Changed?.Invoke(source); }
        catch (Exception ex) { Log.Write($"scratchpad: Changed: {ex.GetType().Name} {ex.Message}"); }
    }
}
