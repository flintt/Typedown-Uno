using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace Typedown.Uno.Services;

/// <summary>
/// The clipboard written, tried again while another program holds it, as Typedown's Services/Clipboard.SetContent
/// (d6df6d4d9): on Windows a clipboard open in another program (CLIPBRD_E_CANT_OPEN, 0x800401D0 "OpenClipboard failed": a
/// clipboard manager, a remote desktop session reading it) refuses the write, and Copy and Cut did nothing, or ended in an
/// error thrown out of a menu's click. Tried at once a few times, then in the background every 120 ms for 5 s: the copy
/// lands as soon as the other program lets the clipboard go, the last copy kept is the one written, and one that never
/// lands is said in the status bar (<see cref="GaveUp"/>) and the log - no dialog over the document. On Linux the copies
/// go through GTK (GtkClipboard), where taking the clipboard never waits for the program that had it.
/// </summary>
public static class ClipboardWrite
{
    /// <summary>Writes tried at once, with a short wait between them: the holds that are over in a moment.</summary>
    private const int ImmediateWrites = 3;
    private static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryEvery = TimeSpan.FromMilliseconds(120);

    /// <summary>A copy given up on: the clipboard stayed held for the whole retry, nothing was written. On the UI thread.</summary>
    public static event Action? GaveUp;

    private static DataPackage? pending;
    private static DateTime pendingUntil;
    private static DispatcherQueueTimer? retryTimer;

    /// <summary>Puts the package on the clipboard; true when it is there now, false when it is being tried again (or not at all).</summary>
    public static bool Set(DataPackage package)
    {
        Exception? held = null;
        for (var attempt = 1; attempt <= ImmediateWrites; attempt++)
        {
            try
            {
                Clipboard.SetContent(package);
                pending = null;
                return true;
            }
            catch (Exception ex)
            {
                held = ex;
                if (attempt < ImmediateWrites) Thread.Sleep(20 * attempt);
            }
        }
        // Whatever refused it (the clipboard held is what does in practice), the copy is tried again for a while.
        pending = package;
        pendingUntil = DateTime.UtcNow + RetryFor;
        Log.Write($"clipboard: not written ({held!.GetType().Name} {held.HResult:x8}: {held.Message}); tried again in the background for {RetryFor.TotalSeconds:0} s");
        var queue = DispatcherQueue.GetForCurrentThread();
        if (queue == null)
        {
            pending = null;
            Log.Write("clipboard: no UI thread to try again from; the copy is not made");
            return false;
        }
        if (retryTimer == null)
        {
            retryTimer = queue.CreateTimer();
            retryTimer.Interval = RetryEvery;
            retryTimer.IsRepeating = true;
            retryTimer.Tick += (_, _) => Retry();
        }
        retryTimer.Start();
        return false;
    }

    private static void Retry()
    {
        if (pending is not { } package) { retryTimer?.Stop(); return; }
        try
        {
            Clipboard.SetContent(package);
            pending = null;
            retryTimer?.Stop();
            Log.Write("clipboard: written on a later try");
        }
        catch (Exception ex)
        {
            if (DateTime.UtcNow < pendingUntil) return;
            pending = null;
            retryTimer?.Stop();
            Log.Write($"clipboard: still held after {RetryFor.TotalSeconds:0} s ({ex.HResult:x8}); the copy is not made");
            GaveUp?.Invoke();
        }
    }
}
