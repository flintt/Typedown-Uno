namespace Typedown.Uno.Services;

/// <summary>
/// What this window wrote to each file lately (the text's hash and when), oldest first. A file found holding one of
/// these, not the last, was put back by something else - a sync folder: Synology Drive took a save's rename for a
/// delete and an add, failed to read the file, and wrote the NAS's older copy over it 17 s later; reloaded without a
/// question, the reader's last words were gone (Typedown, the user's hp88, 2026-11-26).
/// </summary>
public sealed class RecentWrites
{
    private const int PerFile = 20;

    private readonly Dictionary<string, List<(ulong Hash, DateTime At)>> written = new(StringComparer.Ordinal);
    private readonly Func<DateTime> now;

    public RecentWrites(Func<DateTime>? now = null) => this.now = now ?? (() => DateTime.Now);

    public void Note(string? path, ulong hash)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!written.TryGetValue(path, out var list)) written[path] = list = new();
        list.RemoveAll(w => w.Hash == hash);
        list.Add((hash, now()));
        if (list.Count > PerFile) list.RemoveAt(0);
    }

    /// <summary>When this window wrote <paramref name="hash"/> to the file before its last write to it, or null.</summary>
    public DateTime? Before(string? path, ulong hash)
    {
        if (string.IsNullOrEmpty(path) || !written.TryGetValue(path, out var list) || list.Count < 2) return null;
        var at = list.FindIndex(w => w.Hash == hash);
        return at >= 0 && at < list.Count - 1 ? list[at].At : null;
    }
}
