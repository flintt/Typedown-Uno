using System.Text.Json;

namespace Typedown.Uno.Services;

/// <summary>Documents open when the window closed, restored as tabs on the next start (setting RestoreSession).</summary>
public static class SessionMemory
{
    public class DocumentEntry
    {
        public string? FilePath { get; set; }
        public string DocumentId { get; set; } = Guid.NewGuid().ToString("N");
    }

    public class Session
    {
        public List<DocumentEntry> Documents { get; set; } = new();
        /// <summary>Legacy v1.1.3 representation, read once and replaced by <see cref="Documents"/>.</summary>
        public List<string> Files { get; set; } = new();
        public int ActiveIndex { get; set; }
        public string? Folder { get; set; }
        public DateTime Time { get; set; }
    }

    private static string StorePath => Path.Combine(CursorMemory.DataFolder, "session.json");
    private static readonly SerializedFileWriter writer = new(StorePath);

    public static Session? Load()
    {
        try
        {
            if (!File.Exists(StorePath)) return null;
            var session = JsonSerializer.Deserialize<Session>(File.ReadAllText(StorePath));
            if (session == null) return null;
            session.Documents ??= new();
            session.Files ??= new();
            if (session.Documents.Count == 0 && session.Files.Count > 0)
                session.Documents = session.Files.Select(path => new DocumentEntry { FilePath = path }).ToList();
            var activeId = session.ActiveIndex >= 0 && session.ActiveIndex < session.Documents.Count
                ? session.Documents[session.ActiveIndex].DocumentId : null;
            var found = Look(session.Documents.Where(d => d.FilePath != null).Select(d => d.FilePath!));
            // A file gone with unsaved text (its crash backup) comes back as an untitled document of that text, in its
            // place and with its id: dropped with the file, the backup stayed on disk with no restore offering it
            // (Typedown db8f1540, the audit's A06).
            foreach (var gone in session.Documents.Where(d => d.FilePath != null && found[d.FilePath] == false))
            {
                if (!AutoBackup.AdoptAsUntitled(gone.FilePath!, gone.DocumentId)) continue;
                Log.Write($"session: {Path.GetFileName(gone.FilePath)} is gone; its unsaved text kept as an untitled document");
                gone.FilePath = null;
            }
            session.Documents = session.Documents.Where(d => d.FilePath == null || found[d.FilePath] != false).ToList();
            session.ActiveIndex = Math.Max(0, activeId == null ? 0 : session.Documents.FindIndex(d => d.DocumentId == activeId));
            return session;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>For the tests: how a file is looked for, and how long the start waits for all of them.</summary>
    internal static Func<string, bool> FileExists { get; set; } = File.Exists;
    internal static TimeSpan LookBudget { get; set; } = TimeSpan.FromSeconds(1.5);

    // Each file looked for once, all at once, off the start's thread, for LookBudget at most: true there, false gone,
    // null not answered in time (a network share offline, a drive unplugged) - kept, its open to tell. Looked for one
    // after the other on the start's path, an offline share held the start for about 53 s on Windows (Typedown
    // d24fb808, the audit of 2026-11-24, P10a). Polled, not waited on: a wait on the window's thread can pump its
    // messages, and the start's queued work ran inside it (Typedown 150a1faa) - SpinWait ends in Thread.Sleep.
    private static Dictionary<string, bool?> Look(IEnumerable<string> files)
    {
        var looks = files.Distinct(StringComparer.Ordinal).ToDictionary(f => f, f => Task.Run(() => FileExists(f)), StringComparer.Ordinal);
        var all = Task.WhenAll(looks.Values);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var spin = new SpinWait();
        while (!all.IsCompleted && clock.Elapsed < LookBudget) spin.SpinOnce();
        if (all.IsFaulted) _ = all.Exception;
        var found = new Dictionary<string, bool?>(StringComparer.Ordinal);
        foreach (var (file, look) in looks)
        {
            found[file] = look.IsCompletedSuccessfully ? look.Result : look.IsCompleted ? false : null;
            if (found[file] == null) Log.Write($"session: {Path.GetFileName(file)} did not answer in {LookBudget.TotalSeconds:0.#} s (a network place?); kept, its open will tell");
        }
        return found;
    }

    public static void Save(IEnumerable<DocumentEntry> documents, int activeIndex, string? folder)
    {
        try
        {
            var list = documents.ToList();
            writer.Queue(JsonSerializer.Serialize(new Session { Documents = list, ActiveIndex = Math.Clamp(activeIndex, 0, Math.Max(0, list.Count - 1)), Folder = folder, Time = DateTime.UtcNow }));
        }
        catch
        {
        }
    }

    public static Task FlushAsync() => writer.FlushAsync();
}
