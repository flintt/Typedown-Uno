using Microsoft.UI.Xaml.Input;
using Typedown.Uno.Services;
using Typedown.Uno.ViewModels;
using Windows.System;

namespace Typedown.Uno;

// ---- File > Quick open (Ctrl+P): a box listing files, filtered as you type (Typedown 4a65ce39c, 22c478350, 05d9e5079,
// fda4eb3af) ----
// As Typedown's QuickOpenDialog: a few letters of a name, in order not necessarily together, find files of the side
// pane's folder (walked as the folder search walks it, off the UI thread) and the ones opened lately - here the open
// tabs' files too, first; Up and Down choose, Enter (or a click) opens, Esc closes. The ranking is Services.QuickOpen's.
public sealed partial class MainPage
{
    private bool quickOpenShown;

    // The file chosen opened in a tab, as Open opens one. Asked twice quickly, one box.
    private async Task QuickOpenAsync()
    {
        if (quickOpenShown || tabs == null) return;
        quickOpenShown = true;
        try
        {
            var path = await PickQuickOpenAsync();
            Services.Log.Write(path == null ? "quick open: closed with no file" : $"quick open: '{Path.GetFileName(path)}' chosen");
            if (path != null && tabs != null) await tabs.OpenFileAsync(path);
        }
        catch (Exception ex)
        {
            Services.Log.Error("quick open", ex);
        }
        finally
        {
            quickOpenShown = false;
        }
    }

    // The folder whose files are offered: the side pane's, else the document's own.
    private string? QuickOpenFolder() =>
        new[] { workFolder, document?.FilePath is { } file ? Path.GetDirectoryName(file) : null }
            .FirstOrDefault(f => !string.IsNullOrEmpty(f) && Directory.Exists(f));

    private async Task<string?> PickQuickOpenAsync()
    {
        var root = QuickOpenFolder();
        var candidates = new List<QuickOpenCandidate>();
        var box = new TextBox { PlaceholderText = Loc.Get("QuickOpenPlaceholder") };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(box, "QuickOpenBox");
        var results = new ListView { Height = 360, SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = true };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(results, "QuickOpenList");
        results.ItemTemplate = (DataTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load(
            "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
            "<StackPanel Padding='0,4'><TextBlock Text='{Binding Name}' TextTrimming='CharacterEllipsis'/>" +
            "<TextBlock Text='{Binding Relative}' FontSize='12' Opacity='0.65' TextTrimming='CharacterEllipsis'/></StackPanel></DataTemplate>");
        var status = new TextBlock { FontSize = 12, Opacity = 0.65 };
        var content = new Grid { Width = 520, RowSpacing = 8 };
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(results, 1);
        Grid.SetRow(status, 2);
        content.Children.Add(box);
        content.Children.Add(results);
        content.Children.Add(status);
        var dialog = new ContentDialog
        {
            Title = Loc.Get("CmdQuickOpen"),
            Content = content,
            CloseButtonText = Loc.Get("Cancel"),
            XamlRoot = XamlRoot,
            RequestedTheme = DialogTheme,
        };
        string? picked = null;
        void Refresh()
        {
            var found = QuickOpen.Rank(box.Text, candidates);
            results.ItemsSource = found;
            if (found.Count > 0) results.SelectedIndex = 0;
            status.Text = found.Count == 0 ? Loc.Get("QuickOpenNone") : "";
        }
        void Pick(QuickOpenCandidate? candidate)
        {
            if (candidate == null) return;
            picked = candidate.Path;
            dialog.Hide();
        }
        box.TextChanged += (_, _) => Refresh();
        // Handled ones too: the box takes Up and Down for its caret, and the dialog Enter for its button.
        box.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            var count = (results.ItemsSource as IList<QuickOpenCandidate>)?.Count ?? 0;
            switch (e.Key)
            {
                case VirtualKey.Down when count > 0:
                    results.SelectedIndex = Math.Min(count - 1, results.SelectedIndex + 1);
                    results.ScrollIntoView(results.SelectedItem);
                    e.Handled = true;
                    break;
                case VirtualKey.Up when count > 0:
                    results.SelectedIndex = Math.Max(0, results.SelectedIndex - 1);
                    results.ScrollIntoView(results.SelectedItem);
                    e.Handled = true;
                    break;
                case VirtualKey.Enter:
                    Pick(results.SelectedItem as QuickOpenCandidate);
                    e.Handled = true;
                    break;
            }
        }), true);
        results.ItemClick += (_, e) => Pick(e.ClickedItem as QuickOpenCandidate);
        // The keyboard in the box, not on the dialog's button (Enter there was Cancel in Typedown).
        dialog.Opened += (_, _) => box.Focus(FocusState.Keyboard);

        // The open tabs' files and the ones opened lately at once, in that order; the folder's when it has been walked.
        var known = new HashSet<string>(PathIdentity.Comparer);
        var shown = tabs?.Tabs.Select(t => t == tabs.ActiveTab ? document?.FilePath : t.FilePath) ?? Enumerable.Empty<string?>();
        foreach (var path in shown.Concat(settings.RecentFiles))
            if (!string.IsNullOrEmpty(path) && known.Add(path) && File.Exists(path)) candidates.Add(QuickOpen.Candidate(path, root, recent: true));
        Refresh();
        var listing = new CancellationTokenSource();
        _ = Task.Run(() =>
        {
            List<string> folder;
            try { folder = QuickOpen.Files(root, name => FolderItem.MarkdownExtensions.Contains(Path.GetExtension(name)), listing.Token); }
            catch (OperationCanceledException) { return; }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (listing.IsCancellationRequested) return;
                candidates.AddRange(folder.Where(known.Add).Select(p => QuickOpen.Candidate(p, root, recent: false)));
                if (folder.Count >= QuickOpen.MaxFiles) Services.Log.Write($"quick open: the folder has more than {QuickOpen.MaxFiles} files; the first are offered");
                Refresh();
            });
        }, listing.Token);
        try { await ShowDialogAsync(dialog); }
        finally { listing.Cancel(); }
        return picked;
    }
}
