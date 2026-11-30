using Typedown.Uno.Services;

namespace Typedown.Uno;

// ---- where the window is: kept and put back (Typedown's StartupPlacement: TrySaveWindowPlacement, ShowWindowWithSavedPlacement) ----
// One placement for the app, in the settings (WindowBounds, WindowMaximized; Services.WindowPlacement): the window's frame's
// top left and its size when not maximized, and whether it is maximized - maximized, the normal bounds stay what they
// were, so the window un-maximized after a restart goes back there. Kept as a window is moved, sized or maximized (once
// it has stayed put for a second: Uno says nothing of a move, so the window manager's view of it is read every second, as
// the scratchpad's is) and as it closes, so whichever window was moved last, or closed last, decides it, as in Typedown;
// a process ended without a close (a SIGTERM, the session ending) has it from the last second. Put back as the window
// comes up, through X11 (Uno's AppWindow.MoveAndResize does nothing there): a window opened while another is open comes
// 8 px lower right of the place saved - Ctrl+Shift+N keeps the window it was pressed in first, so that is the one - and a
// place no longer on a screen (a monitor unplugged, a smaller resolution) is brought onto one (WindowPlacement.FitTo).
//
// Linux (X11) only. On Windows and macOS the window comes up where Uno puts it, as before: Uno's own Move and Resize
// there could not be tried here.
public sealed partial class MainPage
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? placementWatch;
    // What the last tick saw (kept once the next sees the same: the window has stopped moving), what this window last
    // kept, and its last bounds when not maximized (what it comes back to un-maximized).
    private WindowPlacement? placementSeen, placementKept;
    private ScreenRect? normalBounds;

    private async Task PlaceWindowAsync()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            var beside = App.Windows.Any(w => !ReferenceEquals(w, window));
            var handle = IntPtr.Zero;
            for (var i = 0; i < 100 && handle == IntPtr.Zero && !closing; i++)
            {
                handle = NativeWindow();
                if (handle == IntPtr.Zero) await Task.Delay(100);
            }
            if (handle == IntPtr.Zero || closing)
            {
                if (handle == IntPtr.Zero) Log.Write("window placement: its X11 window not found, left where it is");
                return;
            }
            if (settings.MainWindowPlacement is { } saved)
            {
                if (beside) saved = saved.Offset((int)Math.Round(WindowPlacement.NewWindowStep * (XamlRoot?.RasterizationScale ?? 1)));
                var screens = X11Window.Screens();
                var frame = X11Window.FrameExtents(handle);
                var place = saved.FitTo(screens, frame.Left + frame.Right, frame.Top + frame.Bottom);
                normalBounds = place.Bounds;
                X11Window.MoveResize(handle, place.X, place.Y, place.Width, place.Height);
                if (place.Maximized)
                {
                    // Placed first, so that is where it comes back to un-maximized (the window manager keeps it).
                    await Task.Delay(150);
                    X11Window.SetMaximized(handle, true);
                }
                Log.Write($"window placement: {place}"
                    + (place != saved ? $" (saved {saved}, fitted to the screens {string.Join(" ", screens.Select(s => $"{s.Width}x{s.Height}+{s.X}+{s.Y}"))})" : "")
                    + (beside ? ", set off from the other window" : ""));
            }
            WatchPlacement();
        }
        catch (Exception ex)
        {
            Log.Error("window placement", ex);
        }
    }

    private void WatchPlacement()
    {
        if (placementWatch != null || closing) return;
        placementWatch = DispatcherQueue.CreateTimer();
        placementWatch.Interval = TimeSpan.FromSeconds(1);
        placementWatch.IsRepeating = true;
        placementWatch.Tick += (_, _) =>
        {
            if (closing) { placementWatch?.Stop(); return; }
            var now = ReadPlacement();
            if (now == null) return;
            if (now != placementSeen) { placementSeen = now; return; }
            if (now != placementKept) KeepPlacement(now);
        };
        placementWatch.Start();
        Unloaded += (_, _) => placementWatch?.Stop();
    }

    // Where the window is now, as the window manager has it; null minimized, full screen or not readable (nothing kept then).
    private WindowPlacement? ReadPlacement()
    {
        var handle = nativeWindow;
        if (handle == IntPtr.Zero || X11Window.State(handle) is not { } state || state.Hidden || state.FullScreen) return null;
        if (!state.Maximized || normalBounds == null)
        {
            if (X11Window.Bounds(handle) is not { Width: > 0, Height: > 0 } b) return null;
            if (!state.Maximized) normalBounds = new ScreenRect(b.X, b.Y, b.Width, b.Height);
            else return new WindowPlacement(b.X, b.Y, b.Width, b.Height, true);
        }
        var n = normalBounds.Value;
        return new WindowPlacement(n.X, n.Y, n.Width, n.Height, state.Maximized);
    }

    private void KeepPlacement(WindowPlacement place)
    {
        placementKept = place;
        if (settings.MainWindowPlacement == place) return;
        settings.MainWindowPlacement = place;
        Log.Write($"window placement kept: {place}");
    }

    /// <summary>
    /// This window's placement kept now, whichever window's was kept last: as it closes (the last closed decides, as in
    /// Typedown) and before Ctrl+Shift+N opens another beside it.
    /// </summary>
    private void KeepPlacementNow()
    {
        if (!OperatingSystem.IsLinux()) return;
        try
        {
            if (ReadPlacement() is { } place) KeepPlacement(place);
        }
        catch (Exception ex)
        {
            Log.Error("window placement", ex);
        }
    }
}
