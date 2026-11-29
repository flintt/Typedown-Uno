namespace Typedown.Uno.Services;

/// <summary>
/// Which window has a file open, for an open of that file from another: that window comes to the front with the
/// file's tab, and nothing opens a second time. A file could be opened in a second window while another had it: the
/// two documents had one path, each save wrote over the other's text, and they shared one crash backup (named by the
/// path). Ported from Typedown's open flow (FileViewModel.LoadFileNow and Common.OpenNewWindow, TryGetOpenedWindow).
/// </summary>
public static class OpenElsewhere
{
    /// <summary>
    /// The first window other than <paramref name="here"/> with <paramref name="path"/> open in one of its documents,
    /// given every window and the files of its documents; null when none has it. Paths compared as the file system
    /// does (<see cref="PathIdentity.Same"/>: case on Linux, links followed). <paramref name="here"/> null: any window.
    /// </summary>
    public static T? Holder<T>(string path, T? here, IEnumerable<(T Window, IEnumerable<string?> Paths)> windows) where T : class
    {
        foreach (var (window, paths) in windows)
            if (!ReferenceEquals(window, here) && paths.Any(p => PathIdentity.Same(p, path))) return window;
        return null;
    }
}
