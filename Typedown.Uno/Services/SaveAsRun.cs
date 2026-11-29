namespace Typedown.Uno.Services;

/// <summary>
/// The steps of a save as, in their order: the file picked, the save lock waited for, the page's text taken, the file
/// written, the document given the file. After each wait the document the command was given for is asked again
/// (<see cref="Still"/>, its identity taken before the command's first wait): gone before the write, nothing is
/// written; gone during it, the file written is kept and the document shown now - another one - is given nothing.
/// The document keeps its old path until the file is written: it was given the new one before the write, so a tab
/// switch during the flush or the lock left that tab on a file that was never written (and, with reload on, its text
/// replaced by that file's on the way back). Ported from Typedown's SaveAsRun (9b494b30, the audit of 2026-11-24,
/// R01); plain .NET, so the reliability tests drive each wait.
/// </summary>
public sealed class SaveAsRun
{
    /// <summary>The document the command was given for is still the one shown, at the path it had.</summary>
    public required Func<bool> Still { get; init; }

    /// <summary>Taken for the write and released after it.</summary>
    public SemaphoreSlim? Lock { get; init; }

    /// <summary>The file picked, or null when the picker was cancelled.</summary>
    public required Func<Task<string?>> Pick { get; init; }

    /// <summary>The page's text brought up to date; false when the page did not answer (the caller has said so).</summary>
    public required Func<Task<bool>> Flush { get; init; }

    /// <summary>The text to write, once taken.</summary>
    public required Func<string> Text { get; init; }

    /// <summary>Writes the file; true when it was written.</summary>
    public required Func<string, string, Task<bool>> Write { get; init; }

    /// <summary>The file written made the document's (its path, hash, saved mark); the path saved.</summary>
    public required Func<string, string, string?> Commit { get; init; }

    /// <summary>
    /// The file picked is open in another tab or window (see <see cref="HeldByAnother"/>): it is not written, and
    /// <see cref="Refuse"/> says so. Two documents with one path wrote over each other and shared one crash backup
    /// (named by the path); opening a file twice in a window was stopped, saving as one was not. Ported from
    /// Typedown 058768d9 (102048a5; the audit's 12).
    /// </summary>
    public Func<string, bool>? OpenElsewhere { get; init; }

    /// <summary>Tells the reader the file picked is open elsewhere and nothing was written.</summary>
    public Func<Task>? Refuse { get; init; }

    /// <summary>Where the run stopped, for the log.</summary>
    public Action<string>? Say { get; init; }

    /// <summary>
    /// Whether <paramref name="target"/> is open in a document other than <paramref name="documentId"/>, given every
    /// open document of every window (its id and path). The document's own file is not another's: a save as onto it
    /// is a save. Paths compared as the file system does (<see cref="PathIdentity.Same"/>: case on Linux, links).
    /// </summary>
    public static bool HeldByAnother(string target, string documentId, IEnumerable<(string DocumentId, string? Path)> open) =>
        open.Any(d => d.DocumentId != documentId && PathIdentity.Same(d.Path, target));

    public async Task<string?> RunAsync()
    {
        var target = await Pick();
        if (target == null) return null;
        if (!Still()) return Stop("the document went while the file was picked");
        if (await Refused(target)) return null;
        if (Lock != null) await Lock.WaitAsync();
        try
        {
            if (!Still()) return Stop("the document went while the save waited for the one before it");
            var flushed = await Flush();
            if (!Still()) return Stop("the document went while its text was taken");
            if (!flushed) return null;
            // Asked again: another tab or window may have opened the file while this one waited.
            if (await Refused(target)) return null;
            var text = Text();
            if (!await Write(target, text)) return null;
            if (!Still()) return Stop("the file was written; the document went meanwhile and is not given its path");
            return Commit(target, text);
        }
        finally
        {
            Lock?.Release();
        }
    }

    private async Task<bool> Refused(string target)
    {
        if (OpenElsewhere?.Invoke(target) != true) return false;
        Say?.Invoke($"save as: {Path.GetFileName(target)} is open in another tab or window; not written");
        if (Refuse != null) await Refuse();
        return true;
    }

    private string? Stop(string why)
    {
        Say?.Invoke("save as: " + why);
        return null;
    }
}
