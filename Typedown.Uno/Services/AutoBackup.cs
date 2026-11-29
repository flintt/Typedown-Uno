namespace Typedown.Uno.Services;

/// <summary>
/// Crash backups of unsaved edits (ported from Typedown). While a document is dirty its text is written to a
/// file under the app data folder; on the next open the backup is offered for recovery, then discarded once the
/// document is saved. This is the last line of defence when auto-save is off, the file has no path yet, or a
/// save fails — a crash then loses nothing. Saved files are keyed by path; each untitled tab has its own stable
/// document id, so two drafts cannot overwrite one another's backup.
/// </summary>
public static class AutoBackup
{
    private static string BackupFolder
    {
        get
        {
            var folder = Path.Combine(CursorMemory.DataFolder, "Backup");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    /// <summary>Backup file for a source path: a hash of the path keeps names unique, the filename aids diagnosis.</summary>
    private static string PathFor(string? sourcePath, string documentId)
    {
        // Keep the v1.1.3 key for named files so an upgrade can still recover an existing crash backup.
        var key = sourcePath == null ? "untitled:" + documentId : Path.GetFullPath(sourcePath);
        var hash = SafeFile.Hash(key).ToString("x");
        var name = sourcePath == null ? $"untitled-{documentId}.md" : Path.GetFileName(sourcePath);
        return Path.Combine(BackupFolder, $"{hash}_{name}");
    }

    public static async Task<bool> BackupAsync(string? path, string documentId, string markdown)
    {
        try
        {
            await SafeFile.WriteAllTextAtomicAsync(PathFor(path, documentId), markdown, SafeFile.Utf8NoBom);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string? Read(string? path, string documentId)
    {
        try
        {
            var file = PathFor(path, documentId);
            if (path == null && !File.Exists(file)) ClaimLegacyUntitled(file);
            return File.Exists(file) ? File.ReadAllText(file, SafeFile.Utf8NoBom) : null;
        }
        catch
        {
            return null;
        }
    }

    public static bool Exists(string? path, string documentId)
    {
        try { return File.Exists(PathFor(path, documentId)) || (path == null && File.Exists(LegacyUntitledPath)); }
        catch { return false; }
    }

    public static void Delete(string? path, string documentId)
    {
        try
        {
            var file = PathFor(path, documentId);
            if (File.Exists(file)) File.Delete(file);
            if (path == null && File.Exists(LegacyUntitledPath)) File.Delete(LegacyUntitledPath);
        }
        catch
        {
            // A backup we cannot delete is harmless; it is discarded on the next successful save or recovery.
        }
    }

    /// <summary>
    /// A file's backup taken over as the untitled document <paramref name="documentId"/>'s: for a file of the last
    /// session that is gone, whose unsaved text no restore offered any more - dropped with the file, the backup stayed
    /// on disk, never read (Typedown db8f1540, the audit's A06). The text comes back as an untitled tab. False when
    /// there is none, or it could not be moved (an untitled backup already there is not written over).
    /// </summary>
    public static bool AdoptAsUntitled(string path, string documentId)
    {
        try
        {
            var named = PathFor(path, documentId);
            if (!File.Exists(named)) return false;
            File.Move(named, PathFor(null, documentId), overwrite: false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Where the versions a reload did not keep are put (KeepCopyAsync): kept, not cleared by a save as a document's backup
    /// is (Typedown's Backup\Kept).
    /// </summary>
    public static string KeptFolder => Path.Combine(CursorMemory.DataFolder, "Backup", "Kept");

    // Kept copies past this many go, the oldest first: the folder is not left to grow without end.
    private const int KeptLimit = 200;

    /// <summary>The name of a kept copy: the file's, the moment, whose version it is ("notes 2026-11-28 143200 unsaved.md").</summary>
    public static string KeptCopyName(string? sourcePath, DateTime time, string label)
    {
        var name = Path.GetFileNameWithoutExtension(sourcePath ?? "");
        var extension = Path.GetExtension(sourcePath ?? "");
        if (string.IsNullOrWhiteSpace(name)) name = "untitled";
        if (string.IsNullOrEmpty(extension)) extension = ".md";
        return $"{name} {time:yyyy-MM-dd HHmmss} {label}{extension}";
    }

    /// <summary>
    /// A copy of one version of a document, kept for good, as Typedown's AutoBackup.KeepCopy: a file changed on disk while
    /// it had unsaved changes, reloaded with no question - the reader's version. The copy's path, or null when it could
    /// not be written.
    /// </summary>
    public static async Task<string?> KeepCopyAsync(string? sourcePath, string text, string label)
    {
        try
        {
            Directory.CreateDirectory(KeptFolder);
            var now = DateTime.Now;
            var file = Path.Combine(KeptFolder, KeptCopyName(sourcePath, now, label));
            for (var i = 2; File.Exists(file); i++)
                file = Path.Combine(KeptFolder, Path.GetFileNameWithoutExtension(KeptCopyName(sourcePath, now, label)) + $" ({i})" + Path.GetExtension(file));
            await SafeFile.WriteAllTextAtomicAsync(file, text, SafeFile.Utf8NoBom);
            var kept = new DirectoryInfo(KeptFolder).GetFiles();
            if (kept.Length > KeptLimit)
                foreach (var old in kept.OrderBy(f => f.LastWriteTimeUtc).Take(kept.Length - KeptLimit))
                    old.Delete();
            return file;
        }
        catch
        {
            return null;
        }
    }

    private static string LegacyUntitledPath => Path.Combine(BackupFolder, $"{SafeFile.Hash(""):x}_");

    /// <summary>The old build had one shared empty-path backup. The first new untitled document claims it.</summary>
    private static void ClaimLegacyUntitled(string destination)
    {
        try
        {
            if (!File.Exists(LegacyUntitledPath)) return;
            File.Move(LegacyUntitledPath, destination);
        }
        catch { }
    }
}
