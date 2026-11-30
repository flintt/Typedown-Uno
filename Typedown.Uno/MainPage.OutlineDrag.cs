using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Input;
using Typedown.Uno.Services;
using Typedown.Uno.ViewModels;

namespace Typedown.Uno;

// ---- a heading dragged in the outline: its section moved in the document (Typedown 7fdbe8e72, e8fe8b1e5, 26d001841) ----
// As Typedown's TocPage: where on the row under the pointer the drop is says where the section goes - its upper third
// before that heading, its middle into it (its last sub-section), its lower third after it, or, a row with rows under it,
// before the first of those (where the line shows); below the last row, after the last top-level section. A line between
// rows or a box on the row shows it while dragging. The page moves the text (MoveSection, its contentState/
// sectionMoveCtrl.js: the heading with everything under it, the levels raised or lowered together; one change, so one
// undo) and its outline comes back as after any edit; refused (past level 6, into its own section), it answers why
// (SectionMoved) and the status bar says so. The visual editor only: not in reading mode or source mode, where the text
// is not moved by blocks.
//
// Uno's outline is a flat list with each heading indented by its level, not Typedown's tree, so the rows under a heading
// are the ones after it of a deeper level, all shown. The drag is the list's pointer, not XAML drag and drop: on X11
// Uno's drag and drop is the system's (for files from the file manager), and the rows only need to be followed.
public sealed partial class MainPage
{
    private OutlineItem? outlinePressed;
    private Windows.Foundation.Point outlinePressedAt;
    private bool outlineDragging;
    // A drag ends with the button let go over a row, which the list takes as a click on it (a jump): not after a drag.
    private bool outlineDragEnded;

    private void HookOutlineDrag()
    {
        // handledEventsToo: the rows take the pointer for their own press and click.
        OutlineList.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(OnOutlinePointerPressed), true);
        OutlineList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnOutlinePointerMoved), true);
        OutlineList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnOutlinePointerReleased), true);
        OutlineList.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnOutlinePointerCaptureLost), true);
    }

    private List<OutlineItem> OutlineRows() => OutlineList.ItemsSource as List<OutlineItem> ?? new List<OutlineItem>();

    /// <summary>The index after the last row of the section of row <paramref name="i"/>: the next heading of its level or higher.</summary>
    private static int SectionEnd(IReadOnlyList<OutlineItem> rows, int i)
    {
        var j = i + 1;
        while (j < rows.Count && rows[j].Level > rows[i].Level) j++;
        return j;
    }

    private void OnOutlinePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        outlinePressed = null;
        outlineDragEnded = false;
        var point = e.GetCurrentPoint(OutlineList);
        if (!point.Properties.IsLeftButtonPressed) return;
        var at = RowAt(point.Position.Y);
        if (at is not { } row) return;
        outlinePressed = OutlineRows()[row.index];
        outlinePressedAt = point.Position;
    }

    private void OnOutlinePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (outlinePressed == null) return;
        var point = e.GetCurrentPoint(OutlineList);
        if (!point.Properties.IsLeftButtonPressed) { EndOutlineDrag(); return; }
        if (!outlineDragging)
        {
            // A drag begins past a few pixels, as the system's: a click that moves a little stays a click.
            if (Math.Abs(point.Position.Y - outlinePressedAt.Y) < 6 && Math.Abs(point.Position.X - outlinePressedAt.X) < 6) return;
            if (settings.ReadOnly || settings.SourceCode || document == null)
            {
                Services.Log.Write($"outline: drag of {outlinePressed.Slug} refused ({(settings.ReadOnly ? "reading mode" : settings.SourceCode ? "source mode" : "no document")})");
                outlinePressed = null;
                return;
            }
            outlineDragging = true;
            outlineShownDrop = null;
            OutlineList.CapturePointer(e.Pointer);
            OutlineDropCanvas.Visibility = Visibility.Visible;
            Services.Log.Write($"outline: drag of {outlinePressed.Slug} begun");
        }
        e.Handled = true;
        var drop = AllowedDrop(point.Position.Y);
        ShowOutlineDrop(drop);
        var said = drop is { } d ? $"{d.where} {d.to.Slug}" : "nowhere";
        if (said != outlineShownDrop) Services.Log.Write($"outline: drag over: {said}");
        outlineShownDrop = said;
    }

    // What the last move showed, so the log says each change once.
    private string? outlineShownDrop;

    private async void OnOutlinePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var from = outlinePressed;
        var dragging = outlineDragging;
        var drop = dragging ? AllowedDrop(e.GetCurrentPoint(OutlineList).Position.Y) : null;
        EndOutlineDrag();
        OutlineList.ReleasePointerCapture(e.Pointer);
        if (!dragging || from == null) return;
        e.Handled = true;
        outlineDragEnded = true;
        // The click the list raises for the button let go comes with this release or just after it.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => outlineDragEnded = false);
        if (drop is not { } d) { Services.Log.Write($"outline: section {from.Slug} dropped nowhere"); return; }
        Services.Log.Write($"outline: section {from.Slug} dropped {d.where} {d.to.Slug}");
        // The heading marked as current keeps its slug (its block's key) through the move but not its place: marked and
        // brought into view again as the outline came back with the edit, the outline ran down to where it went. Nothing
        // is marked until the page's report after the move names the caret's heading - the one moved, where the page
        // puts the caret (sectionMoveCtrl.js).
        outlineSlugBeforeMove = currentOutlineSlug;
        currentOutlineSlug = null;
        OutlineList.SelectedItem = null;
        await Post("MoveSection", new { from = from.Slug, to = d.to.Slug, where = d.where });
    }

    private string? outlineSlugBeforeMove;

    /// <summary>
    /// After the page's answer to MoveSection. Moved: the page shows the section where it went, as a click on its row
    /// would - the caret is there, and the outline marks it - instead of the text that came up into its place under a
    /// caret gone from view. Refused: nothing changed, and no report comes to mark anything; the heading marked before
    /// is marked again.
    /// </summary>
    private async void FollowOutlineAfterMove(bool moved, string? slug)
    {
        if (moved && slug != null) await Post("ScrollTo", new { slug });
        await Task.Delay(400);
        if (currentOutlineSlug == null && outlineSlugBeforeMove != null)
        {
            currentOutlineSlug = outlineSlugBeforeMove;
            MarkOutlineCurrent();
        }
        outlineSlugBeforeMove = null;
        // Where the outline stands once it has followed (by the row's place, not the heading's words): what
        // Tools/outline-drag-check.sh reads.
        await Task.Delay(200);
        var rows = OutlineRows();
        var at = rows.FindIndex(r => r.Slug == currentOutlineSlug);
        var scrolled = OutlineScrollViewer(OutlineList)?.VerticalOffset;
        Services.Log.Write($"outline: current heading after the move: row {at} of {rows.Count}, the outline scrolled to {scrolled:F0}");
    }

    private static ScrollViewer? OutlineScrollViewer(DependencyObject node)
    {
        if (node is ScrollViewer viewer) return viewer;
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            if (OutlineScrollViewer(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i)) is { } found) return found;
        return null;
    }

    private void OnOutlinePointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        // The row's own capture, which the list's takes over as the drag begins, is not the drag's.
        if (!ReferenceEquals(e.OriginalSource, OutlineList)) return;
        if (outlineDragging) Services.Log.Write("outline: drag given up (the pointer taken away)");
        EndOutlineDrag();
    }

    private void EndOutlineDrag()
    {
        outlinePressed = null;
        outlineDragging = false;
        ShowOutlineDrop(null);
        OutlineDropCanvas.Visibility = Visibility.Collapsed;
    }

    /// <summary>The row at <paramref name="y"/> (the list's coordinates), among those the list has drawn, and its bounds.</summary>
    private (int index, Windows.Foundation.Rect row)? RowAt(double y)
    {
        var rows = OutlineRows();
        for (var i = 0; i < rows.Count; i++)
        {
            if (OutlineList.ContainerFromIndex(i) is not FrameworkElement item || item.ActualHeight <= 0) continue;
            var bounds = item.TransformToVisual(OutlineList).TransformBounds(new Windows.Foundation.Rect(0, 0, item.ActualWidth, item.ActualHeight));
            if (y >= bounds.Top && y < bounds.Bottom) return (i, bounds);
        }
        return null;
    }

    /// <summary>Where a drop at <paramref name="y"/> would put the heading dragged, and where to show it.</summary>
    private (OutlineItem to, string where, Windows.Foundation.Rect row, double line)? DropAt(double y)
    {
        var rows = OutlineRows();
        if (RowAt(y) is { } at)
        {
            var part = (y - at.row.Top) / Math.Max(1, at.row.Height);
            if (part < 1 / 3.0) return (rows[at.index], "before", at.row, at.row.Top);
            if (part <= 2 / 3.0) return (rows[at.index], "inside", at.row, 0);
            // Rows under it: before the first of them, where the line is drawn.
            if (at.index + 1 < rows.Count && rows[at.index + 1].Level > rows[at.index].Level) return (rows[at.index + 1], "before", at.row, at.row.Bottom);
            return (rows[at.index], "after", at.row, at.row.Bottom);
        }
        // Below the last row: after the last section of the top level (a heading no heading above it holds).
        if (rows.Count > 0 && OutlineList.ContainerFromIndex(rows.Count - 1) is FrameworkElement bottom && bottom.ActualHeight > 0)
        {
            var row = bottom.TransformToVisual(OutlineList).TransformBounds(new Windows.Foundation.Rect(0, 0, bottom.ActualWidth, bottom.ActualHeight));
            if (y >= row.Bottom)
            {
                var last = 0;
                var lowest = int.MaxValue;
                for (var i = 0; i < rows.Count; i++)
                    if (rows[i].Level <= lowest) { lowest = rows[i].Level; last = i; }
                return (rows[last], "after", row, row.Bottom);
            }
        }
        return null;
    }

    private (OutlineItem to, string where, Windows.Foundation.Rect row, double line)? AllowedDrop(double y)
    {
        if (outlinePressed == null) return null;
        var rows = OutlineRows();
        var from = rows.IndexOf(outlinePressed);
        if (from < 0 || DropAt(y) is not { } drop) return null;
        // Not into the dragged heading's own section (the page would refuse it), nor where it is already.
        var to = rows.IndexOf(drop.to);
        if (to >= from && to < SectionEnd(rows, from)) return null;
        return drop;
    }

    private void ShowOutlineDrop((OutlineItem to, string where, Windows.Foundation.Rect row, double line)? drop)
    {
        OutlineDropLine.Visibility = OutlineDropInto.Visibility = Visibility.Collapsed;
        if (drop is not { } d) return;
        if (d.where == "inside")
        {
            Canvas.SetLeft(OutlineDropInto, d.row.Left + 2);
            Canvas.SetTop(OutlineDropInto, d.row.Top + 1);
            OutlineDropInto.Width = Math.Max(0, d.row.Width - 4);
            OutlineDropInto.Height = Math.Max(0, d.row.Height - 2);
            OutlineDropInto.Visibility = Visibility.Visible;
            return;
        }
        Canvas.SetLeft(OutlineDropLine, d.row.Left + 8);
        Canvas.SetTop(OutlineDropLine, d.line - 1);
        OutlineDropLine.Width = Math.Max(0, d.row.Width - 16);
        OutlineDropLine.Visibility = Visibility.Visible;
    }

    /// <summary>The page's answer to MoveSection: moved (the outline comes with the edit), or not and why.</summary>
    private void OnSectionMoved(JsonNode? args)
    {
        var moved = args?["ok"]?.GetValue<bool>() == true;
        FollowOutlineAfterMove(moved, args?["from"]?.ToString());
        if (moved) { Services.Log.Write($"outline: section {args?["from"]} moved"); return; }
        var reason = args?["reason"]?.ToString();
        var heading = args?["heading"]?.ToString();
        var level = args?["level"]?.GetValue<int>();
        var to = args?["to"]?.GetValue<int>();
        // The heading's text stays out of the log (the document's words); its level does not.
        Services.Log.Write($"outline: section not moved ({reason}{(level != null ? $": level {level} -> {to}" : "")})");
        var text = reason switch
        {
            "tooDeep" when !string.IsNullOrEmpty(heading) && level is { } from && to is > 6 => Loc.Format("OutlineMoveTooDeepNamed", heading, from, to),
            "tooDeep" => Loc.Get("OutlineMoveTooDeep"),
            "ownSection" => Loc.Get("OutlineMoveIntoItself"),
            _ => null,
        };
        if (text != null) DispatcherQueue.TryEnqueue(() => StatusText.Text = text);
    }
}
