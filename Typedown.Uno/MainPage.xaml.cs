using System.Runtime.InteropServices.WindowsRuntime;
using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using Typedown.Uno.Services;
using Typedown.Uno.ViewModels;
using Typedown.Uno.Views;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.System;

namespace Typedown.Uno;

public sealed partial class MainPage : Page, DocumentViewModel.IHostUi
{
    private const string EditorHost = "typedown.editor";

    /// <summary>What a freshly created window should open.</summary>
    /// <param name="MoreFiles">Further files opened together with <paramref name="File"/> (several selected in Finder), each in a tab.</param>
    public sealed record StartupOptions(string? File, bool RestoreSession, string Marker, IReadOnlyList<string>? MoreFiles = null);

    private StartupOptions options = new(null, false, "");
    private Window? window;
    private IntPtr nativeWindow;

    private DispatcherTimer? activationWatch;
    private bool watchedActive;
    // A window starts with the keyboard in its editor.
    private bool editorHadKeyboard = true;
    private int refocusTicks;
    // Dialogs up in this window: the keyboard is theirs, and the editor is not given it back under them.
    private int openDialogs;

    /// <summary>
    /// Gives the keyboard back to the editor when this window becomes active again, if the editor had it when the
    /// window was left. Uno raises no Activated when the window manager activates the window (another window closed,
    /// the reader switched), and the window manager gives the keyboard to the app's window, never to the web view's:
    /// keys went nowhere until a click. So the window manager's active window is watched, and while this window is
    /// active, whether the keyboard is the editor's (a field of the page keeps it: nothing is taken from there).
    /// The same tick puts the editor back when another window has taken it out (see NativeHosts).
    /// </summary>
    private void WatchActivation()
    {
        if (!OperatingSystem.IsLinux() || activationWatch != null) return;
        activationWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        activationWatch.Tick += (_, _) =>
        {
            var own = NativeWindow();
            if (own == IntPtr.Zero) return;
            Services.NativeHosts.Repair(EditorView);
            var active = Services.X11Window.ActiveWindow() == own;
            var editor = Services.WebViewCaret.WindowOf(EditorView);
            if (active && !watchedActive)
            {
                Services.WebViewCaret.SetActive(EditorView, true);
                // The window manager sets the focus on the activated window itself, possibly after this: the hand-over
                // is repeated on the next ticks while the keyboard is not the editor's.
                refocusTicks = editorHadKeyboard ? 3 : 0;
            }
            if (openDialogs > 0)
                refocusTicks = 0;
            else if (active && refocusTicks > 0)
            {
                refocusTicks--;
                if (editor == 0 || (ulong)Services.X11Window.InputFocus() != editor) Services.WebViewCaret.Focus(EditorView);
            }
            else if (active && editor != 0)
                editorHadKeyboard = (ulong)Services.X11Window.InputFocus() == editor;
            watchedActive = active;
        };
        activationWatch.Start();
        if (window != null) window.Closed += (_, _) => activationWatch?.Stop();
    }
    private bool nativeIconApplied;
    private DataPackage? clipboardBatch;
    private DateTime clipboardBatchTime;
    private string? pendingClipboardHtml;
    private string? pendingRichCopyId;
    private string? pendingRichCopySource;
    // The text this app last put on the clipboard: pasted back, it is the Markdown it was copied as (PasteClipboardTextAsync).
    private static string? lastCopiedText;

    private readonly AppSettings settings = AppSettings.Current;
    private EditorTransport? transport;
    private DocumentViewModel? document;
    private TabsViewModel? tabs;
    private string? startupFile;
    private string? workFolder;
    private FolderItem? folderRoot;
    private DocumentTab? contextMenuTab;
    private readonly ObservableCollection<FavoriteItem> favoriteItems = [];
    private CancellationTokenSource? pendingSingleClick;
    private CancellationTokenSource? searchCts;
    private ObservableCollection<SearchResultItem>? searchVisibleResults;
    private readonly List<SearchResultItem> searchNameResults = [];
    private readonly List<SearchResultItem> searchContentResults = [];
    private SearchResultItem? searchNamesGroup;
    private SearchResultItem? searchContentsGroup;
    private bool searchNamesExpanded = true;
    private bool searchContentsExpanded = true;
    private bool suppressTabSelection;
    private bool documentFindOpen;
    private string? findDocumentId;
    private bool homeVisible;
    private string? homeDismissedDocumentId;
    private int homeDismissedLoadId = -1;
    private int homeVersion;
    private bool closing;

    // Local automation: this window as the API sees it, and what its title says about connected programs.
    private Automation.AutomationWindow? automationWindow;
    private readonly TaskCompletionSource automationStartup = new(TaskCreationOptions.RunContinuationsAsynchronously);
    // Set once the startup documents are in the tabs: the editor's first GetSettings waits for it (see OnLoaded).
    private readonly TaskCompletionSource documentsStaged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool automationConnected;
    private string? automationNotice;

    public MainPage()
    {
        Loc.Apply(settings.Language);
        this.InitializeComponent();
        FavoritesList.ItemsSource = favoriteItems;
        RefreshFavoritesPane();
        HookOutlineDrag();
        // The menu items show their shortcuts; the page's accelerators need no tooltips of their own (Ctrl+, read
        // "Ctrl+None" in one).
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Loaded += OnLoaded;
        // Files dragged in from the file manager: images go in at the caret, documents open, a folder becomes the
        // work folder (OpenDroppedAsync, as for a drop the page reports). The page takes them over the menu, the tabs,
        // the side pane, the status bar and - through DropOverlay (MainPage.xaml says why it is there) - the editor.
        AllowDrop = true;
        DragOver += OnFilesDragOver;
        Drop += OnFilesDrop;
    }

    private void OnFilesDragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.Handled = true;
    }

    private async void OnFilesDrop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var paths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            Services.Log.Write($"drop: {paths.Count} item(s)");
            if (paths.Count > 0) await OpenDroppedAsync(paths);
        }
        catch (Exception ex)
        {
            Services.Log.Error("drop", ex);
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is StartupOptions startup) options = startup;
        startupFile = options.File;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        // The document model is built first and never depends on the web view: if the editor fails to come up
        // (missing WebKitGTK, a stalled native initialization) the shell must still be usable and say why.
        window = App.WindowFor(XamlRoot) ?? App.MainWindow;
        // This window's X11 id (Uno exposes no handle). It may not exist yet, so the lookup is retried later.
        NativeWindow();
        // Where it was the last time (MainPage.WindowPlacement), once its X11 window is there; kept as it moves from then on.
        _ = PlaceWindowAsync();
        if (window != null) window.Activated += (_, args) =>
        {
            PublishNativeChrome();
            // The caret follows the app window's activation (see WebViewCaret).
            Services.WebViewCaret.SetActive(EditorView, args.WindowActivationState != Windows.UI.Core.CoreWindowActivationState.Deactivated);
        };
        WatchActivation();
        ApplyStrings();
        HookTabBarWheel();
        BuildMenus();
        ApplyTheme(post: false);
        ApplySidePane();
        transport = new EditorTransport(PostToEditor);
        document = new DocumentViewModel(transport, this, settings);
        tabs = new TabsViewModel(document, settings);
        // A file open in another window is shown there, whichever way it is opened here (the Open dialog, the recent
        // list, the folder pane, a drop, a link, a file handed over by another launch): never in two windows at once.
        tabs.ShownElsewhere = path => App.ShowWhereOpen(path, this) != null;
        WireHistoryItems(); // the menus were built before the document existed
        document.PropertyChanged += (_, e) => DispatcherQueue.TryEnqueue(() =>
        {
            UpdateTitle();
            // Switching tabs restores a document rather than opening one, so the tree hears about it here.
            if (e.PropertyName == nameof(DocumentViewModel.FilePath))
            {
                FollowDocumentFolder(document.FilePath);
                UpdateFolderRevealButton();
            }
            if (e.PropertyName is nameof(DocumentViewModel.FilePath) or nameof(DocumentViewModel.Saved)) _ = RefreshHomeAsync();
            if (e.PropertyName is nameof(DocumentViewModel.FilePath) or nameof(DocumentViewModel.FileFormat)) UpdateFileFormatText();
            // Saved (by hand, automatically, another tab shown) or another file: its time on disk read again.
            if (e.PropertyName is nameof(DocumentViewModel.FilePath) or nameof(DocumentViewModel.Saved) or nameof(DocumentViewModel.FileFormat)) UpdateLastSaved();
        });
        document.RunOnUi += work => DispatcherQueue.TryEnqueue(async () => await work());
        document.FileOpened += path => DispatcherQueue.TryEnqueue(() => OnFileOpened(path));
        tabs.TabsChanged += () => DispatcherQueue.TryEnqueue(UpdateTabBar);
        tabs.PropertyChanged += (_, _) => DispatcherQueue.TryEnqueue(UpdateTabBar);
        TabBar.TabItemsSource = tabs.Tabs;
        settings.PropertyChanged += OnSettingChanged;
        // A copy the clipboard never took (another program held it for the whole retry): said in the status bar, not in
        // a dialog over the document (Typedown's card).
        Services.ClipboardWrite.GaveUp += OnClipboardWriteGaveUp;
        // The settings are one object shared by every window, so a page that goes away has to take its handlers
        // with it — otherwise the next settings change runs them against a window that no longer exists.
        Unloaded += (_, _) =>
        {
            DetachFromSettings();
            activationWatch?.Stop();
            if (automationWindow != null) Automation.AutomationWindows.Unregister(automationWindow);
        };
        RegisterHostFunctions(transport);
        transport.MessageReceived += OnEditorMessage;
        RegisterForAutomation();

        // The web view and the editor page come up while the documents are staged and the folder tree is built,
        // rather than after: the page needs about half a second of its own before it asks for anything. Its first
        // GetSettings carries the active document, so that reply waits for documentsStaged.
        var editorStarted = StartEditorAsync();
        string? sessionFolder = null;
        try
        {
            if (startupFile != null)
            {
                // One after another, each waiting for the one before (TabsViewModel.OpenFilesAsync): opened straight off,
                // one was refused while the tab strip's selection of its own was taken for a tab change.
                await tabs.OpenFilesAsync(new[] { startupFile }.Concat(options.MoreFiles ?? Array.Empty<string>()));
            }
            else
            {
                // Only the window opened at startup restores the session; further windows start empty.
                switch (options.RestoreSession ? settings.FileStartupAction : FileStartupAction.NewFile)
                {
                    case FileStartupAction.RestoreSession:
                        sessionFolder = await tabs.RestoreSessionAsync();
                        break;
                    case FileStartupAction.OpenLast:
                        var last = settings.RecentFiles.FirstOrDefault(File.Exists);
                        if (last != null) await tabs.OpenFileAsync(last);
                        break;
                }
            }
        }
        finally
        {
            documentsStaged.TrySetResult(); // a file that failed to open must not keep the editor waiting
        }
        var startFolder = settings.FolderStartupAction switch
        {
            FolderStartupAction.OpenFixed => settings.StartupFolder,
            FolderStartupAction.OpenLast => sessionFolder ?? settings.LastFolder,
            _ => null,
        };
        if (startFolder != null && Directory.Exists(startFolder)) SetWorkFolder(startFolder);
        if (workFolder == null && document.FilePath != null) SetWorkFolder(Path.GetDirectoryName(document.FilePath)!);
        ApplyStatusBar();
        ApplyReadOnlyBadge();
        UpdateTitle();
        UpdateTabBar();
        HookWindowClosing();
        PublishNativeChrome();
        HookWheelFallback();
        automationStartup.TrySetResult();

        await editorStarted;
    }

    /// <summary>
    /// Brings the web view up. <c>EnsureCoreWebView2Async</c> is only awaited with a timeout: on some Linux setups
    /// it never completes even though the native view works, so the code falls back to waiting for the control to
    /// publish its CoreWebView2 and, failing that, still navigates (Uno creates the view when Source is set).
    /// </summary>
    private async Task StartEditorAsync()
    {
        Services.Log.Write("initializing web view");
        try
        {
            var ensure = EditorView.EnsureCoreWebView2Async().AsTask();
            if (await Task.WhenAny(ensure, Task.Delay(TimeSpan.FromSeconds(5))) != ensure)
                Services.Log.Write("EnsureCoreWebView2Async did not complete in 5s, continuing");
            else
                await ensure;
        }
        catch (Exception ex)
        {
            Services.Log.Error("EnsureCoreWebView2Async failed", ex);
        }

        var core = EditorView.CoreWebView2;
        for (var i = 0; core == null && i < 50; i++)
        {
            await Task.Delay(200);
            core = EditorView.CoreWebView2;
        }
        if (core == null)
        {
            var missing = Services.Log.MissingLinuxLibraries();
            Services.Log.Write($"no CoreWebView2 after 15s; the editor cannot start (missing libs: {(missing.Count == 0 ? "none" : string.Join(", ", missing))})");
            SetStatus(missing.Count > 0
                ? $"Editor failed to start: missing {string.Join(", ", missing)} — run install-linux.sh"
                : $"Editor failed to start — see {Services.Log.Path}");
            return;
        }

        Services.Log.Write("web view initialized");
        core.WebMessageReceived += (_, args) =>
        {
            var raw = EditorTransport.GetRawMessage(args);
            if (raw != null) transport!.OnWebMessage(raw);
        };
        core.NavigationCompleted += (_, args) =>
        {
            editorPageLoaded |= args.IsSuccess;
            Services.Log.Write(args.IsSuccess ? "editor page loaded" : $"navigation failed: {args.WebErrorStatus}");
            // The app window was activated before the page existed; the caret needs the view's window active too.
            if (args.IsSuccess) Services.WebViewCaret.SetActive(EditorView, true);
        };
        core.NavigationCompleted += async (_, args) => { if (args.IsSuccess) { await PostShortcutMap(); await PostContextMenuStrings(); await PostFindStrings(); } };
        var indexPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Editor", "index.html");
        if (OperatingSystem.IsMacOS())
        {
            // Uno's macOS WebView resolves a mapped folder against the bundle's Resources path once the app runs
            // from an .app bundle, and joins the two without a separator (".../Contents/ResourcesAssets/Editor"),
            // so the virtual host never loads there and the page only came up after the 8 s fallback below.
            EditorView.Source = new Uri(indexPath);
            Services.Log.Write($"navigating to the editor page from disk ({indexPath})");
        }
        else
        {
            // The folder is relative to the app directory (Uno's X11 WebView joins it onto the base directory),
            // so it must stay relative — an absolute path would be concatenated onto the base directory.
            core.SetVirtualHostNameToFolderMapping(EditorHost, "Assets/Editor", CoreWebView2HostResourceAccessKind.Allow);
            EditorView.Source = new Uri($"http://{EditorHost}/index.html");
            Services.Log.Write("navigating to the editor page");
        }

        // Fallback: where the virtual host mapping does not take effect, load the page straight from disk. The
        // editor only needs same-origin access to its own folder, which a file:// URL gives it.
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (editorPageLoaded || transport == null) return;
        Services.Log.Write($"virtual host did not load; falling back to {indexPath} (exists={File.Exists(indexPath)})");
        try
        {
            EditorView.Source = new Uri(indexPath);
        }
        catch (Exception ex)
        {
            Services.Log.Error("file fallback failed", ex);
        }
        await Task.Delay(TimeSpan.FromSeconds(8));
        if (editorPageLoaded) return;
        try
        {
            var probe = await EditorView.ExecuteScriptAsync("document.readyState + '|' + location.href");
            Services.Log.Write($"web view probe: {probe}");
        }
        catch (Exception ex)
        {
            Services.Log.Error("web view probe failed", ex);
        }
        var missingLibs = Services.Log.MissingLinuxLibraries();
        SetStatus(missingLibs.Count > 0
            ? $"Editor did not load: missing {string.Join(", ", missingLibs)} — run install-linux.sh"
            : $"Editor did not load — see {Services.Log.Path}");
    }

    private bool editorPageLoaded;
    private string? lastTocJson;
    private JsonNode? latestToc;
    // The heading the editor last reported as current, so the outline can mark it and bring it into view — and
    // re-mark it after the list is rebuilt (a new ItemsSource drops the selection).
    private string? currentOutlineSlug;

    /// <summary>Fills the outline from the most recent editor state (it is only tracked while visible).</summary>
    private void RefreshOutline()
    {
        lastTocJson = latestToc?.ToJsonString();
        OutlineList.ItemsSource = OutlineItem.FromToc(latestToc);
        MarkOutlineCurrent();
    }

    /// <summary>
    /// Marks the heading the reader is at in the outline and scrolls that row into view, following the page as
    /// it scrolls. Selecting the row programmatically does not raise ItemClick, so it never posts ScrollTo back
    /// to the editor — no feedback loop, no twitch.
    /// </summary>
    private void MarkOutlineCurrent()
    {
        if (currentOutlineSlug == null) return;
        if (OutlineList.ItemsSource is not IEnumerable<OutlineItem> items) return;
        OutlineItem? match = null;
        foreach (var it in items) if (it.Slug == currentOutlineSlug) { match = it; break; }
        if (match == null) { OutlineList.SelectedItem = null; return; }
        if (!ReferenceEquals(OutlineList.SelectedItem, match)) OutlineList.SelectedItem = match;
        // Brought into view only when it is not in view, once the list has laid its rows out: a list just given its new
        // rows (an edit's outline) has none yet, and Uno's ScrollIntoView then put the row at the top though it was in
        // view - after a section dragged, the outline scrolled away from where it was let go.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (!ReferenceEquals(OutlineList.SelectedItem, match) || OutlineRowInView(match)) return;
            OutlineList.ScrollIntoView(match);
        });
    }

    private bool OutlineRowInView(OutlineItem item)
    {
        if (OutlineList.ContainerFromItem(item) is not FrameworkElement row || row.ActualHeight <= 0) return false;
        var bounds = row.TransformToVisual(OutlineList).TransformBounds(new Windows.Foundation.Rect(0, 0, row.ActualWidth, row.ActualHeight));
        return bounds.Top >= 0 && bounds.Bottom <= OutlineList.ActualHeight;
    }
    // The file's encoding and line ending in the status bar, as Typedown's shows them ("GB18030 · LF"; a warning sign when
    // the file did not read whole, so nothing saves over it unasked). Nothing for an untitled document: no file was read.
    private void UpdateFileFormatText()
    {
        var format = document?.FileFormat;
        FileFormatText.Text = document?.FilePath == null || format == null ? ""
            : $"{format.EncodingLabel}{(format.LossyDecode ? " ⚠" : "")} · {format.LineEndingLabel}";
    }

    // ---- the status bar's save state and zoom (Typedown efce40aa4, d2fb25afd, 6a7356057) ----------------------------

    private DateTime? lastSaved;
    private int lastSavedAsked;

    // When the file was last saved: its time on disk, read off the UI thread (a network folder can be slow). A later ask
    // (another tab, another save) answered first wins.
    private async void UpdateLastSaved()
    {
        var path = document?.FilePath;
        var asked = ++lastSavedAsked;
        DateTime? when = null;
        if (!string.IsNullOrEmpty(path))
        {
            try { when = await Task.Run(() => File.Exists(path) ? File.GetLastWriteTime(path) : (DateTime?)null); }
            catch (Exception ex) { Services.Log.Write($"status bar: last saved of {Path.GetFileName(path)}: {ex.Message}"); }
        }
        if (asked != lastSavedAsked) return;
        lastSaved = when;
        ShowSaveState();
    }

    private static System.Globalization.CultureInfo InterfaceCulture()
    {
        try { return System.Globalization.CultureInfo.GetCultureInfo(Loc.Language); }
        catch (System.Globalization.CultureNotFoundException) { return System.Globalization.CultureInfo.CurrentCulture; }
    }

    // "Saved · 14:32" (the home page's RecentTime rule), "Not saved · 14:32" with changes since; the tip has the whole date
    // and time. An untitled document: "Not saved" once it has text of its own, nothing while it is blank.
    private void ShowSaveState()
    {
        if (document == null) return;
        var culture = InterfaceCulture();
        var state = document.FilePath == null && document.Saved ? "" : Loc.Get(document.Saved ? "SaveStateSaved" : "SaveStateUnsaved");
        var shown = state + (lastSaved is { } when && state.Length > 0 ? " \u00B7 " + RecentTime.Format(when, DateTime.Now, culture) : "");
        // In the log as it changes (a state and a time, nothing of the document): what the desktop check reads.
        if (shown != SaveStateText.Text) Services.Log.Write($"status bar: save state '{shown}'");
        SaveStateText.Text = shown;
        ToolTipService.SetToolTip(SaveStateText, lastSaved is { } saved ? Loc.Format("SaveStateLastSaved", saved.ToString("F", culture)) : null);
    }

    // The zoom's percent, and each button's tip with its shortcut as set now.
    private void ShowZoom()
    {
        var percent = $"{EditorZoom.Percent(settings.FontSize)}%";
        if (ZoomResetButton.Content as string != percent) Services.Log.Write($"status bar: zoom {percent}");
        ZoomResetButton.Content = percent;
        void Tip(FrameworkElement button, string key, ShortcutCommand command)
        {
            var keys = settings.Shortcuts.Get(command).ToString();
            ToolTipService.SetToolTip(button, keys.Length == 0 ? Loc.Get(key) : $"{Loc.Get(key)} ({keys})");
        }
        Tip(ZoomOutButton, "CmdZoomOut", ShortcutCommand.ZoomOut);
        Tip(ZoomResetButton, "CmdResetZoom", ShortcutCommand.ResetZoom);
        Tip(ZoomInButton, "CmdZoomIn", ShortcutCommand.ZoomIn);
    }

    private void ZoomIn() => settings.FontSize = EditorZoom.In(settings.FontSize);

    private void ZoomOut() => settings.FontSize = EditorZoom.Out(settings.FontSize);

    private void ResetZoom() => settings.FontSize = EditorZoom.DefaultFontSize;

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ZoomOut();

    private void OnZoomInClick(object sender, RoutedEventArgs e) => ZoomIn();

    private void OnZoomResetClick(object sender, RoutedEventArgs e) => ResetZoom();

    private string? pendingWordCount;
    private string? shownWordCount;
    private DispatcherTimer? wordCountTimer;

    private void StartWordCountTimer()
    {
        if (wordCountTimer == null)
        {
            wordCountTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            wordCountTimer.Tick += (_, _) =>
            {
                if (pendingWordCount == shownWordCount)
                {
                    wordCountTimer!.Stop();
                    return;
                }
                shownWordCount = pendingWordCount;
                WordCountText.Text = shownWordCount ?? "";
            };
        }
        if (!wordCountTimer.IsEnabled) wordCountTimer.Start();
    }

    // ---- editor bridge ------------------------------------------------------------------------------------------

    private async Task PostToEditor(string json)
    {
        var script = "window.__unoDeliver(" + JsonSerializer.Serialize(json) + ")";
        var started = DateTime.UtcNow;
        try { await EditorView.ExecuteScriptAsync(script); }
        catch (Exception ex) { Console.Error.WriteLine($"[Typedown.Uno] post to editor failed: {ex.Message}"); }
        var ms = (DateTime.UtcNow - started).TotalMilliseconds;
        if (json.Length > 65536 || ms > 200) Services.Log.Write($"post to editor: {json.Length} chars took {ms:F0} ms");
    }

    private Task Post(string name, object? args) => transport?.PostMessage(name, args) ?? Task.CompletedTask;

    /// <summary>The web view swallows key presses, so it must know which combinations to hand back.</summary>
    private Task PostShortcutMap() => Post("ShortcutMap", new { keys = System.Text.Json.Nodes.JsonNode.Parse(settings.Shortcuts.ForwardedKeysJson()) });

    /// <summary>Labels for the page's own context menu (a host flyout would be drawn behind the native view).</summary>
    private Task PostContextMenuStrings() => Post("ContextMenuStrings", new
    {
        copy = Loc.Get("Copy"),
        copyContent = Loc.Get("CopyContent"),
        copyAsPlainText = Loc.Get("CopyAsPlainText"),
        cut = Loc.Get("Cut"),
        paste = Loc.Get("Paste"),
        selectAll = Loc.Get("SelectAll"),
        undo = Loc.Get("Undo"),
        redo = Loc.Get("Redo"),
        copyAs = Loc.Get("CopyAsMenu"),
        plainText = Loc.Get("PlainTextFormat"),
        pasteAsPlainText = Loc.Get("PasteAsPlainText"),
        // Put in scratchpad, with the scratchpad on (Settings > General); none otherwise, and the page shows no such item.
        putInScratchpad = settings.ScratchpadEnabled ? Loc.Get("PutInScratchpad") : "",
        putInScratchpadKey = settings.ScratchpadEnabled ? settings.Shortcuts.Get(ShortcutCommand.PutInScratchpad).ToString() : "",
        // the items for the object right-clicked (uno-bridge's menuObject)
        copyTable = Loc.Get("CopyTable"),
        table = Loc.Get("TableSubmenu"),
        openLink = Loc.Get("OpenLinkItem"),
        copyLinkAddress = Loc.Get("CopyLinkAddress"),
        editLink = Loc.Get("EditLinkItem"),
        removeLink = Loc.Get("RemoveLink"),
        copyCode = Loc.Get("CopyCodeItem"),
        copyFormula = Loc.Get("CopyFormulaItem"),
        copyDiagram = Loc.Get("CopyDiagramItem"),
        openImageLocation = Loc.Get("OpenImageLocation"),
        // the floating tools the page draws for the editor
        duplicate = Loc.Get("Duplicate"),
        insertBefore = Loc.Get("InsertBefore"),
        insertAfter = Loc.Get("InsertAfter"),
        deleteParagraph = Loc.Get("DeleteParagraph"),
        insertRowAbove = Loc.Get("InsertRowAbove"),
        insertRowBelow = Loc.Get("InsertRowBelow"),
        deleteRow = Loc.Get("DeleteRow"),
        insertColLeft = Loc.Get("InsertColumnLeft"),
        insertColRight = Loc.Get("InsertColumnRight"),
        deleteCol = Loc.Get("DeleteColumn"),
        // Hover tooltips the page draws (uno-bridge looks these up as menuStrings['tip_' + key]).
        tip_CopyContent = Loc.Get("CopyContent"),
        tip_CtrlAndClickOpenLink = Loc.Get("CtrlAndClickOpenLink"),
    });

    /// <summary>Labels for the find and replace bar, which the page draws for the same reason.</summary>
    private Task PostFindStrings() => Post("FindStrings", new
    {
        find = Loc.Get("FindPlaceholder"),
        replaceWith = Loc.Get("ReplaceWith"),
        replace = Loc.Get("ReplaceAction"),
        replaceAll = Loc.Get("ReplaceAll"),
        previous = Loc.Get("FindPrevious"),
        next = Loc.Get("FindNext"),
        close = Loc.Get("Close"),
        results = Loc.Get("FindResultsTitle"),
    });

    /// <summary>Puts the clipboard's text through the editor's paste handler, as Ctrl+V would.</summary>
    private async Task PasteClipboardTextAsync()
    {
        try
        {
            var (text, html) = await ReadClipboardForPasteAsync();
            if (string.IsNullOrEmpty(text)) return;
            await Post("Paste", new { type = "normal", text, html });
        }
        catch (Exception ex)
        {
            Services.Log.Error("paste from clipboard", ex);
        }
    }

    /// <summary>
    /// The clipboard's text, and its HTML when another program put some there, as Ctrl+V pastes them. Text copied from
    /// the editor also carries HTML; handing it over keeps bold, links and the rest. Except for our own copy: its HTML has
    /// the pictures at their absolute file addresses (for Word), and turned back into Markdown that put C:/... where the
    /// document had a relative path. Our copy comes back as the Markdown it was copied as.
    /// </summary>
    private async Task<(string? text, string? html)> ReadClipboardForPasteAsync()
    {
        if (!await ClipboardAnswersAsync()) return (null, null);
        var view = Clipboard.GetContent();
        if (view == null || !view.Contains(StandardDataFormats.Text)) return (null, null);
        var text = await view.GetTextAsync();
        if (string.IsNullOrEmpty(text)) return (null, null);
        string? html = null;
        var ours = lastCopiedText != null && text.Replace("\r\n", "\n") == lastCopiedText.Replace("\r\n", "\n");
        if (!ours && view.Contains(StandardDataFormats.Html))
        {
            try { html = await view.GetHtmlFormatAsync(); } catch { }
            // Windows wraps the fragment in a CF_HTML header; the editor wants the markup only.
            var start = html?.IndexOf("<!--StartFragment-->", StringComparison.OrdinalIgnoreCase) ?? -1;
            var end = html?.IndexOf("<!--EndFragment-->", StringComparison.OrdinalIgnoreCase) ?? -1;
            if (start >= 0 && end > start) html = html![(start + "<!--StartFragment-->".Length)..end];
        }
        return (text, html);
    }

    /// <summary>
    /// File > New from clipboard (Alt+Shift+N), as Typedown's FileViewModel.NewFromClipboardAsync: a new tab, shown, with
    /// what the clipboard holds pasted in as Ctrl+V pastes it - text as it is, a web page's formatting as Markdown - once
    /// the page has the new document (before, the paste went into the one it had), also in reading mode (the page takes
    /// that paste, marked intoNew, and no other there: Typedown 9e4299ecb). With no text there, it says so and makes no tab.
    /// </summary>
    private async Task NewFromClipboardAsync()
    {
        if (tabs == null || document == null) return;
        string? text = null, html = null;
        try { (text, html) = await ReadClipboardForPasteAsync(); }
        catch (Exception ex) { Services.Log.Write($"new from clipboard: the clipboard could not be read: {ex.GetType().Name} {ex.Message}"); }
        if (string.IsNullOrEmpty(text))
        {
            Services.Log.Write("new from clipboard: no text on the clipboard; no tab made");
            var dialog = new ContentDialog
            {
                Title = Loc.Get("CmdNewFromClipboard"),
                Content = new TextBlock { Text = Loc.Get("NoClipboardText"), TextWrapping = TextWrapping.Wrap },
                CloseButtonText = Loc.Get("OK"),
                XamlRoot = XamlRoot,
                RequestedTheme = DialogTheme,
            };
            await ShowDialogAsync(dialog);
            return;
        }
        // A blank untitled document is the new one already (File > New makes no second).
        if (homeVisible && document.IsBlank) { homeDismissedDocumentId = document.DocumentId; homeDismissedLoadId = document.LoadId; await RefreshHomeAsync(); }
        else await tabs.NewTabAsync();
        if (!document.IsBlank) { Services.Log.Write("new from clipboard: no new document (a tab change under way)"); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (document.ConfirmedLoadId < document.LoadId && clock.ElapsedMilliseconds < 10000) await Task.Delay(50);
        Services.Log.Write($"new from clipboard: the new document in the page after {clock.ElapsedMilliseconds} ms; pasting {text.Length} characters{(html != null ? " with HTML" : "")}");
        await Post("Paste", new { type = "normal", text, html, intoNew = true });
        await Post("TakeKeyboard", null);
        editorHadKeyboard = true;
        Services.WebViewCaret.Focus(EditorView);
    }

    /// <summary>
    /// Linux: whether the clipboard's owner says what it offers within a moment. Another program holding the clipboard and
    /// never answering (as Windows' "OpenClipboard failed", Typedown d6df6d4d9) is taken as a clipboard with nothing on
    /// it now - logged, no error, nothing waited for: a read of Uno's or WebKit's would wait for it for half a minute.
    /// </summary>
    private static async Task<bool> ClipboardAnswersAsync()
    {
        if (!Services.GtkClipboard.IsAvailable) return true;
        if (await Services.GtkClipboard.ReadTargetsAsync() != null) return true;
        Services.Log.Write($"clipboard: its owner did not answer within {Services.GtkClipboard.AnswerTimeoutMs} ms (held by another program?); nothing pasted");
        return false;
    }

    /// <summary>
    /// Put in scratchpad (Edit, the page's context menu, Ctrl+Alt+J), as Typedown's EditorViewModel.PutInScratchpad: the
    /// selection as Markdown (the visual editor's as Copy as Markdown has it, the source's as it is) added at the end of
    /// the scratchpad, a blank line before it, and the scratchpad shown with the end of its text in sight. Nothing
    /// selected, or the scratchpad off: nothing. The log says how many characters (none of the text).
    /// </summary>
    private async Task PutInScratchpadAsync()
    {
        if (document == null || !settings.ScratchpadEnabled) return;
        var text = await document.QuerySelectionMarkdownAsync(2000);
        Services.Log.Write($"scratchpad: put in {(text == null ? "nothing (the page did not answer)" : $"{text.Length} characters")}");
        if (!settings.ScratchpadEnabled || !ScratchpadStore.Shared.Append(text)) return;
        Views.ScratchpadWindow.ShowIt();
    }

    /// <summary>Paste with formatting dropped: the same clipboard text, handed over without its HTML.</summary>
    private async Task PasteAsPlainTextAsync()
    {
        try
        {
            if (!await ClipboardAnswersAsync()) return;
            var view = Clipboard.GetContent();
            if (view == null || !view.Contains(StandardDataFormats.Text)) return;
            var text = await view.GetTextAsync();
            if (string.IsNullOrEmpty(text)) return;
            await Post("Paste", new { type = "pasteAsPlainText", text, html = (string?)null });
        }
        catch (Exception ex)
        {
            Services.Log.Error("paste as plain text", ex);
        }
    }

    private void RegisterHostFunctions(EditorTransport t)
    {
        t.Handle("GetSettings", async _ =>
        {
            await documentsStaged.Task;
            document!.EditorReady = true;
            var options = settings.EditorOptions();
            options["themeCss"] = Services.ThemeFiles.Read(settings.CustomTheme);
            options["hideDoneLabel"] = Loc.Get("HideDoneRun"); // a run of done items folded: "{0} hidden · Show"
            foreach (var (key, value) in JsonSerializer.SerializeToNode(document.GetLoadPayload(), EditorTransport.JsonOptions)!.AsObject())
                options[key] = value?.DeepClone();
            return (object?)options;
        });
        t.Handle("GetCurrentTheme", _ => (object?)ThemePayload());
        t.Handle("ContentLoaded", _ => (object?)"");
        t.Handle("GetStringResources", args =>
        {
            // The editor asks for a list of string keys (placeholders, footnote tool, etc.) and expects each
            // mapped to its localized text — the same as the Windows host. Returning {} left them all English.
            var result = new Dictionary<string, string>();
            if (args?["names"] is System.Text.Json.Nodes.JsonArray names)
                foreach (var n in names)
                {
                    var key = n?.GetValue<string>();
                    if (key != null) result[key] = Loc.Get(key);
                }
            return (object)result;
        });
        t.Handle("LoadImage", args => new { url = args?["url"]?.GetValue<string>() ?? "" });
        // The table toolbar's Resize table: the page sends the table's size (rows with the header row, and columns) and
        // takes back the new one, or nothing when cancelled. This answered with what it was sent, under other names
        // (row, column), so the page got no size at all and nothing could be resized.
        t.Handle("ResizeTable", async args => await ResizeTableAsync(args?["rows"]?.GetValue<int>() ?? 0, args?["columns"]?.GetValue<int>() ?? 0));
        t.Handle("SetClipboard", args =>
        {
            // One copy arrives as two calls (text/html then text/plain). A fresh package per call would leave
            // only the last format on the clipboard, so calls close together go into the same package.
            var type = args?["type"]?.GetValue<string>();
            var data = args?["data"]?.ToString() ?? "";
            var now = DateTime.UtcNow;
            // Linux: through GTK, which offers the HTML too (Uno's X11 clipboard is text only, and a word processor
            // got the Markdown source). The HTML waits for the text that follows it.
            if (Services.GtkClipboard.IsAvailable)
            {
                if (type == "text/html") { pendingClipboardHtml = data; clipboardBatchTime = now; return (object?)true; }
                var html = now - clipboardBatchTime < TimeSpan.FromMilliseconds(500) ? pendingClipboardHtml : null;
                pendingClipboardHtml = null;
                lastCopiedText = data;
                if (pendingRichCopyId != null) pendingRichCopySource = data;
                Services.GtkClipboard.SetTextAndHtml(data, html);
                return (object?)true;
            }
            if (clipboardBatch == null || now - clipboardBatchTime > TimeSpan.FromMilliseconds(500))
                clipboardBatch = new DataPackage();
            clipboardBatchTime = now;
            if (type == "text/html") clipboardBatch.SetHtmlFormat(OperatingSystem.IsWindows() && data.Length > 0 ? ToCfHtml(data) : data); else
            {
                clipboardBatch.SetText(data);
                lastCopiedText = data;
                if (pendingRichCopyId != null) pendingRichCopySource = data;
            }
            Services.ClipboardWrite.Set(clipboardBatch);
            return (object?)true;
        });
        // The editor's existing copyBlock path produces the exact Markdown source first. The page then asks for it
        // before adding a table's HTML or a diagram's PNG, so the richer copy still pastes as Markdown here.
        t.Handle("BeginRichCopy", args =>
        {
            pendingRichCopyId = args?["id"]?.GetValue<string>();
            pendingRichCopySource = null;
            return (object?)true;
        });
        t.Handle("CopiedBlockSource", args =>
        {
            var source = args?["id"]?.GetValue<string>() == pendingRichCopyId ? pendingRichCopySource ?? "" : "";
            pendingRichCopyId = null;
            pendingRichCopySource = null;
            return (object?)source;
        });
        async Task<object?> WriteBlockCopy(JsonNode? args, bool requireRich)
        {
            var text = args?["text"]?.GetValue<string>() ?? "";
            var html = args?["html"]?.GetValue<string>();
            var base64 = args?["png"]?.GetValue<string>();
            var mathml = args?["mathml"]?.GetValue<string>();
            byte[]? png = null;
            if (!string.IsNullOrEmpty(base64))
            {
                if (base64.Length > 32_000_000) return (object?)false;
                try { png = Convert.FromBase64String(base64); }
                catch (FormatException) { return (object?)false; }
                if (png.Length < 24 || !png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return (object?)false;
                var width = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
                var height = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
                if (width is <= 0 or > 8000 || height is <= 0 or > 8000) return (object?)false;
            }
            if (text.Length == 0 || (requireRich && string.IsNullOrEmpty(html) && png == null)) return (object?)false;
            try
            {
                if (Services.GtkClipboard.IsAvailable)
                {
                    Services.GtkClipboard.SetRich(text, html, png, mathml);
                }
                else
                {
                    var package = new DataPackage();
                    package.SetText(text);
                    if (!string.IsNullOrEmpty(html)) package.SetHtmlFormat(OperatingSystem.IsWindows() ? ToCfHtml(html) : html);
                    if (png != null)
                    {
                        var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                        await stream.WriteAsync(png.AsBuffer());
                        stream.Seek(0);
                        package.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));
                        // Word prefers text over a bitmap alone; an RTF picture makes the pasted block a picture.
                        if (OperatingSystem.IsWindows()) package.SetRtf(PngRtf(png));
                    }
                    if (Services.MathMlClipboard.ToWordFormat(mathml) is { } wordMathml)
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(wordMathml);
                        foreach (var format in new[] { "MathML", "MathML Presentation" })
                        {
                            var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
                            await stream.WriteAsync(bytes.AsBuffer());
                            stream.Seek(0);
                            package.SetData(format, stream);
                        }
                    }
                    Services.ClipboardWrite.Set(package);
                }
                lastCopiedText = text;
                pendingClipboardHtml = null;
                clipboardBatch = null;
                return (object?)true;
            }
            catch (Exception ex)
            {
                Services.Log.Error("copy rich block", ex);
                return (object?)false;
            }
        }
        t.Handle("CopyRichBlock", args => WriteBlockCopy(args, requireRich: true));
        t.Handle("CopyBlock", args => WriteBlockCopy(args, requireRich: false));
        t.Handle("OpenNewWindow", async args =>
        {
            var href = args?.GetValue<string>();
            // A link followed (Ctrl+click, the context menu's Open link - the page's services/linkActions): an address of
            // the web in the browser, as Typedown's MarkdownEditor.OpenNewWindow; only a file next to the document opened here.
            if (Uri.TryCreate(href, UriKind.Absolute, out var web) && web.Scheme is "http" or "https" or "mailto")
            {
                try { await Launcher.LaunchUriAsync(web); } catch (Exception ex) { Services.Log.Error("open link", ex); }
                return null;
            }
            if (!string.IsNullOrEmpty(href) && tabs != null)
            {
                var path = Path.IsPathRooted(href) ? href : Path.GetFullPath(Path.Combine(document!.BasePath, href));
                if (File.Exists(path)) await tabs.OpenFileAsync(path);
            }
            return null;
        });
        t.Handle("ExportCallback", async args =>
        {
            var html = args?["html"]?.GetValue<string>() ?? "";
            var path = args?["context"]?["filePath"]?.GetValue<string>();
            if (path != null)
            {
                await SafeFile.WriteAllTextAtomicAsync(path, html);
                // Exports that are a step towards something else (a PDF, the print dialog) say so by leaving a
                // continuation behind; a plain "Export HTML" has none and just reports where the file went.
                Func<string, Task>? next = null;
                lock (exportContinuations)
                {
                    if (exportContinuations.TryGetValue(path, out var found)) { next = found; exportContinuations.Remove(path); }
                }
                if (next != null)
                {
                    await next(path);
                }
                else
                {
                    SetStatus(Loc.Format("Exported", path));
                    if (settings.OpenFolderAfterExport) OpenContainingFolder(path);
                }
            }
            return (object?)true;
        });
        t.Handle("PrintHTML", _ => (object?)false);
        t.Handle("UnhandledException", args => { Console.Error.WriteLine($"[editor] {args}"); return (object?)null; });
    }

    private static string PngRtf(byte[] png)
    {
        var width = png[16] << 24 | png[17] << 16 | png[18] << 8 | png[19];
        var height = png[20] << 24 | png[21] << 16 | png[22] << 8 | png[23];
        var rtf = new System.Text.StringBuilder(png.Length * 2 + 160);
        rtf.Append(@"{\rtf1\ansi{\pict\pngblip\picw").Append(width).Append(@"\pich").Append(height)
           .Append(@"\picwgoal").Append(width * 15 / 2).Append(@"\pichgoal").Append(height * 15 / 2).Append(' ');
        rtf.Append(Convert.ToHexString(png)).Append("}}");
        return rtf.ToString();
    }

    // Uno's HtmlFormatHelper is not implemented. Windows clipboard HTML needs byte offsets into this UTF-8 payload.
    private static string ToCfHtml(string fragment)
    {
        const string before = "<html><body><!--StartFragment-->";
        const string after = "<!--EndFragment--></body></html>";
        const string template = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var headerLength = System.Text.Encoding.UTF8.GetByteCount(string.Format(System.Globalization.CultureInfo.InvariantCulture, template, 0, 0, 0, 0));
        var startFragment = headerLength + System.Text.Encoding.UTF8.GetByteCount(before);
        var endFragment = startFragment + System.Text.Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + System.Text.Encoding.UTF8.GetByteCount(after);
        var header = string.Format(System.Globalization.CultureInfo.InvariantCulture, template, headerLength, endHtml, startFragment, endFragment);
        return header + before + fragment + after;
    }

    private void OnEditorMessage(string name, JsonNode? args)
    {
        switch (name)
        {
            case "FileLoaded":
                Services.Log.Write($"editor handshake done ({(args?["same"]?.GetValue<bool>() == true ? "unchanged" : "text returned")})");
                DispatcherQueue.TryEnqueue(UpdateTitle);
                DispatcherQueue.TryEnqueue(async () =>
                {
                    await Post("FindDocument", new { documentId = document?.DocumentId });
                    await RefreshHomeAsync();
                    if (documentFindOpen) await Post("FindRefresh", null);
                });
                break;
            case "HomeAction":
                var homeAction = args?["action"]?.GetValue<string>();
                var homePath = args?["path"]?.GetValue<string>();
                DispatcherQueue.TryEnqueue(async () => await HandleHomeActionAsync(homeAction, homePath));
                break;
            case "DocumentFindToggle":
                var openFindResults = args?["open"]?.GetValue<bool>() == true;
                DispatcherQueue.TryEnqueue(async () => await SetDocumentFindOpenAsync(openFindResults));
                break;
            case "FindResults":
                if (!documentFindOpen || args is not JsonObject) break;
                var resultVersion = args["version"]?.GetValue<int>() ?? -1;
                var resultTotal = args["total"]?.GetValue<int>() ?? 0;
                var resultEntries = args["entries"]?.AsArray().Select((entry, index) =>
                {
                    var line = entry?["text"]?.GetValue<string>() ?? "";
                    var start = Math.Clamp(entry?["start"]?.GetValue<int>() ?? 0, 0, line.Length);
                    var end = Math.Clamp(entry?["end"]?.GetValue<int>() ?? start, start, line.Length);
                    var preview = line[..start] + "【" + line[start..end] + "】" + line[end..];
                    return new DocumentFindResult(index, resultVersion, preview);
                }).ToArray() ?? [];
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!documentFindOpen) return;
                    DocumentFindResults.ItemsSource = resultEntries;
                    DocumentFindResults.SelectedItem = null;
                    DocumentFindStatus.Text = resultTotal == 0 ? Loc.Get("NoResults")
                        : resultTotal > resultEntries.Length ? Loc.Format("FindResultsCapped", resultTotal, resultEntries.Length)
                        : Loc.Format("SearchHits", resultTotal);
                });
                break;
            case "FindState":
                if (!documentFindOpen) break;
                var selectedIndex = args?["index"]?.GetValue<int>() ?? -1;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (DocumentFindResults.ItemsSource is not DocumentFindResult[] items) return;
                    DocumentFindResults.SelectedItem = selectedIndex >= 0 && selectedIndex < items.Length ? items[selectedIndex] : null;
                    if (DocumentFindResults.SelectedItem != null) DocumentFindResults.ScrollIntoView(DocumentFindResults.SelectedItem);
                });
                break;
            case "FindHold":
                // After a step to a match, the page kept its block in the window while the rest of a long document was drawn,
                // and put it back once (Typedown c3374386f): what had moved the page, for the log, as Typedown's.
                Services.Log.Write($"find hold: the match's block left the window, put back: {args?.ToJsonString()}");
                break;
            case "LoadDrawn":
                // Numeric timings only: the report also carries a scroll anchor that can contain document text.
                Services.Log.Write($"editor first paint: {args?["firstPaintMs"]} ms, {args?["chars"]} chars, progressive={args?["progressive"]}");
                break;
            case "LoadDrawnWhole":
                Services.Log.Write($"editor fully drawn: {args?["ms"]} ms in {args?["slices"]} slices");
                break;
            case "HistoryRequested":
                // The newer editor delegates Ctrl+Z/Y in both modes to the document's single undo history.
                // Ignore a request queued just before a tab switch instead of undoing the next document.
                var historyDocumentId = document?.DocumentId;
                var redo = args?["redo"]?.GetValue<bool>() == true;
                DispatcherQueue.TryEnqueue(async () =>
                {
                    if (document == null || document.DocumentId != historyDocumentId || !document.FileLoaded || settings.ReadOnly) return;
                    if (redo) await document.RedoAsync();
                    else await document.UndoAsync();
                });
                break;
            case "StateChange":
                // The editor sends the outline once per load, then omits it on ordinary keystrokes.
                // A late report from the previous tab must not replace the visible tab's outline or word count.
                if (args?["loadId"] is JsonValue stateLoad && stateLoad.TryGetValue<int>(out var stateLoadId)
                    && stateLoadId != document?.LoadId) break;
                // Fires on every keystroke: only touch the UI for what is actually visible, and never rebuild the
                // outline for an unchanged table of contents (rebuilding a ListView per keystroke is expensive).
                var state = args?["state"];
                if (settings.StatusBarOpen)
                {
                    var count = state?["wordCount"]?[settings.WordCountMethod switch
                    {
                        WordCountMethod.Characters => "character",
                        WordCountMethod.Paragraphs => "paragraph",
                        _ => "word",
                    }];
                    // Writing the status bar on every keystroke repaints the window; the count is only informative,
                    // so it is coalesced (a full repaint per character is the single most expensive thing here).
                    if (count != null)
                    {
                        pendingWordCount = Loc.Format("Words", count);
                        DispatcherQueue.TryEnqueue(StartWordCountTimer);
                    }
                }
                // Keep the last table of contents so switching to the outline shows it without waiting for an edit.
                if (args?["tocUnchanged"]?.GetValue<bool>() != true) latestToc = state?["toc"];
                // The visual editor's current heading is the caret's (the report's cur), as Typedown's outline marks it;
                // reading mode's follows the page as it scrolls (OutlineCurrent), which the caret there would not. None
                // when a selection spans two sections: the mark stays.
                if (!settings.ReadOnly && state?["cur"]?["slug"]?.GetValue<string>() is string caretSlug)
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (caretSlug == currentOutlineSlug) return;
                        currentOutlineSlug = caretSlug;
                        MarkOutlineCurrent();
                    });
                if (settings.SidePaneOpen && settings.SidePanePage == 1 && !searchOpen)
                {
                    var tocJson = latestToc?.ToJsonString();
                    if (tocJson != null && tocJson != lastTocJson)
                    {
                        lastTocJson = tocJson;
                        var items = OutlineItem.FromToc(latestToc);
                        DispatcherQueue.TryEnqueue(() => { OutlineList.ItemsSource = items; MarkOutlineCurrent(); });
                    }
                }
                break;
            case "OutlineCurrent":
                // The editor reports the heading the reader is at as the page scrolls (both edit and reading
                // mode). Mark it in the outline and keep that row in view. A slug from a stale load, or one not
                // in the current table of contents, simply finds no match and is ignored.
                if (args?["loadId"] is not JsonValue outlineLoad || !outlineLoad.TryGetValue<int>(out var outlineLoadId)
                    || outlineLoadId != document?.LoadId) break;
                var curSlug = args?["slug"]?.GetValue<string>();
                DispatcherQueue.TryEnqueue(() => { currentOutlineSlug = curSlug; MarkOutlineCurrent(); });
                break;
            case "OpenURI":
                var uri = args?["uri"]?.GetValue<string>();
                if (uri != null) DispatcherQueue.TryEnqueue(async () => { try { await Launcher.LaunchUriAsync(new Uri(uri)); } catch { } });
                break;
            case "FilesDropped":
                var dropped = args?["paths"]?.AsArray().Select(p => p?.GetValue<string>()).Where(p => p != null).Select(p => p!).ToList();
                if (dropped is { Count: > 0 }) DispatcherQueue.TryEnqueue(async () => await OpenDroppedAsync(dropped));
                break;
            case "ClipboardImageRequest":
                DispatcherQueue.TryEnqueue(async () => await InsertClipboardImageAsync());
                break;
            case "PasteKeyPressed":
                // Ctrl+V (or Shift+Insert) in the page, taken by uno-bridge.js before WebKit's own paste, which reads the
                // clipboard with the page stopped: a program holding the clipboard and never answering held the editor for
                // half a minute. The host reads it, and gives up on an owner that does not answer (ClipboardAnswersAsync).
                var plainKey = args?["plain"]?.GetValue<bool>() == true;
                DispatcherQueue.TryEnqueue(async () => { if (plainKey) await PasteAsPlainTextAsync(); else await PasteClipboardContentAsync(); });
                break;
            case "ClipboardPasteRequest":
                // Some WebKit/X11 combinations expose no DataTransferItem entries, and a picture copied in a browser
                // comes as image/png and text/html with no plain text. Inspecting the native clipboard lets the host
                // distinguish an image from text and keeps text on the repair path.
                Services.Log.Write($"paste through the host (the page saw: {args?["types"]?.ToJsonString() ?? "nothing"})");
                DispatcherQueue.TryEnqueue(async () => await PasteClipboardContentAsync());
                break;
            case "ReplaceImageRequest":
                // The image toolbar's edit button: pick a file, put it where the settings say, and hand the new
                // path back to the editor, which swaps the src of the image that is selected.
                DispatcherQueue.TryEnqueue(async () =>
                {
                    var picked = await PickImageFileAsync();
                    if (picked == null || document == null) return;
                    try
                    {
                        var link = ImagePaths.PlaceImage(picked, document.FilePath, settings);
                        await Post("ImageEditToolbarClick", new { type = "updateImage", attrName = "src", attrValue = link });
                    }
                    catch (Exception ex)
                    {
                        Services.Log.Error("replace image", ex);
                    }
                });
                break;
            case "ClipboardSetText":
                var copyText = args?["text"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(copyText)) DispatcherQueue.TryEnqueue(() =>
                {
                    var package = new DataPackage();
                    package.SetText(copyText);
                    Services.ClipboardWrite.Set(package);
                });
                break;
            case "PasteRequested":
                // The editor caught a paste the browser would have done itself (the bridge normally takes it first).
                DispatcherQueue.TryEnqueue(async () => await PasteClipboardTextAsync());
                break;
            case "ClipboardTextRequest":
                // Paste from the page's context menu: WebKit refuses execCommand('paste'), so the host reads the
                // clipboard and hands the text to the editor's own paste handler. Paste as plain text: the text alone.
                var plainPaste = args?["plain"]?.GetValue<bool>() == true;
                DispatcherQueue.TryEnqueue(async () => { if (plainPaste) await PasteAsPlainTextAsync(); else await PasteClipboardTextAsync(); });
                break;
            case "PutInScratchpad":
                // The page's context menu: Put in scratchpad (the selection taken as Markdown from the page, as Edit's).
                DispatcherQueue.TryEnqueue(async () => await PutInScratchpadAsync());
                break;
            case "OpenImageLocation":
                // The context menu on a picture: the folder it is in, as Typedown's Open Image Location (the document
                // unchanged). Only a file on this computer: the page offers it for no web or embedded picture.
                var imageSrc = args?["src"]?.GetValue<string>();
                var imageBase = document?.BasePath;
                DispatcherQueue.TryEnqueue(() =>
                {
                    var imageFile = LocalImagePath(imageSrc, imageBase);
                    if (imageFile == null || !File.Exists(imageFile)) { SetStatus(Loc.Get("LoadImageFail")); return; }
                    Services.Log.Write("context menu: open image location");
                    OpenContainingFolder(imageFile);
                });
                break;
            case "SectionMoved":
                // A heading dragged in the outline (MoveSection): moved, or refused and why.
                var sectionReply = args?.DeepClone();
                DispatcherQueue.TryEnqueue(() => OnSectionMoved(sectionReply));
                break;
            case "KeyboardContextMenu":
                // The menu key or Shift+F10 in the page: uno-bridge opens its menu at the caret itself (Typedown's host
                // opens its own there on this message).
                break;
            case "ImagePasted":
                var dataUrl = args?["dataUrl"]?.GetValue<string>();
                if (dataUrl != null) DispatcherQueue.TryEnqueue(async () => await InsertPastedImageAsync(dataUrl));
                break;
            // The editor asks the host to draw these; the page draws them instead (a host popup would end up behind
            // the native web view), so they go straight back with the arguments reassembled.
            case "OpenFormatPicker":
            case "OpenImageToolbar":
            case "OpenFrontMenu":
            case "OpenTableTools":
            case "OpenToolTip":
                var floatArgs = args?.DeepClone();
                DispatcherQueue.TryEnqueue(async () => await Post("ShowFloat", new { kind = name, args = floatArgs }));
                break;
            case "VimCommand":
                // Vim's :w, :q, :wq/:x in source mode, as the File menu would (closing asks about unsaved changes).
                var command = args?["command"]?.GetValue<string>();
                DispatcherQueue.TryEnqueue(async () =>
                {
                    try
                    {
                        if (command is "write" or "writeQuit" && document != null && !await document.SaveAsync()) return;
                        if (command is "quit" or "writeQuit" && tabs != null) await tabs.CloseTabAsync(tabs.ActiveTab);
                    }
                    catch (Exception ex) { Services.Log.Write($"vim {command}: {ex.Message}"); }
                });
                break;
            case "HideDoneLog":
                // View > Hide Done Items: its folds changing and a scroll to keep the caret's line (services/hideDone.ts).
                Services.Log.Write($"hide done: {args?["what"]}");
                break;
            case "PageError":
                // A script error in the editor page (uno-bridge.js forwards them): one that unmounts the editor leaves the
                // page blank and deaf to the host, and without this the log only said "the editor is not responding".
                Services.Log.Write($"page error: {args?["message"]} at {args?["source"]}:{args?["line"]}:{args?["column"]}\n{args?["stack"]}");
                break;
            case "Shortcut":
                var key = args?["key"]?.GetValue<string>() ?? "";
                var ctrl = args?["ctrl"]?.GetValue<bool>() ?? false;
                var shift = args?["shift"]?.GetValue<bool>() ?? false;
                var alt = args?["alt"]?.GetValue<bool>() ?? false;
                DispatcherQueue.TryEnqueue(async () => await HandleShortcutAsync(key, ctrl, shift, alt));
                break;
        }
    }

    // ---- images and drops ---------------------------------------------------------------------------------------

    /// <summary>Documents are opened as tabs; images are stored next to the document and linked.</summary>
    /// <summary>
    /// Opens files handed over by another launch of the program (see <see cref="Services.SingleInstance"/>), one after
    /// another (TabsViewModel.OpenFilesAsync). Handed over while this window is still starting, they wait for its own
    /// documents first (30 s at most): before, they were dropped, the window's tabs not made yet.
    /// </summary>
    public async Task OpenExternalFilesAsync(IReadOnlyList<string> paths)
    {
        if (await Task.WhenAny(documentsStaged.Task, Task.Delay(TimeSpan.FromSeconds(30))) != documentsStaged.Task)
            Services.Log.Write("open handed-over files: the window not ready after 30 s; tried anyway");
        if (tabs == null) { Services.Log.Write($"open handed-over files: no document model; {paths.Count} file(s) not opened"); return; }
        try
        {
            await tabs.OpenFilesAsync(paths.Where(File.Exists));
        }
        catch (Exception ex)
        {
            Services.Log.Error("open handed-over file", ex);
        }
    }

    private async Task OpenDroppedAsync(IReadOnlyList<string> paths)
    {
        if (tabs == null || document == null) return;
        // The pictures go into the document the drop was on first, all together (one at the caret, several each in a
        // paragraph of their own: one at a time, each replaced the one before); then the documents open.
        await InsertImageFilesAsync(paths.Where(p => File.Exists(p) && ImagePaths.IsImageFile(p)).ToList());
        foreach (var path in paths)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    SetWorkFolder(path, explicitChoice: true);
                    settings.SidePaneOpen = true;
                    settings.SidePanePage = 0;
                    ApplySidePane();
                }
                else if (ImagePaths.IsImageFile(path))
                {
                    // inserted above
                }
                else if (File.Exists(path))
                {
                    // Several dropped together: each waits for the one before (TabsViewModel.OpenFilesAsync).
                    await tabs.OpenFilesAsync(new[] { path });
                }
            }
            catch (Exception ex)
            {
                Services.Log.Error($"drop {path}", ex);
                await ShowErrorAsync(Loc.Get("Error"), ex.Message);
            }
        }
    }

    /// <summary>
    /// Image files from a drop, in their order: each placed as Settings > Images says (copied, kept or uploaded), then
    /// inserted together - one at the caret, several each in a paragraph of its own (the editor's InsertImages).
    /// </summary>
    private async Task InsertImageFilesAsync(IReadOnlyList<string> paths)
    {
        if (document == null || paths.Count == 0) return;
        if (paths.Count == 1)
        {
            await InsertImageFileAsync(paths[0]);
            return;
        }
        try
        {
            var images = new List<object>();
            foreach (var path in paths)
            {
                var link = settings.ImageAction == ImageInsertAction.Upload
                    ? await UploadOrKeepAsync(path)
                    : ImagePaths.PlaceImage(path, document.FilePath, settings);
                images.Add(new { src = settings.EncodeImageLinks ? ImagePaths.EncodeLink(link) : link, alt = Path.GetFileNameWithoutExtension(path), title = "" });
            }
            await Post("InsertImages", images);
            SetStatus(string.Format(Loc.Get("ImagesInserted"), images.Count));
        }
        catch (Exception ex)
        {
            Services.Log.Error("insert images", ex);
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    private async Task InsertImageFileAsync(string path)
    {
        if (document == null) return;
        try
        {
            var link = settings.ImageAction == ImageInsertAction.Upload
                ? await UploadOrKeepAsync(path)
                : ImagePaths.PlaceImage(path, document.FilePath, settings);
            await PostInsertImage(link, Path.GetFileNameWithoutExtension(path));
            SetStatus(link);
        }
        catch (Exception ex)
        {
            Services.Log.Error("insert image", ex);
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    /// <summary>Routes a paste that WebKit could not inspect through the native clipboard.</summary>
    private async Task PasteClipboardContentAsync()
    {
        try
        {
            if (!await ClipboardAnswersAsync()) return;
            // Linux: the picture through GTK (Uno's X11 clipboard hands out none).
            if (Services.GtkClipboard.IsAvailable && await Services.GtkClipboard.ReadImageAsync() is { } picture)
            {
                await InsertImageBytesAsync(picture.bytes, picture.type switch { "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", "image/bmp" => ".bmp", _ => ".png" });
                return;
            }
            var view = Clipboard.GetContent();
            if (view == null) return;
            if (view.Contains(StandardDataFormats.Bitmap) ||
                view.AvailableFormats.Any(f => f.StartsWith("image/", StringComparison.OrdinalIgnoreCase)))
                await InsertClipboardImageAsync();
            else
                await PasteClipboardTextAsync();
        }
        catch (Exception ex)
        {
            Services.Log.Error("paste from native clipboard", ex);
        }
    }

    /// <summary>Reads an image from the system clipboard (the page could not) and inserts it.</summary>
    private async Task InsertClipboardImageAsync()
    {
        if (document == null) return;
        try
        {
            if (!await ClipboardAnswersAsync()) return;
            var view = Clipboard.GetContent();
            if (view == null) return;
            byte[]? bytes = null;
            var extension = ".png";
            if (view.Contains(StandardDataFormats.Bitmap))
            {
                var reference = await view.GetBitmapAsync();
                using var stream = await reference.OpenReadAsync();
                bytes = await ReadAllAsync(stream);
            }
            else
            {
                // X11 clipboards hand out the raw MIME type instead of the WinRT bitmap format.
                var format = view.AvailableFormats.FirstOrDefault(f => f.StartsWith("image/", StringComparison.OrdinalIgnoreCase));
                if (format == null)
                {
                    Services.Log.Write($"clipboard has no image (formats: {string.Join(", ", view.AvailableFormats)})");
                    return;
                }
                extension = format switch { "image/jpeg" => ".jpg", "image/gif" => ".gif", "image/webp" => ".webp", "image/bmp" => ".bmp", _ => ".png" };
                var data = await view.GetDataAsync(format);
                bytes = data switch
                {
                    byte[] raw => raw,
                    Windows.Storage.Streams.IRandomAccessStream stream => await ReadAllAsync(stream),
                    Windows.Storage.Streams.IBuffer buffer => buffer.ToArray(),
                    string text when text.StartsWith("data:", StringComparison.Ordinal) => ImagePaths.DecodeDataUrl(text)?.bytes,
                    _ => null,
                };
                if (bytes == null)
                {
                    Services.Log.Write($"clipboard image format {format} returned {data?.GetType().Name ?? "null"}");
                    return;
                }
            }
            await InsertImageBytesAsync(bytes, extension);
        }
        catch (Exception ex)
        {
            Services.Log.Error("clipboard image", ex);
        }
    }

    /// <summary>A pasted picture into the document: saved next to it or uploaded, as Settings > Images says.</summary>
    private async Task InsertImageBytesAsync(byte[] bytes, string extension)
    {
        if (document == null) return;
        string link;
        if (settings.ImageAction == ImageInsertAction.Upload)
        {
            // Uploaded from a file of its own, which goes again once the picture is online.
            var temp = Path.Combine(Path.GetTempPath(), $"typedown-clipboard-{DateTime.Now:yyyyMMdd-HHmmss}{extension}");
            await File.WriteAllBytesAsync(temp, bytes);
            try { link = await UploadOrKeepAsync(temp, keepOnFailure: () => ImagePaths.SaveImageBytes(bytes, extension, document.FilePath, settings)); }
            finally { try { File.Delete(temp); } catch { } }
        }
        else link = ImagePaths.SaveImageBytes(bytes, extension, document.FilePath, settings);
        await PostInsertImage(link, "image");
        SetStatus(link);
    }

    private static async Task<byte[]> ReadAllAsync(Windows.Storage.Streams.IRandomAccessStream stream)
    {
        using var input = stream.AsStreamForRead();
        using var output = new MemoryStream(stream.Size > int.MaxValue ? 0 : (int)stream.Size);
        await input.CopyToAsync(output);
        return output.ToArray();
    }

    private async Task InsertPastedImageAsync(string dataUrl)
    {
        if (document == null) return;
        try
        {
            var decoded = ImagePaths.DecodeDataUrl(dataUrl);
            if (decoded == null) return;
            var link = ImagePaths.SaveImageBytes(decoded.Value.bytes, decoded.Value.extension, document.FilePath, settings);
            await PostInsertImage(link, "image");
            SetStatus(link);
        }
        catch (Exception ex)
        {
            Services.Log.Error("paste image", ex);
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".svg" };

    /// <summary>The editor's insertImage takes {alt, src, title} — a bare string inserts an empty image.</summary>
    private Task PostInsertImage(string link, string alt) =>
        Post("InsertImage", new { src = settings.EncodeImageLinks ? ImagePaths.EncodeLink(link) : link, alt, title = "" });

    private async Task InsertImageDialogAsync()
    {
        var path = await PickImageFileAsync();
        if (path != null) await InsertImageFileAsync(path);
    }

    /// <summary>Asks for an image file with whichever picker works on this platform.</summary>
    private async Task<string?> PickImageFileAsync()
    {
        string? path;
        if (UseBuiltInPicker)
        {
            path = await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.OpenFile, null, ImageExtensions);
        }
        else
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.PicturesLibrary };
            foreach (var ext in ImageExtensions) picker.FileTypeFilter.Add(ext);
            InitPicker(picker);
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        return path;
    }

    // ---- menus ------------------------------------------------------------------------------------------------------

    private MenuFlyoutSubItem? recentMenu;
    private MenuFlyoutSubItem? recentFolderMenu;
    private MenuFlyoutSubItem? favoritesMenu;

    private readonly List<System.ComponentModel.PropertyChangedEventHandler> menuToggleHandlers = new();

    /// <summary>The theme entries of the View menu, so the tick can move without rebuilding the menu.</summary>
    private readonly List<(RadioMenuFlyoutItem Item, string? CustomId, AppTheme? BuiltIn)> themeMenuItems = new();

    /// <summary>
    /// The editor is a WebKitGTK view of its own inside the window, and it paints its own background — white —
    /// in whatever a resize or a re-render exposes before the page is drawn again. Painted in the colour the
    /// page itself uses, that moment stops showing up as a white band.
    /// </summary>
    private void ApplyEditorWindowBackground()
    {
        var theme = Services.ThemeFiles.Find(settings.CustomTheme);
        // A theme's "background" is the editor's own colour (see docs/custom-theme.md); without one the built-in
        // theme's editor background is what the web view will paint anyway.
        var colour = Brush(theme?.Background) as SolidColorBrush;
        var (r, g, b) = colour is null
            ? EffectiveTheme switch
            {
                AppTheme.Black => ((byte)0, (byte)0, (byte)0),
                AppTheme.Dark => ((byte)0x27, (byte)0x27, (byte)0x27),
                AppTheme.System when IsDarkTheme => ((byte)0x27, (byte)0x27, (byte)0x27),
                _ => ((byte)0xf9, (byte)0xf9, (byte)0xf9),
            }
            : (colour.Color.R, colour.Color.G, colour.Color.B);
        Services.WebViewBackground.Apply(EditorView, r, g, b);
    }

    /// <summary>
    /// Gives a dialog the colours of the custom theme, so that opening one over a themed window does not drop
    /// back to the built-in palette. A theme that names no colours leaves the dialog as it is; the accent is the
    /// application's (<see cref="ApplyAccentResources"/>).
    /// </summary>
    private void PaintFromTheme(ContentDialog dialog)
    {
        var theme = Services.ThemeFiles.Find(settings.CustomTheme);
        if (theme == null) return;
        var background = Brush(theme.Background) ?? Brush(theme.Surface);
        var foreground = Brush(theme.Foreground) ?? Readable(theme.Surface ?? theme.Background);
        if (background != null) dialog.Background = background;
        if (foreground != null) dialog.Foreground = foreground;
    }

    /// <summary>The settings dialog open while the theme changes takes the new theme, colours and accent.</summary>
    private void RepaintOpenDialog()
    {
        if (settingsDialog is not { } dialog) return;
        dialog.ClearValue(Control.BackgroundProperty);
        dialog.ClearValue(Control.ForegroundProperty);
        PaintFromTheme(dialog);
        dialog.RequestedTheme = DialogTheme;
        Retheme(dialog);
    }

    /// <summary>Through the other theme and back: every theme resource below the element is looked up again.</summary>
    private static void Retheme(FrameworkElement element)
    {
        var requested = element.RequestedTheme;
        element.RequestedTheme = element.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        element.RequestedTheme = requested;
    }

    private static readonly string[] AccentBrushKeys =
        { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush", "AccentControlElevationBorderBrush" };
    private static readonly string[] OnAccentBrushKeys = { "TextOnAccentFillColorPrimaryBrush", "TextOnAccentFillColorSecondaryBrush" };
    private static readonly string[] AccentColorKeys =
        { "SystemAccentColor", "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3", "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3" };

    /// <summary>
    /// The custom theme's accent for every control, in the application's resources: a list's selected item looks
    /// its accent up there once its state changes, whatever its dialog says (a dialog-only accent showed the theme's
    /// colour until the pointer moved, then the system blue). A theme without an accent takes them out again.
    /// </summary>
    private static void ApplyAccentResources(Services.CustomTheme? theme)
    {
        var resources = Application.Current.Resources;
        foreach (var key in AccentBrushKeys.Concat(OnAccentBrushKeys).Concat(AccentColorKeys)) resources.Remove(key);
        if (ParseAccent(theme?.Accent) is not { } accent) return;
        Windows.UI.Color Shade(double amount) => amount >= 0
            ? Windows.UI.Color.FromArgb(255, (byte)(accent.Item1 + (255 - accent.Item1) * amount), (byte)(accent.Item2 + (255 - accent.Item2) * amount), (byte)(accent.Item3 + (255 - accent.Item3) * amount))
            : Windows.UI.Color.FromArgb(255, (byte)(accent.Item1 * (1 + amount)), (byte)(accent.Item2 * (1 + amount)), (byte)(accent.Item3 * (1 + amount)));
        var shades = new[] { 0, .2, .4, .6, -.2, -.4, -.6 };
        for (var i = 0; i < AccentColorKeys.Length; i++) resources[AccentColorKeys[i]] = Shade(shades[i]);
        var accentBrush = new SolidColorBrush(Shade(0));
        resources["AccentFillColorDefaultBrush"] = accentBrush;
        resources["AccentFillColorSecondaryBrush"] = new SolidColorBrush(Windows.UI.Color.FromArgb(230, (byte)accent.Item1, (byte)accent.Item2, (byte)accent.Item3));
        resources["AccentFillColorTertiaryBrush"] = new SolidColorBrush(Windows.UI.Color.FromArgb(204, (byte)accent.Item1, (byte)accent.Item2, (byte)accent.Item3));
        resources["AccentControlElevationBorderBrush"] = accentBrush;
        if (Readable($"#{accent.Item1:x2}{accent.Item2:x2}{accent.Item3:x2}") is { } onAccent)
            foreach (var key in OnAccentBrushKeys) resources[key] = onAccent;
    }

    /// <summary>Opens the document that explains the theme format, which ships next to the app.</summary>
    internal static void OpenThemeDocument()
    {
        try
        {
            Services.ThemeFiles.EnsureFolder();
            var path = File.Exists(Services.ThemeFiles.DocumentPath)
                ? Services.ThemeFiles.DocumentPath
                : System.IO.Path.Combine(Services.ThemeFiles.BundledFolder, "custom-theme.md");
            if (File.Exists(path))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Services.Log.Error("open theme document", ex);
        }
    }

    private void UpdateThemeChecks()
    {
        var custom = settings.CustomTheme;
        foreach (var (item, id, builtIn) in themeMenuItems)
            item.IsChecked = id != null
                ? id == custom
                : string.IsNullOrEmpty(custom) && builtIn == settings.Theme;
    }

    /// <summary>Drops every subscription this page holds on the shared settings.</summary>
    private void OnClipboardWriteGaveUp()
    {
        SetStatus(Loc.Get("ClipboardWriteFailed"));
    }

    private void DetachFromSettings()
    {
        Services.ClipboardWrite.GaveUp -= OnClipboardWriteGaveUp;
        settings.PropertyChanged -= OnSettingChanged;
        foreach (var handler in menuToggleHandlers) settings.PropertyChanged -= handler;
        menuToggleHandlers.Clear();
        Services.X11Window.WheelScrolled -= OnNativeWheel;
    }

    private void BuildMenus()
    {
        foreach (var handler in menuToggleHandlers) settings.PropertyChanged -= handler;
        menuToggleHandlers.Clear();
        KeyboardAccelerators.Clear(); // rebuilt below from the current bindings
        AddTabNumberAccelerators();
        commandActions.Clear();
        MainMenu.Items.Clear();
        var file = new MenuBarItem { Title = Loc.Get("File") };
        file.Items.Add(Item("New", async () => await NewTabOrEditAsync(), ShortcutCommand.NewTab));
        file.Items.Add(Item("NewWindow", () => NewWindow(), ShortcutCommand.NewWindow));
        file.Items.Add(Item("NewFromClipboard", async () => await NewFromClipboardAsync(), ShortcutCommand.NewFromClipboard));
        file.Items.Add(Item("Open", async () => await OpenFileDialogAsync(), ShortcutCommand.Open));
        file.Items.Add(Item("OpenFolder", async () => await OpenFolderDialogAsync(), ShortcutCommand.OpenFolder));
        file.Items.Add(Item("QuickOpen", async () => await QuickOpenAsync(), ShortcutCommand.QuickOpen));
        recentMenu = new MenuFlyoutSubItem { Text = Loc.Get("Recent") };
        file.Items.Add(recentMenu);
        FillRecent();
        recentFolderMenu = new MenuFlyoutSubItem { Text = Loc.Get("RecentFolders") };
        file.Items.Add(recentFolderMenu);
        FillRecentFolders();
        favoritesMenu = new MenuFlyoutSubItem { Text = Loc.Get("Favorites") };
        file.Items.Add(favoritesMenu);
        FillFavorites();
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(Item("Save", async () => { if (document != null) await document.SaveAsync(); }, ShortcutCommand.Save));
        file.Items.Add(Item("SaveAs", async () => { if (document != null) await document.SaveAsAsync(); }, ShortcutCommand.SaveAs));
        file.Items.Add(Item("ImportHtml", async () => await ImportHtmlAsync()));
        file.Items.Add(Item("ExportHtml", async () => await ExportHtmlAsync(), ShortcutCommand.ExportHtml));
        file.Items.Add(Item("ExportPdf", async () => await ExportPdfAsync(), ShortcutCommand.ExportPdf));
        file.Items.Add(Item("ExportImage", async () => await ExportImageAsync()));
        file.Items.Add(Item("PrintPdf", async () => await PrintAsync(), ShortcutCommand.Print));
        file.Items.Add(Item("UploadLocalImages", async () => await UploadLocalImagesAsync(), ShortcutCommand.UploadLocalImages));
        file.Items.Add(Item("ShareHedgeDoc", async () => await ShareToHedgeDocAsync(), ShortcutCommand.ShareHedgeDoc));
        file.Items.Add(new MenuFlyoutSeparator());
        file.Items.Add(Item("Settings", async () => await ShowSettingsAsync(), ShortcutCommand.Settings));
        file.Items.Add(Item("CloseTab", async () => { if (tabs != null) await tabs.CloseTabAsync(tabs.ActiveTab); }, ShortcutCommand.CloseTab));
        file.Items.Add(Item("Exit", async () => await ExitAsync(quit: true), ShortcutCommand.Exit));
        MainMenu.Items.Add(file);

        var edit = new MenuBarItem { Title = Loc.Get("Edit") };
        // Undo lives in the shell: the editor rebuilds its own DOM, so the browser's undo cannot be used.
        // Not in reading mode, where the history's undo replaced the text all the same (an automation client's
        // document.undo still works there, as its writes do).
        undoMenuItem = Item("Undo", async () => { if (document != null && !settings.ReadOnly) await document.UndoAsync(); }, ShortcutCommand.Undo);
        redoMenuItem = Item("Redo", async () => { if (document != null && !settings.ReadOnly) await document.RedoAsync(); }, ShortcutCommand.Redo);
        edit.Items.Add(undoMenuItem);
        edit.Items.Add(redoMenuItem);
        WireHistoryItems();
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(Item("Cut", async () => await Post("Cut", new { type = "normal", copyInfo = (object?)null })));
        edit.Items.Add(Item("Copy", async () => await Post("Copy", new { type = "normal", copyInfo = (object?)null })));
        edit.Items.Add(Item("Paste", async () => await PasteClipboardTextAsync()));
        edit.Items.Add(Item("PasteAsPlainText", async () => await PasteAsPlainTextAsync()));
        edit.Items.Add(Item("DeleteSelection", async () => await Post("DeleteSelection", null)));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(Item("CopyAsPlainText", async () => await Post("Copy", new { type = "copyAsPlainText", copyInfo = (object?)null })));
        edit.Items.Add(Item("CopyAsMarkdown", async () => await Post("Copy", new { type = "copyAsMarkdown", copyInfo = (object?)null })));
        edit.Items.Add(Item("CopyAsHtml", async () => await Post("Copy", new { type = "copyAsHtml", copyInfo = (object?)null })));
        // The selection, as Markdown, at the end of the scratchpad - with it on (Settings > General), as Typedown's editor
        // menu entry and its key (Ctrl+Alt+J); off, neither is there.
        if (settings.ScratchpadEnabled) edit.Items.Add(Item("PutInScratchpad", async () => await PutInScratchpadAsync(), ShortcutCommand.PutInScratchpad));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(Item("Find", () => ShowFind(true), ShortcutCommand.Find));
        edit.Items.Add(Item("FindResultsTitle", async () => { ShowFind(true); await SetDocumentFindOpenAsync(true); }));
        edit.Items.Add(Item("FindNext", async () => await Post("Find", new { action = "next" }), ShortcutCommand.FindNext));
        edit.Items.Add(Item("FindPrevious", async () => await Post("Find", new { action = "prev" }), ShortcutCommand.FindPrevious));
        edit.Items.Add(Item("Replace", () => ShowFind(true, replace: true), ShortcutCommand.Replace));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(Item("SearchInFolder", () => OnSearchButtonClick(this, new RoutedEventArgs()), ShortcutCommand.SearchInFolder));
        edit.Items.Add(new MenuFlyoutSeparator());
        edit.Items.Add(Item("SelectAll", async () => await Post("SelectAll", null), ShortcutCommand.SelectAll));
        MainMenu.Items.Add(edit);

        var paragraph = new MenuBarItem { Title = Loc.Get("Paragraph") };
        var heading = new MenuFlyoutSubItem { Text = Loc.Get("Heading") };
        for (var i = 1; i <= 6; i++)
        {
            var level = i;
            heading.Items.Add(new MenuFlyoutItem { Text = Loc.Format("HeadingN", level) }.OnClick(async () => await Post("UpdateParagraph", $"heading {level}")));
        }
        paragraph.Items.Add(heading);
        paragraph.Items.Add(Item("ParagraphPlain", async () => await Post("UpdateParagraph", "paragraph")));
        paragraph.Items.Add(Item("IncreaseHeading", async () => await Post("UpdateParagraph", "upgrade heading")));
        paragraph.Items.Add(Item("DecreaseHeading", async () => await Post("UpdateParagraph", "degrade heading")));
        paragraph.Items.Add(new MenuFlyoutSeparator());
        paragraph.Items.Add(Item("Table", async () => await InsertTableAsync()));
        paragraph.Items.Add(Item("CodeFences", async () => await Post("UpdateParagraph", "pre")));
        paragraph.Items.Add(Item("MathBlock", async () => await Post("UpdateParagraph", "mathblock")));
        paragraph.Items.Add(Item("Quote", async () => await Post("UpdateParagraph", "blockquote")));
        paragraph.Items.Add(Item("QuoteIncrease", async () => await Post("UpdateParagraph", "blockquote-increase")));
        paragraph.Items.Add(Item("QuoteDecrease", async () => await Post("UpdateParagraph", "blockquote-decrease")));
        // Wraps the paragraph in a <details> block or takes one apart (the page's handleDetailsMenu); there while
        // foldable <details> blocks are on, as in Typedown (b7f61fff1).
        var detailsItem = Item("DetailsBlock", async () => await Post("UpdateParagraph", "details"));
        void ShowDetailsItem() => detailsItem.Visibility = settings.DetailsBlocks ? Visibility.Visible : Visibility.Collapsed;
        ShowDetailsItem();
        void OnDetailsBlocksChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AppSettings.DetailsBlocks)) DispatcherQueue.TryEnqueue(ShowDetailsItem);
        }
        settings.PropertyChanged += OnDetailsBlocksChanged;
        menuToggleHandlers.Add(OnDetailsBlocksChanged);
        paragraph.Items.Add(detailsItem);
        paragraph.Items.Add(new MenuFlyoutSeparator());
        paragraph.Items.Add(Item("OrderedList", async () => await Post("UpdateParagraph", "ol-order")));
        paragraph.Items.Add(Item("UnorderedList", async () => await Post("UpdateParagraph", "ul-bullet")));
        paragraph.Items.Add(Item("TaskList", async () => await Post("UpdateParagraph", "ul-task")));
        paragraph.Items.Add(new MenuFlyoutSeparator());
        var chart = new MenuFlyoutSubItem { Text = Loc.Get("Chart") };
        foreach (var (key, type) in new[] { ("Mermaid", "mermaid"), ("FlowChart", "flowchart"), ("Sequence", "sequence"), ("VegaLite", "vega-lite"), ("PlantUml", "plantuml") })
            chart.Items.Add(Item(key, async () => await Post("UpdateParagraph", type)));
        paragraph.Items.Add(chart);
        paragraph.Items.Add(Item("HorizontalLine", async () => await Post("UpdateParagraph", "hr")));
        paragraph.Items.Add(Item("Toc", async () => await Post("UpdateParagraph", "toc")));
        paragraph.Items.Add(Item("FrontMatter", async () => await Post("UpdateParagraph", "front-matter")));
        paragraph.Items.Add(Item("Footnote", async () => await Post("UpdateParagraph", "footnote")));
        paragraph.Items.Add(Item("LinkReference", async () => await Post("UpdateParagraph", "linkref")));
        paragraph.Items.Add(new MenuFlyoutSeparator());
        paragraph.Items.Add(Item("InsertBefore", async () => await Post("InsertParagraph", "before")));
        paragraph.Items.Add(Item("InsertAfter", async () => await Post("InsertParagraph", "after")));
        MainMenu.Items.Add(paragraph);

        var format = new MenuBarItem { Title = Loc.Get("Format") };
        foreach (var (key, type) in new[] { ("Strong", "strong"), ("Emphasis", "em"), ("Underline", "u"), ("InlineCode", "inline_code"), ("InlineMath", "inline_math"), ("Strikethrough", "del"), ("Highlight", "mark"), ("Hyperlink", "link"), ("Image", "image") })
            format.Items.Add(Item(key, async () => await Post("Format", type)));
        format.Items.Add(Item("InsertImage", async () => await InsertImageDialogAsync(), ShortcutCommand.InsertImage));
        format.Items.Add(new MenuFlyoutSeparator());
        format.Items.Add(Item("ClearFormat", async () => await Post("Format", "clear")));
        MainMenu.Items.Add(format);

        var view = new MenuBarItem { Title = Loc.Get("View") };
        view.Items.Add(Toggle("SourceCode", () => settings.SourceCode, v => settings.SourceCode = v, ShortcutCommand.SourceCode));
        // Focus and typewriter mode both follow the caret, so they mean nothing in reading mode (no caret) or in
        // source mode (a plain text editor): grey them out rather than let them look enabled and do nothing.
        var focusItem = Toggle("FocusMode", () => settings.FocusMode, v => settings.FocusMode = v);
        var typewriterItem = Toggle("Typewriter", () => settings.Typewriter, v => settings.Typewriter = v);
        void UpdateModeAvailability()
        {
            var caretModes = !settings.ReadOnly && !settings.SourceCode;
            focusItem.IsEnabled = caretModes;
            typewriterItem.IsEnabled = caretModes;
        }
        UpdateModeAvailability();
        void OnModeChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(AppSettings.ReadOnly) or nameof(AppSettings.SourceCode))
                DispatcherQueue.TryEnqueue(UpdateModeAvailability);
        }
        settings.PropertyChanged += OnModeChanged;
        menuToggleHandlers.Add(OnModeChanged);
        view.Items.Add(focusItem);
        view.Items.Add(typewriterItem);
        view.Items.Add(Toggle("ReadOnly", () => settings.ReadOnly, v => settings.ReadOnly = v, ShortcutCommand.ReadingMode));
        // What is struck through whole and the ticked tasks folded away, in reading mode and the visual editor - one
        // switch for both, as in Typedown (the page's services/hideDone.ts).
        view.Items.Add(Toggle("HideDone", () => settings.HideDone, v => settings.HideDone = v));
        // The scratchpad's window, the same for every window and tab - there with it on (Settings > General), with its key.
        if (settings.ScratchpadEnabled) view.Items.Add(Item("Scratchpad", Views.ScratchpadWindow.Toggle, ShortcutCommand.Scratchpad));
        view.Items.Add(new MenuFlyoutSeparator());
        view.Items.Add(Toggle("SidePane", () => settings.SidePaneOpen, v => settings.SidePaneOpen = v, ShortcutCommand.SidePane));
        view.Items.Add(Toggle("StatusBar", () => settings.StatusBarOpen, v => settings.StatusBarOpen = v));
        view.Items.Add(Item("FullScreen", ToggleFullScreen, ShortcutCommand.FullScreen));
        view.Items.Add(new MenuFlyoutSeparator());
        view.Items.Add(Item("ZoomIn", ZoomIn, ShortcutCommand.ZoomIn));
        view.Items.Add(Item("ZoomOut", ZoomOut, ShortcutCommand.ZoomOut));
        view.Items.Add(Item("ResetZoom", ResetZoom, ShortcutCommand.ResetZoom));
        view.Items.Add(new MenuFlyoutSeparator());
        view.Items.Add(Item("NextTab", async () => { if (tabs != null) await tabs.SwitchRelativeAsync(1); }, ShortcutCommand.NextTab));
        view.Items.Add(Item("PreviousTab", async () => { if (tabs != null) await tabs.SwitchRelativeAsync(-1); }, ShortcutCommand.PreviousTab));
        view.Items.Add(Item("LastUsedTab", async () => { if (tabs != null) await tabs.SwitchToLastUsedAsync(); }));
        view.Items.Add(new MenuFlyoutSeparator());
        var theme = new MenuFlyoutSubItem { Text = Loc.Get("Theme") };
        themeMenuItems.Clear();
        foreach (var t in Enum.GetValues<AppTheme>())
        {
            var value = t;
            var item = new RadioMenuFlyoutItem { Text = Loc.Get("Theme" + t), GroupName = "theme" };
            item.Click += (_, _) => { settings.CustomTheme = ""; settings.Theme = value; };
            themeMenuItems.Add((item, null, value));
            theme.Items.Add(item);
        }
        // Themes from the themes folder, in the same group as the built-in ones (see docs/custom-theme.md).
        var customThemes = Services.ThemeFiles.List();
        if (customThemes.Count > 0)
        {
            theme.Items.Add(new MenuFlyoutSeparator());
            foreach (var custom in customThemes)
            {
                var id = custom.Id;
                var item = new RadioMenuFlyoutItem { Text = Services.ThemeFiles.DisplayName(custom, customThemes), GroupName = "theme" };
                // One choice, not two: the theme also sets the built-in one it builds on, so the window, the
                // editor and the theme's own CSS can never end up disagreeing about light or dark.
                item.Click += (_, _) => { settings.Theme = custom.Base; settings.CustomTheme = id; };
                themeMenuItems.Add((item, id, null));
                theme.Items.Add(item);
            }
        }
        theme.Items.Add(new MenuFlyoutSeparator());
        var designer = new MenuFlyoutItem { Text = Loc.Get("ThemeDesigner") };
        designer.Click += async (_, _) =>
        {
            try { await Services.ThemeFiles.OpenDesignerAsync(settings.CustomTheme); }
            catch (Exception ex) { Services.Log.Error("open theme designer", ex); }
        };
        theme.Items.Add(designer);
        // Picks up a theme that was just added or edited, without restarting. Rebuilding the menus has to wait
        // until this click is over: the menu would otherwise be torn down while it is still on screen.
        var themeDoc = new MenuFlyoutItem { Text = Loc.Get("ThemeDocument") };
        themeDoc.Click += (_, _) => OpenThemeDocument();
        theme.Items.Add(themeDoc);
        var reload = new MenuFlyoutItem { Text = Loc.Get("ReloadThemes") };
        reload.Click += (_, _) => DispatcherQueue.TryEnqueue(() => { BuildMenus(); ApplyTheme(post: true); });
        theme.Items.Add(reload);
        view.Items.Add(theme);
        UpdateThemeChecks();
        MainMenu.Items.Add(view);

        var help = new MenuBarItem { Title = Loc.Get("Help") };
        help.Items.Add(Item("About", async () => await ShowAboutAsync()));
        MainMenu.Items.Add(help);
    }

    private Action? historyChangedHandler;
    private MenuFlyoutItem? undoMenuItem;
    private MenuFlyoutItem? redoMenuItem;

    /// <summary>
    /// Greys out undo and redo when there is nothing to undo or redo. The menus are built before the document
    /// exists, so this is called again once it does, and on every rebuild after a language change.
    /// </summary>
    private void WireHistoryItems()
    {
        if (document == null || undoMenuItem == null || redoMenuItem == null) return;
        void Update()
        {
            undoMenuItem.IsEnabled = document.History.Undoable;
            redoMenuItem.IsEnabled = document.History.Redoable;
        }
        Update();
        if (historyChangedHandler != null) document.HistoryChanged -= historyChangedHandler;
        historyChangedHandler = () => DispatcherQueue.TryEnqueue(Update);
        document.HistoryChanged += historyChangedHandler;
    }

    private MenuFlyoutItem Item(string key, Action action, ShortcutCommand? command = null)
    {
        var item = new MenuFlyoutItem { Text = Loc.Get(key) };
        item.Click += (_, _) => action();
        if (command != null) BindShortcut(item, command.Value, action);
        return item;
    }

    /// <summary>Shows the binding on the menu item and registers the matching page accelerator.</summary>
    private void BindShortcut(MenuFlyoutItemBase item, ShortcutCommand command, Action action)
    {
        commandActions[command] = action;
        var shortcut = settings.Shortcuts.Get(command);
        if (item is MenuFlyoutItem menuItem) menuItem.KeyboardAcceleratorTextOverride = shortcut.ToString();
        if (shortcut.ToAccelerator() is not { } accelerator) return;
        // Page-scoped: works while the shell has focus. Inside the editor (a native web view) uno-bridge.js
        // forwards the key press instead — see OnEditorMessage("Shortcut").
        var keyboardAccelerator = new KeyboardAccelerator { Key = accelerator.key, Modifiers = accelerator.modifiers };
        keyboardAccelerator.Invoked += (_, e) => { e.Handled = true; action(); };
        KeyboardAccelerators.Add(keyboardAccelerator);
    }

    private readonly Dictionary<ShortcutCommand, Action> commandActions = new();

    private ToggleMenuFlyoutItem Toggle(string key, Func<bool> get, Action<bool> set, ShortcutCommand? command = null)
    {
        var item = new ToggleMenuFlyoutItem { Text = Loc.Get(key), IsChecked = get() };
        item.Click += (_, _) => set(item.IsChecked);
        void Flip() { set(!get()); item.IsChecked = get(); }
        if (command != null) BindShortcut(item, command.Value, Flip);
        void OnChanged(object? _, System.ComponentModel.PropertyChangedEventArgs __) => DispatcherQueue.TryEnqueue(() => item.IsChecked = get());
        settings.PropertyChanged += OnChanged;
        menuToggleHandlers.Add(OnChanged); // dropped when the menus are rebuilt (see BuildMenus)
        return item;
    }

    private void FillRecent()
    {
        if (recentMenu == null) return;
        recentMenu.Items.Clear();
        if (settings.RecentFiles.Count == 0)
        {
            recentMenu.Items.Add(new MenuFlyoutItem { Text = Loc.Get("NoRecent"), IsEnabled = false });
            return;
        }
        foreach (var path in settings.RecentFiles)
        {
            var p = path;
            recentMenu.Items.Add(new MenuFlyoutItem { Text = Path.GetFileName(p) + "  —  " + Path.GetDirectoryName(p) }.OnClick(async () => { if (tabs != null) await tabs.OpenFileAsync(p); }));
        }
        recentMenu.Items.Add(new MenuFlyoutSeparator());
        recentMenu.Items.Add(Item("ClearRecent", () => settings.RecentFiles = new()));
    }

    private void FillRecentFolders()
    {
        if (recentFolderMenu == null) return;
        recentFolderMenu.Items.Clear();
        if (settings.RecentFolders.Count == 0)
        {
            recentFolderMenu.Items.Add(new MenuFlyoutItem { Text = Loc.Get("NoRecent"), IsEnabled = false });
            return;
        }
        foreach (var path in settings.RecentFolders)
        {
            var p = path;
            recentFolderMenu.Items.Add(new MenuFlyoutItem { Text = p, IsEnabled = Directory.Exists(p) }
                .OnClick(() => { SetWorkFolder(p, explicitChoice: true); settings.SidePaneOpen = true; settings.SidePanePage = 0; ApplySidePane(); }));
        }
        recentFolderMenu.Items.Add(new MenuFlyoutSeparator());
        recentFolderMenu.Items.Add(Item("ClearRecent", () => settings.RecentFolders = new()));
    }

    private void FillFavorites()
    {
        if (favoritesMenu == null) return;
        favoritesMenu.Items.Clear();
        if (settings.FavoritePaths.Count == 0)
        {
            favoritesMenu.Items.Add(new MenuFlyoutItem { Text = Loc.Get("NoRecent"), IsEnabled = false });
            return;
        }
        foreach (var path in settings.FavoritePaths)
        {
            var p = path;
            var isFolder = Directory.Exists(p);
            var exists = isFolder || File.Exists(p);
            favoritesMenu.Items.Add(new MenuFlyoutItem { Text = p, IsEnabled = exists }.OnClick(async () =>
            {
                if (isFolder) { SetWorkFolder(p, explicitChoice: true); settings.SidePaneOpen = true; settings.SidePanePage = 0; ApplySidePane(); }
                else if (tabs != null) await tabs.OpenFileAsync(p);
            }));
        }
        favoritesMenu.Items.Add(new MenuFlyoutSeparator());
        favoritesMenu.Items.Add(Item("ClearFavorites", () => settings.FavoritePaths = new()));
    }

    private void RefreshFavoritesPane()
    {
        favoriteItems.Clear();
        foreach (var path in settings.FavoritePaths) favoriteItems.Add(new FavoriteItem(path));
        UpdateFavoritesPane();
    }

    private void UpdateFavoritesPane()
    {
        FavoritesGroup.Visibility = favoriteItems.Count > 0 && settings.SidePanePage == 0 ? Visibility.Visible : Visibility.Collapsed;
        FavoritesList.Visibility = settings.FavoritesExpanded ? Visibility.Visible : Visibility.Collapsed;
        FavoritesChevron.Glyph = settings.FavoritesExpanded ? "\uE70D" : "\uE76C";
    }

    private void OnFavoritesHeaderClick(object sender, RoutedEventArgs e) => settings.FavoritesExpanded = !settings.FavoritesExpanded;

    private async void OnFavoriteClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not FavoriteItem item || !item.Exists) return;
        if (item.IsFolder)
        {
            SetWorkFolder(item.FullPath, explicitChoice: true);
            ApplySidePane();
        }
        else if (tabs != null && !Services.PathIdentity.Same(item.FullPath, document?.FilePath))
            await tabs.OpenFileAsync(item.FullPath, preview: true);
    }

    private async void OnFavoriteDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not FavoriteItem item || item.IsFolder || !item.Exists || tabs == null) return;
        e.Handled = true;
        await tabs.OpenFileAsync(item.FullPath, preview: false);
    }

    private void OnFavoriteRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is not FavoriteItem item) return;
        var menu = new MenuFlyout();
        var remove = new MenuFlyoutItem { Text = Loc.Get("RemoveFavorite") };
        remove.Click += (_, _) => settings.ToggleFavorite(item.FullPath);
        menu.Items.Add(remove);
        var reveal = new MenuFlyoutItem { Text = Loc.Get("RevealInFileManager") };
        reveal.Click += (_, _) => OpenPath(item.IsFolder ? item.FullPath : Path.GetDirectoryName(item.FullPath));
        menu.Items.Add(reveal);
        menu.ShowAt((FrameworkElement)sender, e.GetPosition((UIElement)sender));
        e.Handled = true;
    }

    /// <summary>
    /// Alt+1..9 for the tabs. They are not bindings the user can change, so they are added straight to the
    /// window rather than hung off a menu entry; the editor forwards the same keys when it has the focus.
    /// </summary>
    private void AddTabNumberAccelerators()
    {
        var last = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Number0, Modifiers = Windows.System.VirtualKeyModifiers.Menu };
        last.Invoked += (sender, e) => { e.Handled = true; if (tabs != null) _ = tabs.SwitchToLastUsedAsync(); };
        KeyboardAccelerators.Add(last);
        for (var n = 1; n <= 9; n++)
        {
            var index = n == 9 ? int.MaxValue : n - 1;
            var accelerator = new KeyboardAccelerator
            {
                Key = (Windows.System.VirtualKey)((int)Windows.System.VirtualKey.Number0 + n),
                Modifiers = Windows.System.VirtualKeyModifiers.Menu,
            };
            accelerator.Invoked += (sender, e) =>
            {
                e.Handled = true;
                if (tabs != null) _ = tabs.SwitchToIndexAsync(index);
            };
            KeyboardAccelerators.Add(accelerator);
        }
    }

    private async Task HandleShortcutAsync(string key, bool ctrl, bool shift, bool alt = false)
    {
        if (tabs == null || document == null) return;
        // Bindings first: the editor forwards the keys the map asked for.
        if (settings.Shortcuts.Find(key, ctrl, shift, alt) is { } command && commandActions.TryGetValue(command, out var action))
        {
            action();
            return;
        }
        switch ((key.ToLowerInvariant(), ctrl, shift))
        {
            case ("s", true, false): await document.SaveAsync(); break;
            case ("s", true, true): await document.SaveAsAsync(); break;
            case ("o", true, false): await OpenFileDialogAsync(); break;
            case ("o", true, true): await OpenFolderDialogAsync(); break;
            case ("n", true, false): await NewTabOrEditAsync(); break;
            case ("w", true, false): await tabs.CloseTabAsync(tabs.ActiveTab); break;
            case ("p", true, false): await QuickOpenAsync(); break;
            case ("f", true, false): ShowFind(true); break;
            case ("f", true, true): OnSearchButtonClick(this, new RoutedEventArgs()); break;
            case ("b", true, true): settings.SidePaneOpen = !settings.SidePaneOpen; break;
            case ("r", true, true): settings.ReadOnly = !settings.ReadOnly; break;
            case ("/", true, false): settings.SourceCode = !settings.SourceCode; break;
            case (",", true, false): await ShowSettingsAsync(); break;
            case ("tab", true, false): await tabs.SwitchRelativeAsync(1); break;
            case ("tab", true, true): await tabs.SwitchRelativeAsync(-1); break;
            // Alt+1..9 picks a tab by position, 9 being the last one however many there are. Alt rather than
            // Ctrl because Ctrl+1..6 sets the heading level in the Windows edition, as it does in MarkText.
            case (_, false, false) when alt && key.Length == 1 && key[0] is >= '1' and <= '9':
                await tabs.SwitchToIndexAsync(key[0] == '9' ? int.MaxValue : key[0] - '1');
                break;
            // Alt+0 goes back to the tab used before this one, so two tabs out of many can be swapped between.
            case ("0", false, false) when alt: await tabs.SwitchToLastUsedAsync(); break;
        }
    }

    // ---- files & folders --------------------------------------------------------------------------------------------

    private async Task OpenFileDialogAsync()
    {
        var path = await PickOpenFileAsync();
        if (path != null && tabs != null) await tabs.OpenFileAsync(path);
    }

    private async Task OpenFolderDialogAsync()
    {
        string? path;
        if (UseBuiltInPicker)
        {
            path = await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.Folder);
        }
        else
        {
            var picker = new FolderPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add("*");
            InitPicker(picker);
            path = (await picker.PickSingleFolderAsync())?.Path;
        }
        if (path == null) return;
        SetWorkFolder(path, explicitChoice: true);
        settings.SidePaneOpen = true;
        settings.SidePanePage = 0;
        ApplySidePane();
    }

    private bool folderIsExplicit;

    private void SetWorkFolder(string folder, bool explicitChoice = false)
    {
        folder = Path.GetFullPath(folder);
        workFolder = folder;
        folderIsExplicit = explicitChoice || folderIsExplicit;
        settings.LastFolder = folder;
        if (explicitChoice) settings.AddRecentFolder(folder);
        folderRoot = new FolderItem(folder, true);
        folderRoot.EnsureChildren();
        FileTree.ItemsSource = folderRoot.Children;
        SidePaneTitle.Text = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } name ? name : folder;
        ToolTipService.SetToolTip(FolderRootButton, folder);
        FolderRootButton.IsEnabled = true;
        FolderUpButton.IsEnabled = Directory.GetParent(folder) != null;
        SidePaneStatus.Text = folderRoot.Children.Count == 0 ? Loc.Get("NoResults") : "";
        UpdateFolderRevealButton();
    }

    private void OnFolderUpClick(object sender, RoutedEventArgs e)
    {
        if (workFolder != null && Directory.GetParent(workFolder) is { } parent)
            SetWorkFolder(parent.FullName, explicitChoice: true);
    }

    private void OnFolderRootClick(object sender, RoutedEventArgs e)
    {
        if (workFolder == null) return;
        var menu = new MenuFlyout();
        menu.Items.Add(new MenuFlyoutItem { Text = workFolder, IsEnabled = false });
        var ancestors = new MenuFlyoutSubItem { Text = Loc.Get("ParentFolder") };
        for (var parent = Directory.GetParent(workFolder); parent != null; parent = parent.Parent)
        {
            var path = parent.FullName;
            ancestors.Items.Add(new MenuFlyoutItem { Text = path }.OnClick(() => SetWorkFolder(path, explicitChoice: true)));
        }
        if (ancestors.Items.Count > 0) menu.Items.Add(ancestors);

        void AddFolderGroup(string title, IEnumerable<string> paths)
        {
            var group = new MenuFlyoutSubItem { Text = Loc.Get(title) };
            foreach (var path in paths.Where(Directory.Exists).Distinct(Services.PathIdentity.Comparer).Take(20))
            {
                var p = path;
                group.Items.Add(new MenuFlyoutItem { Text = p }.OnClick(() => SetWorkFolder(p, explicitChoice: true)));
            }
            if (group.Items.Count > 0) menu.Items.Add(group);
        }
        AddFolderGroup("Favorites", settings.FavoritePaths);
        AddFolderGroup("RecentFolders", settings.RecentFolders);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(new MenuFlyoutItem { Text = Loc.Get("OpenFolder") }.OnClick(async () => await OpenFolderDialogAsync()));
        menu.ShowAt((FrameworkElement)sender);
    }

    private void UpdateFolderRevealButton()
    {
        var file = document?.FilePath;
        var folder = workFolder;
        var outside = false;
        if (!string.IsNullOrEmpty(file) && !string.IsNullOrEmpty(folder))
        {
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            outside = !Services.PathIdentity.Canonical(file).StartsWith(root, Services.PathIdentity.Comparison);
        }
        FolderRevealButton.Visibility = outside ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnRevealCurrentFileClick(object sender, RoutedEventArgs e)
    {
        if (document?.FilePath is { } file && Path.GetDirectoryName(file) is { } folder && Directory.Exists(folder))
            SetWorkFolder(folder, explicitChoice: true);
    }

    private void OnFileOpened(string path)
    {
        settings.AddRecent(path);
        FillRecent();
        FollowDocumentFolder(path);
    }

    /// <summary>
    /// The file tree follows the document in front of you — switching to a tab from another folder moves the
    /// tree there too, which opening a file has always done. A folder opened on purpose stays put: that is a
    /// workspace the tabs move around in, not a place the tree should be dragged away from.
    /// </summary>
    private void FollowDocumentFolder(string? path)
    {
        if (string.IsNullOrEmpty(path) || folderIsExplicit) return;
        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;
        if (workFolder == null || !dir.StartsWith(workFolder, Services.PathIdentity.Comparison))
            SetWorkFolder(dir);
    }

    private void OnFileTreeItemInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not FolderItem item || item.IsFolder) return;
        pendingSingleClick?.Cancel();
        var cts = pendingSingleClick = new CancellationTokenSource();
        _ = Task.Delay(250, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            DispatcherQueue.TryEnqueue(async () => { if (tabs != null) await tabs.OpenFileAsync(item.FullPath, preview: true); });
        }, TaskScheduler.Default);
    }

    private async void OnFileTreeDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        pendingSingleClick?.Cancel();
        if ((e.OriginalSource as FrameworkElement)?.DataContext is FolderItem item && !item.IsFolder && tabs != null)
            await tabs.OpenFileAsync(item.FullPath, preview: false);
    }

    private async void OnOpenFolderClick(object sender, RoutedEventArgs e) => await OpenFolderDialogAsync();

    private void OnFileTreeRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var item = (e.OriginalSource as FrameworkElement)?.DataContext as FolderItem;
        var target = item ?? (workFolder != null ? folderRoot : null);
        if (target == null) return;
        var folder = target.IsFolder ? target.FullPath : Path.GetDirectoryName(target.FullPath)!;
        var menu = new MenuFlyout();
        void Add(string key, Action action) { var i = new MenuFlyoutItem { Text = Loc.Get(key) }; i.Click += (_, _) => action(); menu.Items.Add(i); }
        if (!target.IsFolder)
        {
            Add("Open", async () => { if (tabs != null) await tabs.OpenFileAsync(target.FullPath); });
            Add("OpenInNewWindow", () => NewWindow(target.FullPath));
        }
        else if (item != null)
            Add("OpenAsRoot", () => SetWorkFolder(target.FullPath, explicitChoice: true));
        Add(settings.IsFavorite(target.FullPath) ? "RemoveFavorite" : "AddFavorite", () => settings.ToggleFavorite(target.FullPath));
        Add("NewFileHere", async () => await CreateInFolderAsync(folder, file: true));
        Add("NewFolderHere", async () => await CreateInFolderAsync(folder, file: false));
        menu.Items.Add(new MenuFlyoutSeparator());
        if (item != null)
        {
            Add("Rename", async () => await RenameAsync(item));
            Add("Delete", async () => await DeleteAsync(item));
            Add("CopyPath", () => { var p = new DataPackage(); p.SetText(item.FullPath); Services.ClipboardWrite.Set(p); });
        }
        Add("RevealInFileManager", () => OpenPath(folder));
        Add("Refresh", () => RefreshTree());
        menu.ShowAt((FrameworkElement)sender, e.GetPosition((UIElement)sender));
        e.Handled = true;
    }

    private void RefreshTree()
    {
        if (workFolder == null) return;
        SetWorkFolder(workFolder, folderIsExplicit);
    }

    private async Task<string?> AskNameAsync(string titleKey, string initial)
    {
        // A fixed width: the dialog is as wide as its content, and a box sized to its text widened it with every key.
        var box = new TextBox { Text = initial, Width = 360, SelectionStart = 0, SelectionLength = Path.GetFileNameWithoutExtension(initial).Length };
        var dialog = new ContentDialog
        {
            Title = Loc.Get(titleKey),
            Content = box,
            PrimaryButtonText = Loc.Get("OK"),
            CloseButtonText = Loc.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot,
            RequestedTheme = DialogTheme,
        };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        var name = box.Text.Trim();
        return string.IsNullOrEmpty(name) ? null : name;
    }

    private async Task CreateInFolderAsync(string folder, bool file)
    {
        var name = await AskNameAsync(file ? "NewFileHere" : "NewFolderHere", file ? "untitled.md" : "folder");
        if (name == null) return;
        try
        {
            var path = Path.Combine(folder, name);
            if (file)
            {
                if (!File.Exists(path)) await SafeFile.WriteAllTextAtomicAsync(path, "");
                RefreshTree();
                if (tabs != null) await tabs.OpenFileAsync(path);
            }
            else
            {
                Directory.CreateDirectory(path);
                RefreshTree();
            }
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    private async Task RenameAsync(FolderItem item)
    {
        var name = await AskNameAsync("Rename", item.Name);
        if (name == null || name == item.Name) return;
        try
        {
            var target = Path.Combine(Path.GetDirectoryName(item.FullPath)!, name);
            if (item.IsFolder) Directory.Move(item.FullPath, target);
            else File.Move(item.FullPath, target);
            settings.RemapNavigationPaths(item.FullPath, target, item.IsFolder);
            // A renamed open document keeps its tab: point it at the new path.
            if (!item.IsFolder && tabs?.FindByPath(item.FullPath) is { } tab) tab.FilePath = target;
            RefreshTree();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    private async Task DeleteAsync(FolderItem item)
    {
        if (!await ConfirmAsync(Loc.Get("Delete"), Loc.Format("DeleteConfirm", item.Name), Loc.Get("Delete"), Loc.Get("Cancel"))) return;
        try
        {
            if (item.IsFolder) Directory.Delete(item.FullPath, recursive: true);
            else File.Delete(item.FullPath);
            settings.RemapNavigationPaths(item.FullPath, null, item.IsFolder);
            RefreshTree();
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    // ---- side pane width ------------------------------------------------------------------------------------------

    private bool resizingSidePane;
    private double resizeStartX, resizeStartWidth;

    private void OnSplitterPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        resizingSidePane = true;
        resizeStartX = e.GetCurrentPoint(this).Position.X;
        resizeStartWidth = SidePaneColumn.Width.Value;
        SidePaneSplitter.CapturePointer(e.Pointer);
    }

    private void OnSplitterPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!resizingSidePane) return;
        var width = Math.Clamp(resizeStartWidth + (e.GetCurrentPoint(this).Position.X - resizeStartX), 160, Math.Max(200, ActualWidth - 320));
        SidePaneColumn.Width = new GridLength(width);
    }

    private void OnSplitterPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!resizingSidePane) return;
        resizingSidePane = false;
        SidePaneSplitter.ReleasePointerCapture(e.Pointer);
        settings.SidePaneWidth = SidePaneColumn.Width.Value;
    }

    private void OnSplitterPointerEntered(object sender, PointerRoutedEventArgs e) =>
        ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);

    private void OnSplitterPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (!resizingSidePane) ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Arrow);
    }

    private async void OnOutlineItemClick(object sender, ItemClickEventArgs e)
    {
        // Not the button let go at the end of a drag (MainPage.OutlineDrag.cs): that moved a section.
        if (outlineDragging || outlineDragEnded) return;
        if (e.ClickedItem is OutlineItem item) await Post("ScrollTo", new { slug = item.Slug });
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs e)
    {
        searchCts?.Cancel();
        searchNameResults.Clear();
        searchContentResults.Clear();
        searchNamesGroup = null;
        searchContentsGroup = null;
        searchVisibleResults = null;
        var query = SearchBox.Text.Trim();
        var root = workFolder;
        if (query.Length == 0 || root == null) { SearchResults.ItemsSource = null; SearchStatus.Text = root == null ? Loc.Get("NoFolder") : ""; return; }
        var cts = searchCts = new CancellationTokenSource();
        var results = searchVisibleResults = new ObservableCollection<SearchResultItem>();
        searchNamesGroup = new SearchResultItem { Kind = SearchMatchKind.NameGroup };
        searchContentsGroup = new SearchResultItem { Kind = SearchMatchKind.ContentGroup };
        searchNamesGroup.SetGroupStatus(0, searchNamesExpanded);
        searchContentsGroup.SetGroupStatus(0, searchContentsExpanded);
        results.Add(searchNamesGroup);
        results.Add(searchContentsGroup);
        SearchResults.ItemsSource = results;
        SearchStatus.Text = "…";
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, cts.Token);
                var (_, hits) = FolderSearch.Run(root, query, item => DispatcherQueue.TryEnqueue(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    AddFolderSearchResult(item);
                }), cts.Token);
                DispatcherQueue.TryEnqueue(() => { if (!cts.IsCancellationRequested) SearchStatus.Text = hits == 0 ? Loc.Get("NoResults") : Loc.Format("SearchHits", hits); });
            }
            catch (OperationCanceledException) { }
        }, cts.Token);
    }

    private void AddFolderSearchResult(SearchResultItem item)
    {
        if (searchVisibleResults == null || searchNamesGroup == null || searchContentsGroup == null) return;
        if (item.Kind == SearchMatchKind.Name)
        {
            searchNameResults.Add(item);
            searchNamesGroup.SetGroupStatus(searchNameResults.Count, searchNamesExpanded);
            if (searchNamesExpanded) searchVisibleResults.Insert(searchVisibleResults.IndexOf(searchContentsGroup), item);
        }
        else if (item.Kind == SearchMatchKind.Content)
        {
            searchContentResults.Add(item);
            searchContentsGroup.SetGroupStatus(searchContentResults.Count, searchContentsExpanded);
            if (searchContentsExpanded) searchVisibleResults.Add(item);
        }
    }

    private void ToggleFolderSearchGroup(SearchResultItem group)
    {
        if (searchVisibleResults == null || searchNamesGroup == null || searchContentsGroup == null) return;
        if (ReferenceEquals(group, searchNamesGroup))
        {
            searchNamesExpanded = !searchNamesExpanded;
            group.SetGroupStatus(searchNameResults.Count, searchNamesExpanded);
            if (searchNamesExpanded)
            {
                for (var i = 0; i < searchNameResults.Count; i++) searchVisibleResults.Insert(i + 1, searchNameResults[i]);
            }
            else
            {
                for (var i = 0; i < searchNameResults.Count; i++) searchVisibleResults.RemoveAt(1);
            }
        }
        else if (ReferenceEquals(group, searchContentsGroup))
        {
            searchContentsExpanded = !searchContentsExpanded;
            group.SetGroupStatus(searchContentResults.Count, searchContentsExpanded);
            var start = searchVisibleResults.IndexOf(searchContentsGroup) + 1;
            if (searchContentsExpanded)
            {
                for (var i = 0; i < searchContentResults.Count; i++) searchVisibleResults.Insert(start + i, searchContentResults[i]);
            }
            else
            {
                for (var i = 0; i < searchContentResults.Count; i++) searchVisibleResults.RemoveAt(start);
            }
        }
    }

    private async void OnSearchResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not SearchResultItem item) return;
        if (item.IsGroup) { ToggleFolderSearchGroup(item); return; }
        if (tabs == null) return;
        if (item.IsFolder)
        {
            SetWorkFolder(item.FullPath, explicitChoice: true);
            SearchBox.Text = "";
            searchOpen = false;
            ApplySidePane();
            return;
        }
        var query = SearchBox.Text.Trim();
        if (!await tabs.OpenFileAsync(item.FullPath, preview: true)) return;
        editorHadKeyboard = true;
        Services.WebViewCaret.Focus(EditorView);
        if (!item.ContentMatched) return;
        await Task.Delay(400);
        ShowFind(true, query);
    }

    // ---- tabs ------------------------------------------------------------------------------------------------------

    private void UpdateTabBar()
    {
        if (tabs == null) return;
        _ = RefreshHomeAsync();
        if (findDocumentId != document?.DocumentId)
        {
            findDocumentId = document?.DocumentId;
            DocumentFindResults.ItemsSource = null;
            DocumentFindStatus.Text = "";
            if (document?.EditorReady == true) _ = Post("FindDocument", new { documentId = findDocumentId });
        }
        TabBar.Visibility = tabs.Tabs.Count > 1 || settings.AlwaysShowTabBar ? Visibility.Visible : Visibility.Collapsed;
        suppressTabSelection = true;
        try { TabBar.SelectedItem = tabs.ActiveTab; }
        finally { suppressTabSelection = false; }
        UpdateTitle();
    }

    private async void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressTabSelection || tabs == null) return;
        if (tabs.RestoringSession) { UpdateTabBar(); return; }
        if (TabBar.SelectedItem is DocumentTab tab && tab != tabs.ActiveTab) await tabs.SwitchToAsync(tab);
    }

    private async void OnTabCloseRequested(TabView sender, TabViewTabCloseRequestedEventArgs args)
    {
        if (args.Item is DocumentTab tab && tabs != null) await tabs.CloseTabAsync(tab);
    }

    private void OnTabContextFlyoutOpening(object sender, object e)
    {
        if (sender is not MenuFlyout flyout) return;
        contextMenuTab = (flyout.Target as FrameworkElement)?.DataContext as DocumentTab;
        var path = TabPath(contextMenuTab);
        var all = tabs?.Tabs;
        var index = contextMenuTab == null || all == null ? -1 : all.IndexOf(contextMenuTab);
        var favorite = path != null && settings.IsFavorite(path);
        foreach (var item in flyout.Items.OfType<MenuFlyoutItem>())
        {
            switch (item.Tag as string)
            {
                case "Close": item.Text = Loc.Get("Close"); item.IsEnabled = index >= 0; break;
                case "CloseOthers": item.Text = Loc.Get("TabCloseOthers"); item.IsEnabled = index >= 0 && all!.Count > 1; break;
                case "CloseToTheRight": item.Text = Loc.Get("TabCloseToTheRight"); item.IsEnabled = index >= 0 && index < all!.Count - 1; break;
                // Why the file's items are off for a document not saved yet (Typedown's menu report M12).
                case "NotOnDisk": item.Text = Loc.Get("TabNotSavedYet"); item.Visibility = path == null ? Visibility.Visible : Visibility.Collapsed; break;
                case "Favorite": item.Text = Loc.Get(favorite ? "RemoveFavorite" : "AddFavorite"); item.IsEnabled = path != null; break;
                case "OpenLocation": item.Text = Loc.Get("RevealInFileManager"); item.IsEnabled = path != null; break;
                case "CopyPath": item.Text = Loc.Get("CopyPath"); item.IsEnabled = path != null; break;
                case "ShowInSidePane": item.Text = Loc.Get("TabShowInSidePane"); item.IsEnabled = path != null; break;
            }
        }
    }

    // The tab's file: the live document's for the tab shown (saved as just now), the tab's own for another.
    private string? TabPath(DocumentTab? tab) => tab == null ? null : tab == tabs?.ActiveTab ? document?.FilePath : tab.FilePath;

    // The closes go the way the x's does (TabsViewModel.CloseTabAsync: shown, asked about saving); a cancelled question
    // stops the rest.
    private async void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        if (contextMenuTab is { } tab && tabs != null) await tabs.CloseTabAsync(tab);
    }

    private async void OnTabCloseOthersClick(object sender, RoutedEventArgs e)
    {
        if (contextMenuTab is not { } tab || tabs == null) return;
        var before = tabs.Tabs.Count;
        var done = await tabs.CloseOthersAsync(tab);
        Services.Log.Write($"tab menu: close others - {before - tabs.Tabs.Count} of {before - 1} closed{(done ? "" : ", a question cancelled")}");
    }

    private async void OnTabCloseToTheRightClick(object sender, RoutedEventArgs e)
    {
        if (contextMenuTab is not { } tab || tabs == null) return;
        var before = tabs.Tabs.Count;
        var done = await tabs.CloseToTheRightAsync(tab);
        Services.Log.Write($"tab menu: close tabs to the right - {before - tabs.Tabs.Count} closed{(done ? "" : ", a question cancelled")}");
    }

    private void OnTabFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (TabPath(contextMenuTab) is { } path) settings.ToggleFavorite(path);
    }

    private void OnTabOpenLocationClick(object sender, RoutedEventArgs e)
    {
        if (TabPath(contextMenuTab) is { } path) OpenContainingFolder(path);
    }

    private void OnTabCopyPathClick(object sender, RoutedEventArgs e)
    {
        if (TabPath(contextMenuTab) is not { } path) return;
        var package = new DataPackage();
        package.SetText(path);
        Services.ClipboardWrite.Set(package);
    }

    // The tab shown first, then its file found in the side pane's tree, as the pane's "show the current file" button does.
    private async void OnTabShowInSidePaneClick(object sender, RoutedEventArgs e)
    {
        if (contextMenuTab is not { } tab || TabPath(tab) == null || tabs == null) return;
        if (tab != tabs.ActiveTab) await tabs.SwitchToAsync(tab);
        if (tab != tabs.ActiveTab) return;
        settings.SidePaneOpen = true;
        if (SideNav.MenuItems.Count > 0) SideNav.SelectedItem = SideNav.MenuItems[0];
        OnRevealCurrentFileClick(this, new RoutedEventArgs());
    }

    private async void OnAddTabClick(TabView sender, object args)
    {
        await NewTabOrEditAsync();
    }

    // ---- find (the bar itself lives in the page: uno-bridge.js) ------------------------------------------------

    private void ShowFind(bool show, string? text = null, bool replace = false) =>
        _ = show ? Post("ShowFind", new { value = text, opt = SearchOptions(), replace }) : Post("HideFind", null);

    /// <summary>Search options the in-page find bar passes to the editor (see Settings → Find).</summary>
    private object SearchOptions() => new
    {
        searchIsCaseSensitive = settings.FindCaseSensitive,
        searchIsWholeWord = settings.FindWholeWord,
        searchIsRegexp = settings.FindRegex,
    };

    // The Home view is drawn inside the editor page so it covers WebKit's native child window on Linux.
    // A blank saved document still exists behind it; choosing New only dismisses Home for this load.
    private async Task RefreshHomeAsync()
    {
        if (document == null || transport == null || !document.EditorReady) return;
        var show = settings.HomeOnEmptyTab && document.FileLoaded && document.IsBlank
            && (homeDismissedDocumentId != document.DocumentId || homeDismissedLoadId != document.LoadId);
        var wasVisible = homeVisible;
        homeVisible = show;
        var version = ++homeVersion;
        if (show && !wasVisible)
        {
            if (documentFindOpen) await SetDocumentFindOpenAsync(false);
            await Post("HideFind", null);
        }
        object Entry(string path) => new
        {
            name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path,
            path,
            folder = Directory.Exists(path),
        };
        await Post("HomeState", new
        {
            show,
            version,
            strings = new
            {
                title = Loc.Get("Home"), newFile = Loc.Get("New"), openFile = Loc.Get("Open"),
                openFolder = Loc.Get("OpenFolder"), recentFiles = Loc.Get("HomeRecentFiles"),
                recentFolders = Loc.Get("RecentFolders"), favorites = Loc.Get("Favorites"), empty = Loc.Get("NoRecent"),
            },
            recentFiles = settings.RecentFiles.Where(File.Exists).Take(8).Select(Entry).ToArray(),
            recentFolders = settings.RecentFolders.Where(Directory.Exists).Take(8).Select(Entry).ToArray(),
            favorites = settings.FavoritePaths.Where(p => File.Exists(p) || Directory.Exists(p)).Take(8).Select(Entry).ToArray(),
        });
    }

    private async Task NewTabOrEditAsync()
    {
        if (tabs == null || document == null) return;
        if (homeVisible && document.IsBlank)
        {
            homeDismissedDocumentId = document.DocumentId;
            homeDismissedLoadId = document.LoadId;
            await RefreshHomeAsync();
            await Post("TakeKeyboard", null);
            editorHadKeyboard = true;
            Services.WebViewCaret.Focus(EditorView);
            return;
        }
        await tabs.NewTabAsync();
    }

    private async Task HandleHomeActionAsync(string? action, string? path)
    {
        if (!homeVisible || tabs == null) return;
        if (action == "new") { await NewTabOrEditAsync(); return; }
        if (action == "openFile") { await OpenFileDialogAsync(); return; }
        if (action == "openFolder") { await OpenFolderDialogAsync(); return; }
        if (path == null) return;
        bool Listed(IEnumerable<string> list) => list.Any(p => string.Equals(p, path, PathIdentity.Comparison));
        if (action == "recentFile" && Listed(settings.RecentFiles) && File.Exists(path)
            || action == "favorite" && settings.IsFavorite(path) && File.Exists(path))
        {
            await tabs.OpenFileAsync(path);
        }
        else if (action == "recentFolder" && Listed(settings.RecentFolders) && Directory.Exists(path)
            || action == "favorite" && settings.IsFavorite(path) && Directory.Exists(path))
        {
            SetWorkFolder(path, explicitChoice: true);
            settings.SidePaneOpen = true;
            settings.SidePanePage = 0;
            ApplySidePane();
        }
    }

    // ---- side pane, theme, settings -----------------------------------------------------------------------------------

    private void OnSideNavSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (updatingSideNav || args.SelectedItem is not NavigationViewItem item) return;
        settings.SidePanePage = int.Parse((string)item.Tag);
        ApplySidePane();
        if (settings.SidePanePage == 1) RefreshOutline();
    }

    private bool updatingSideNav;

    /// <summary>Folder search takes over the pane (and comes back with its close button), as on Windows.</summary>
    private void OnSearchButtonClick(object sender, RoutedEventArgs e)
    {
        if (documentFindOpen) _ = SetDocumentFindOpenAsync(false);
        settings.SidePaneOpen = true;
        searchOpen = true;
        editorHadKeyboard = false;
        refocusTicks = 0;
        Services.WebViewCaret.Release(EditorView, NativeWindow());
        ApplySidePane();
        // Focus only sticks once the panel has been realized and laid out.
        DispatcherQueue.TryEnqueue(async () =>
        {
            await Task.Delay(80);
            SearchBox.Focus(FocusState.Programmatic);
        });
    }

    private void OnSearchCloseClick(object sender, RoutedEventArgs e)
    {
        searchOpen = false;
        ApplySidePane();
        editorHadKeyboard = true;
        Services.WebViewCaret.Focus(EditorView);
    }

    private bool searchOpen;

    private async Task SetDocumentFindOpenAsync(bool open)
    {
        documentFindOpen = open;
        if (open)
        {
            searchOpen = false;
            settings.SidePaneOpen = true;
            DocumentFindTitle.Text = Loc.Get("FindResultsTitle");
            DocumentFindStatus.Text = "";
            DocumentFindResults.ItemsSource = null;
            findDocumentId = document?.DocumentId;
            ApplySidePane();
            await Post("FindDocument", new { documentId = findDocumentId });
        }
        else ApplySidePane();
        await Post("FindResultsOpen", new { open });
    }

    private async void OnDocumentFindCloseClick(object sender, RoutedEventArgs e) => await SetDocumentFindOpenAsync(false);

    private async void OnDocumentFindResultClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not DocumentFindResult result || !documentFindOpen) return;
        await Post("FindActivate", new { index = result.Index, version = result.Version });
        editorHadKeyboard = true;
        Services.WebViewCaret.Focus(EditorView);
    }

    private void ApplyStatusBar() => StatusBar.Visibility = settings.StatusBarOpen ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>
    /// Reading mode ignores every keystroke, which looks like the editor has stopped responding unless
    /// something says otherwise. The badge says it and is the way out; the title says it too, because the
    /// status bar can be switched off.
    /// </summary>
    private void ApplyReadOnlyBadge()
    {
        if (ReadOnlyBadge == null) return;
        ReadOnlyBadge.Content = Loc.Get("ReadOnly");
        ReadOnlyBadge.Visibility = settings.ReadOnly ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnLeaveReadOnlyClick(object sender, RoutedEventArgs e) => settings.ReadOnly = false;

    private void ApplySidePane()
    {
        var open = settings.SidePaneOpen;
        SidePane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SidePaneSplitter.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        SidePaneColumn.Width = open ? new GridLength(Math.Max(180, settings.SidePaneWidth)) : new GridLength(0);
        var page = Math.Clamp(settings.SidePanePage, 0, 1);
        updatingSideNav = true;
        try
        {
            SideNav.SelectedItem = page == 0 ? FilesNavItem : OutlineNavItem;
        }
        finally
        {
            updatingSideNav = false;
        }
        SearchPanel.Visibility = searchOpen ? Visibility.Visible : Visibility.Collapsed;
        DocumentFindPanel.Visibility = documentFindOpen ? Visibility.Visible : Visibility.Collapsed;
        SideNav.Visibility = searchOpen || documentFindOpen ? Visibility.Collapsed : Visibility.Visible;
        FileTree.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        OutlineList.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        FolderHeader.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateFavoritesPane();
        OpenFolderButton.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (page == 0 && workFolder == null) SidePaneStatus.Text = Loc.Get("NoFolder");
    }

    private bool IsDarkTheme => settings.Theme switch
    {
        AppTheme.Light => false,
        AppTheme.Dark or AppTheme.Black => true,
        _ => Application.Current.RequestedTheme == ApplicationTheme.Dark,
    };

    /// <summary>The built-in theme in force: a custom theme names the one it builds on.</summary>
    private AppTheme EffectiveTheme
    {
        get
        {
            var custom = Services.ThemeFiles.Find(settings.CustomTheme);
            return custom?.Base ?? settings.Theme;
        }
    }

    private object ThemePayload()
    {
        var effective = EffectiveTheme;
        var name = effective == AppTheme.Black ? "Black" : (effective == AppTheme.Dark || (effective == AppTheme.System && IsDarkTheme)) ? "Dark" : "Light";
        var bg = name switch { "Black" => (0, 0, 0), "Dark" => (32, 32, 32), _ => (249, 249, 249) };
        var accent = ParseAccent(Services.ThemeFiles.Find(settings.CustomTheme)?.Accent) ?? (0, 120, 212);
        // Dictionary keys keep their case (the editor reads background.R/G/B/A but accentColor.r/g/b/a).
        return new { theme = name, accentColor = new { r = accent.Item1, g = accent.Item2, b = accent.Item3, a = 1 }, background = new Dictionary<string, int> { ["R"] = bg.Item1, ["G"] = bg.Item2, ["B"] = bg.Item3, ["A"] = 1 } };
    }

    /// <summary>
    /// Paints the window around the editor from the theme. A theme that says nothing about these keeps the
    /// colours of the built-in theme it builds on, and clearing them puts those colours back.
    /// </summary>
    private void ApplyShellColours(Services.CustomTheme? theme)
    {
        var background = Brush(theme?.Background);
        var surface = Brush(theme?.Surface) ?? background;
        var border = Brush(theme?.Border);
        // A theme may paint the panels and say nothing about text. The built-in theme's text colour is then the
        // one in force, and a light panel under a dark theme (or the other way round) leaves it unreadable — so
        // the text colour follows the panel it sits on when the theme does not name one.
        var foreground = Brush(theme?.Foreground) ?? Readable(theme?.Surface ?? theme?.Background);

        // The panels carry their built-in colour in the markup, so "no colour from the theme" has to put that
        // colour back rather than clear the property — the probes hold the right one for the current theme.
        var panelDefault = ThemePanelProbe.Background;
        var borderDefault = ThemePanelProbe.BorderBrush;
        Set(this, background ?? ThemePageProbe.Background, ApplyTo.Background);
        Set(SidePane, surface ?? panelDefault, ApplyTo.Background);
        Set(SearchPanel, surface ?? panelDefault, ApplyTo.Background);
        Set(StatusBar, surface ?? panelDefault, ApplyTo.Background);
        Set(SidePane, border ?? borderDefault, ApplyTo.Border);
        // These two have no colour of their own in the markup: clearing gives them their control style back.
        Set(MainMenu, surface, ApplyTo.Background);
        Set(TabBar, surface, ApplyTo.Background);
        ApplyTabColours(theme);
        Set(StatusBar, foreground, ApplyTo.Foreground);
        Set(MainMenu, foreground, ApplyTo.Foreground);
        Set(SidePane, foreground, ApplyTo.Foreground);
    }

    /// <summary>
    /// The editor CSS cannot reach the native TabView. Inactive tabs use the panel surface and the selected tab
    /// joins the editor background; hover, press, close and add-button colours are derived from the same palette.
    /// </summary>
    private void ApplyTabColours(Services.CustomTheme? theme)
    {
        var editor = Brush(theme?.Background);
        var surface = Brush(theme?.Surface) ?? editor;
        var foreground = Brush(theme?.Foreground) ?? Readable(theme?.Surface ?? theme?.Background);
        var border = Brush(theme?.Border);
        var accent = Brush(theme?.Accent);
        var inactiveForeground = WithOpacity(foreground, .68);
        var disabledForeground = WithOpacity(foreground, .40);
        var hover = Blend(surface, foreground, .08);
        var pressed = Blend(surface, foreground, .14);
        var buttonHover = WithOpacity(foreground, .10);
        var buttonPressed = WithOpacity(foreground, .16);

        SetTabBrush("TabViewItemHeaderBackground", surface);
        SetTabBrush("TabViewItemHeaderBackgroundSelected", editor ?? surface);
        SetTabBrush("TabViewItemHeaderBackgroundPointerOver", hover);
        SetTabBrush("TabViewItemHeaderBackgroundPressed", pressed);
        SetTabBrush("TabViewItemHeaderBackgroundDisabled", surface);
        SetTabBrush("TabViewItemHeaderForeground", inactiveForeground);
        SetTabBrush("TabViewItemHeaderForegroundSelected", foreground);
        SetTabBrush("TabViewItemHeaderForegroundPointerOver", foreground);
        SetTabBrush("TabViewItemHeaderForegroundPressed", foreground);
        SetTabBrush("TabViewItemHeaderForegroundDisabled", disabledForeground);
        SetTabBrush("TabViewItemIconForeground", inactiveForeground);
        SetTabBrush("TabViewItemIconForegroundSelected", foreground);
        SetTabBrush("TabViewItemIconForegroundPointerOver", foreground);
        SetTabBrush("TabViewItemIconForegroundPressed", foreground);
        SetTabBrush("TabViewItemSeparator", border);
        SetTabBrush("TabViewBorderBrush", border);
        SetTabBrush("TabViewItemBorderBrush", border);
        SetTabBrush("TabViewSelectedItemBorderBrush", accent ?? border);
        SetTabResource("TabViewSelectedItemBorderThickness", accent == null ? null : new Thickness(0, 2, 0, 0));

        SetTabButtonBrushes("TabViewButton", surface, hover, pressed, foreground, disabledForeground, border);
        SetTabButtonBrushes("TabViewScrollButton", surface, hover, pressed, foreground, disabledForeground, border);
        SetTabBrush("TabViewItemHeaderCloseButtonForeground", inactiveForeground);
        SetTabBrush("TabViewItemHeaderCloseButtonForegroundPointerOver", foreground);
        SetTabBrush("TabViewItemHeaderCloseButtonForegroundPressed", foreground);
        SetTabBrush("TabViewItemHeaderPointerOverCloseButtonForeground", foreground);
        SetTabBrush("TabViewItemHeaderPressedCloseButtonForeground", foreground);
        SetTabBrush("TabViewItemHeaderSelectedCloseButtonForeground", foreground);
        SetTabBrush("TabViewItemHeaderDisabledCloseButtonForeground", disabledForeground);
        var transparent = surface == null ? null : new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        SetTabBrush("TabViewItemHeaderCloseButtonBackground", transparent);
        SetTabBrush("TabViewItemHeaderPointerOverCloseButtonBackground", buttonHover);
        SetTabBrush("TabViewItemHeaderPressedCloseButtonBackground", buttonPressed);
        SetTabBrush("TabViewItemHeaderSelectedCloseButtonBackground", transparent);
        SetTabBrush("TabViewItemHeaderDisabledCloseButtonBackground", transparent);
    }

    private void SetTabButtonBrushes(string prefix, Brush? background, Brush? hover, Brush? pressed,
        Brush? foreground, Brush? disabledForeground, Brush? border)
    {
        SetTabBrush(prefix + "Background", background);
        SetTabBrush(prefix + "BackgroundPointerOver", hover);
        SetTabBrush(prefix + "BackgroundPressed", pressed);
        SetTabBrush(prefix + "BackgroundDisabled", background);
        SetTabBrush(prefix + "Foreground", foreground);
        SetTabBrush(prefix + "ForegroundPointerOver", foreground);
        SetTabBrush(prefix + "ForegroundPressed", foreground);
        SetTabBrush(prefix + "ForegroundDisabled", disabledForeground);
        SetTabBrush(prefix + "BorderBrush", border);
        SetTabBrush(prefix + "BorderBrushPointerOver", border);
        SetTabBrush(prefix + "BorderBrushPressed", border);
        SetTabBrush(prefix + "BorderBrushDisabled", border);
    }

    private void SetTabBrush(string key, Brush? brush) => SetTabResource(key, brush);

    private void SetTabResource(string key, object? value)
    {
        if (value == null) TabBar.Resources.Remove(key);
        else TabBar.Resources[key] = value;
    }

    private static Brush? WithOpacity(Brush? brush, double opacity)
    {
        if (brush is not SolidColorBrush solid) return brush;
        var colour = solid.Color;
        return new SolidColorBrush(Windows.UI.Color.FromArgb((byte)(255 * opacity), colour.R, colour.G, colour.B));
    }

    private static Brush? Blend(Brush? background, Brush? foreground, double amount)
    {
        if (background is not SolidColorBrush bg || foreground is not SolidColorBrush fg) return background;
        byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * amount);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255,
            Mix(bg.Color.R, fg.Color.R), Mix(bg.Color.G, fg.Color.G), Mix(bg.Color.B, fg.Color.B)));
    }

    private enum ApplyTo { Background, Foreground, Border }

    private static void Set(FrameworkElement? element, Brush? brush, ApplyTo what)
    {
        if (element == null) return;
        // A null brush clears the local value, so the resource from the built-in theme applies again.
        var property = what switch
        {
            ApplyTo.Background when element is Panel => Panel.BackgroundProperty,
            ApplyTo.Background when element is Control => Control.BackgroundProperty,
            ApplyTo.Foreground when element is Control => Control.ForegroundProperty,
            ApplyTo.Foreground when element is TextBlock => TextBlock.ForegroundProperty,
            ApplyTo.Border when element is Control => Control.BorderBrushProperty,
            ApplyTo.Border when element is Grid => Grid.BorderBrushProperty,
            _ => null,
        };
        if (property == null) return;
        // Clearing goes back to the style, where the theme resource lives, so the built-in light/dark colours
        // come back and keep following the system. (Setting these in the markup instead would make the clear
        // wipe the colour altogether — which is how the menu bar ended up a white strip in the dark themes.)
        if (brush == null) element.ClearValue(property);
        else element.SetValue(property, brush);
    }

    /// <summary>Black or white, whichever can be read on the given colour; null when there is no colour.</summary>
    private static Brush? Readable(string? colour)
    {
        var rgb = ParseAccent(colour);
        if (rgb == null) return null;
        var luminance = (0.299 * rgb.Value.Item1 + 0.587 * rgb.Value.Item2 + 0.114 * rgb.Value.Item3) / 255;
        var tone = luminance > 0.55 ? (byte)26 : (byte)240;
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, tone, tone, tone));
    }

    private static Brush? Brush(string? colour)
    {
        var rgb = ParseAccent(colour);
        return rgb == null ? null : new SolidColorBrush(Windows.UI.Color.FromArgb(255, (byte)rgb.Value.Item1, (byte)rgb.Value.Item2, (byte)rgb.Value.Item3));
    }

    /// <summary>"#268bd2" or "#26d" from a theme's metadata.</summary>
    private static (int, int, int)? ParseAccent(string? value)
    {
        var text = value?.Trim().TrimStart('#');
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            if (text.Length == 3)
                return (Convert.ToInt32($"{text[0]}{text[0]}", 16), Convert.ToInt32($"{text[1]}{text[1]}", 16), Convert.ToInt32($"{text[2]}{text[2]}", 16));
            if (text.Length >= 6)
                return (Convert.ToInt32(text[..2], 16), Convert.ToInt32(text.Substring(2, 2), 16), Convert.ToInt32(text.Substring(4, 2), 16));
        }
        catch
        {
            // a theme with a broken accent keeps the default one
        }
        return null;
    }

    private void ApplyTheme(bool post)
    {
        var effective = EffectiveTheme;
        var theme = Services.ThemeFiles.Find(settings.CustomTheme);
        ApplyAccentResources(theme);
        if (window?.Content is FrameworkElement root)
            root.RequestedTheme = effective == AppTheme.System ? ElementTheme.Default
                : effective == AppTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        ApplyShellColours(theme);
        if (post && window?.Content is FrameworkElement shown)
        {
            // A template looks its theme resources up when it is applied and again only when the element's theme
            // changes; brushes changed since (the tab colours, the accent) are not looked up again. The selected tab
            // then kept the previous theme's colour, and a list in a dialog showed the new accent in one state and
            // the old one in the next. Going through the other theme and back makes every element look them up.
            Retheme(shown);
            RepaintOpenDialog();
        }
        ApplyEditorWindowBackground();
        if (!post) return;
        _ = Post("ThemeChanged", ThemePayload());
        // the theme's own CSS rides on the settings channel, next to the user's custom CSS
        _ = Post("SettingsChanged", new Dictionary<string, object?> { ["themeCss"] = Services.ThemeFiles.Read(settings.CustomTheme) });
    }

    private void OnSettingChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        var name = e.PropertyName ?? "";
        DispatcherQueue.TryEnqueue(() =>
        {
            if (AppSettings.IsEditorOption(name))
            {
                var value = typeof(AppSettings).GetProperty(name)!.GetValue(settings);
                _ = Post("SettingsChanged", new Dictionary<string, object?> { [char.ToLowerInvariant(name[0]) + name[1..]] = value });
            }
            switch (name)
            {
                case nameof(AppSettings.Theme):
                case nameof(AppSettings.CustomTheme): ApplyTheme(post: true); UpdateThemeChecks(); break;
                case nameof(AppSettings.SidePaneOpen) or nameof(AppSettings.SidePanePage) or nameof(AppSettings.SidePaneWidth):
                    ApplySidePane();
                    if (settings.SidePaneOpen && settings.SidePanePage == 1) RefreshOutline();
                    break;
                case nameof(AppSettings.AlwaysShowTabBar): UpdateTabBar(); break;
                case nameof(AppSettings.HomeOnEmptyTab): _ = RefreshHomeAsync(); break;
                case nameof(AppSettings.StatusBarOpen): ApplyStatusBar(); break;
                case nameof(AppSettings.ReadOnly): ApplyReadOnlyBadge(); UpdateTitle(); break;
                case nameof(AppSettings.WordCountMethod): lastTocJson = null; break;
                // Read by the page as it parses: the document shown drawn again under it (one in another tab, as shown).
                case nameof(AppSettings.DetailsBlocks): _ = document?.RedrawAsync(); break;
                case nameof(AppSettings.RecentFiles): FillRecent(); if (homeVisible) _ = RefreshHomeAsync(); break;
                case nameof(AppSettings.RecentFolders): FillRecentFolders(); if (homeVisible) _ = RefreshHomeAsync(); break;
                case nameof(AppSettings.FavoritePaths): FillFavorites(); RefreshFavoritesPane(); if (homeVisible) _ = RefreshHomeAsync(); break;
                case nameof(AppSettings.FavoritesExpanded): UpdateFavoritesPane(); break;
                case nameof(AppSettings.Language):
                    Loc.Apply(settings.Language); ApplyStrings(); BuildMenus(); UpdateTitle(); _ = PostContextMenuStrings(); _ = RefreshHomeAsync();
                    _ = Post("SettingsChanged", new Dictionary<string, object?> { ["hideDoneLabel"] = Loc.Get("HideDoneRun") });
                    break;
                case nameof(AppSettings.Shortcuts): BuildMenus(); _ = PostShortcutMap(); ShowZoom(); break;
                // View > Scratchpad and Put in scratchpad (the menus' and the page's own context menu) come and go with it.
                case nameof(AppSettings.ScratchpadEnabled): BuildMenus(); _ = PostContextMenuStrings(); break;
                case nameof(AppSettings.FontSize): ShowZoom(); break;
            }
        });
    }

    private void ApplyStrings()
    {
        DocumentFindTitle.Text = Loc.Get("FindResultsTitle");
        FilesNavItem.Content = Loc.Get("Files");
        OutlineNavItem.Content = Loc.Get("Outline");
        FavoritesHeaderText.Text = Loc.Get("Favorites");
        ToolTipService.SetToolTip(SearchButton, Loc.Get("SearchInFolder"));
        ToolTipService.SetToolTip(FolderUpButton, Loc.Get("ParentFolder"));
        ToolTipService.SetToolTip(FolderRevealButton, Loc.Get("RevealCurrentFile"));
        SearchBox.PlaceholderText = Loc.Get("SearchPlaceholder");
        OpenFolderButton.Content = Loc.Get("OpenFolder");
        ApplyReadOnlyBadge();
        ShowSaveState();
        ShowZoom();
    }

    /// <summary>
    /// Dialogs follow the theme in force, custom ones included: a dark theme with the app set to light would
    /// otherwise open a light settings dialog over a dark window.
    /// </summary>
    private ElementTheme DialogTheme => EffectiveTheme switch
    {
        AppTheme.System => IsDarkTheme ? ElementTheme.Dark : ElementTheme.Light,
        AppTheme.Light => ElementTheme.Light,
        _ => ElementTheme.Dark,
    };

    /// <summary>The settings dialog, while it is up: the shortcut that opens it closes it again.</summary>
    private SettingsDialog? settingsDialog;

    /// <summary>
    /// Shows a dialog and gives the keyboard back to the editor when it closes: a dialog takes the keyboard into the
    /// app's own window, and without this keys went nowhere until the reader clicked into the document.
    /// </summary>
    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        openDialogs++;
        Services.WebViewCaret.Release(EditorView, NativeWindow());
        try { return await Services.DialogKeys.CloseOnEscape(dialog).ShowAsync(); }
        finally
        {
            openDialogs--;
            Services.WebViewCaret.Focus(EditorView);
        }
    }

    private async Task ShowSettingsAsync()
    {
        if (settingsDialog != null)
        {
            settingsDialog.Hide();
            settingsDialog = null;
            return;
        }
        // No accelerator tooltips: the one for Ctrl+, (a key without a VirtualKey name) read "Ctrl+None".
        var dialog = new SettingsDialog(settings) { XamlRoot = XamlRoot, RequestedTheme = DialogTheme, KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden };
        PaintFromTheme(dialog);
        // A dialog takes the keyboard with it, so the shortcut has to be on the dialog as well for the second
        // press to close what the first one opened.
        if (settings.Shortcuts.Get(ShortcutCommand.Settings).ToAccelerator() is { } accelerator)
        {
            var close = new KeyboardAccelerator { Key = accelerator.key, Modifiers = accelerator.modifiers };
            close.Invoked += (sender, e) => { e.Handled = true; dialog.Hide(); };
            dialog.KeyboardAccelerators.Add(close);
        }
        settingsDialog = dialog;
        try
        {
            await ShowDialogAsync(dialog);
        }
        finally
        {
            if (settingsDialog == dialog) settingsDialog = null;
        }
    }

    /// <summary>Resize table, starting from the table's own size; null when cancelled.</summary>
    private async Task<object?> ResizeTableAsync(int rows, int columns)
    {
        var rowBox = new NumberBox { Header = "Rows", Value = rows > 0 ? rows : 3, Minimum = 1, Maximum = 50, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var columnBox = new NumberBox { Header = "Columns", Value = columns > 0 ? columns : 3, Minimum = 1, Maximum = 20, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var dialog = new ContentDialog { Title = Loc.Get("ResizeTable"), Content = new StackPanel { Spacing = 8, Children = { rowBox, columnBox } }, PrimaryButtonText = Loc.Get("OK"), CloseButtonText = Loc.Get("Cancel"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
        if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary) return null;
        return new { rows = (int)rowBox.Value, columns = (int)columnBox.Value };
    }

    private async Task InsertTableAsync()
    {
        var rows = new NumberBox { Header = "Rows", Value = 3, Minimum = 1, Maximum = 50, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var cols = new NumberBox { Header = "Columns", Value = 3, Minimum = 1, Maximum = 20, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
        var dialog = new ContentDialog { Title = Loc.Get("Table"), Content = new StackPanel { Spacing = 8, Children = { rows, cols } }, PrimaryButtonText = Loc.Get("OK"), CloseButtonText = Loc.Get("Cancel"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
            await Post("InsertTable", new { rows = (int)rows.Value, columns = (int)cols.Value });
    }

    /// <summary>
    /// Reads an HTML file and hands it to the editor, which turns it into Markdown and puts it in the current
    /// document as an ordinary edit — so it can be undone and has to be saved.
    /// </summary>
    private async Task ImportHtmlAsync()
    {
        if (document == null) return;
        string? path;
        if (UseBuiltInPicker)
            path = await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.OpenFile, null, new[] { ".html", ".htm" });
        else
        {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".html");
            picker.FileTypeFilter.Add(".htm");
            InitPicker(picker);
            path = (await picker.PickSingleFileAsync())?.Path;
        }
        if (path == null) return;
        try
        {
            var text = await File.ReadAllTextAsync(path);
            await Post("ImportFile", new { type = "html", text });
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.Get("ImportHtml"), ex.Message);
        }
    }

    /// <summary>The document model asking for a line in the status bar (see IHostUi).</summary>
    public void ShowStatus(string message) => DispatcherQueue.TryEnqueue(() => SetStatus(message));

    private async Task ExportHtmlAsync()
    {
        if (document == null) return;
        var suggested = Path.GetFileNameWithoutExtension(document.FileName) + ".html";
        string? path;
        if (UseBuiltInPicker)
        {
            path = await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.SaveFile, suggested, new[] { ".html", ".htm" });
        }
        else
        {
            var picker = new FileSavePicker { SuggestedFileName = suggested };
            picker.FileTypeChoices.Add("HTML", new List<string> { ".html" });
            InitPicker(picker);
            path = (await picker.PickSaveFileAsync())?.Path;
        }
        if (path == null) return;
        await Post("Export", new { type = "html", context = new { filePath = path }, basePath = document.BasePath, title = Path.GetFileNameWithoutExtension(document.FileName), options = new { } });
    }

    private readonly Dictionary<string, Func<string, Task>> exportContinuations = new();

    /// <summary>Renders the document to a temporary HTML file and then does something else with it.</summary>
    private async Task ExportThroughHtmlAsync(Func<string, Task> then)
    {
        if (document == null) return;
        var path = Path.Combine(Path.GetTempPath(), $"typedown-export-{Guid.NewGuid():N}.html");
        lock (exportContinuations) exportContinuations[path] = then;
        await Post("Export", new { type = "html", context = new { filePath = path, print = true }, basePath = document.BasePath, title = Path.GetFileNameWithoutExtension(document.FileName), options = new { } });
    }

    /// <summary>Writes the document to a PDF through WebKitGTK's printer, with no dialog in the way.</summary>
    private async Task ExportPdfAsync()
    {
        if (document == null) return;
        var suggested = Path.GetFileNameWithoutExtension(document.FileName) + ".pdf";
        string? target;
        if (UseBuiltInPicker)
            target = await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.SaveFile, suggested, new[] { ".pdf" });
        else
            target = await PickSaveFileAsync(suggested);
        if (target == null) return;
        if (!target.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) target += ".pdf";
        if (!WebKitExport.Available)
        {
            await ShowErrorAsync(Loc.Get("ExportPdf"), Loc.Get("PdfUnavailable"));
            return;
        }
        SetStatus(Loc.Get("Exporting"));
        await ExportThroughHtmlAsync(async html =>
        {
            var ok = await WebKitExport.ExportPdfAsync(html, target!);
            try { File.Delete(html); } catch { }
            if (ok)
            {
                SetStatus(Loc.Format("Exported", target!));
                if (settings.OpenFolderAfterExport) OpenContainingFolder(target!);
            }
            else
            {
                await ShowErrorAsync(Loc.Get("ExportPdf"), Loc.Get("PdfFailed"));
            }
        });
    }

    /// <summary>Writes the document to a PNG: the whole page in one picture, however long it is.</summary>
    private async Task ExportImageAsync()
    {
        if (document == null) return;
        var suggested = Path.GetFileNameWithoutExtension(document.FileName) + ".png";
        string? target;
        if (UseBuiltInPicker)
            target = await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.SaveFile, suggested, new[] { ".png" });
        else
            target = await PickSaveFileAsync(suggested);
        if (target == null) return;
        if (!target.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) target += ".png";
        if (!WebKitExport.Available)
        {
            await ShowErrorAsync(Loc.Get("ExportImage"), Loc.Get("PdfUnavailable"));
            return;
        }
        SetStatus(Loc.Get("Exporting"));
        await ExportThroughHtmlAsync(async html =>
        {
            var ok = await WebKitExport.ExportImageAsync(html, target!);
            try { File.Delete(html); } catch { }
            if (ok)
            {
                SetStatus(Loc.Format("Exported", target!));
                if (settings.OpenFolderAfterExport) OpenContainingFolder(target!);
            }
            else
            {
                await ShowErrorAsync(Loc.Get("ExportImage"), Loc.Get("ImageFailed"));
            }
        });
    }

    /// <summary>
    /// Prints through WebKitGTK's own print dialog. Where that is not available the document is opened in the
    /// browser instead, whose print dialog can do the same job.
    /// </summary>
    private async Task PrintAsync()
    {
        if (document == null) return;
        await ExportThroughHtmlAsync(async html =>
        {
            if (WebKitExport.Available && await WebKitExport.PrintAsync(html))
            {
                try { File.Delete(html); } catch { }
                return;
            }
            OpenPath(html); // the browser's print dialog does the printing / "save as PDF"
            SetStatus(Loc.Get("PrintOpened"));
        });
    }

    private async Task ShareToHedgeDocAsync()
    {
        if (document == null) return;
        if (string.IsNullOrWhiteSpace(settings.HedgeDocServer))
        {
            await ShowErrorAsync(Loc.Get("ShareHedgeDoc"), Loc.Get("NotConfigured"));
            await ShowSettingsAsync();
            return;
        }
        try
        {
            // HedgeDoc 1.x cannot update a note over HTTP, so re-sharing an unchanged document hands back the
            // previous links and a changed one asks before creating a new note (and a new link).
            if (!await document.FlushContentAsync())
            {
                await ShowErrorAsync(Loc.Get("Error"), Loc.Get("EditorNotResponding"));
                return;
            }
            // Local pictures are files on this computer: the note's readers would not see them.
            if (automationWindow != null && (await new ImageBatchUpload(settings, automationWindow).LocalImagesOfDocumentAsync()).Count is var local and > 0)
            {
                var ask = new ContentDialog { Title = Loc.Get("ShareHedgeDoc"), Content = new TextBlock { Text = string.Format(Loc.Get("UploadHedgeDocPrompt"), local), TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = Loc.Get("UploadFirst"), SecondaryButtonText = Loc.Get("ShareAnyway"), CloseButtonText = Loc.Get("Cancel"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
                var answer = await ShowDialogAsync(ask);
                if (answer == ContentDialogResult.None) return;
                if (answer == ContentDialogResult.Primary && !await UploadLocalImagesAsync()) return;
                if (!await document.FlushContentAsync()) return;
            }
            var markdown = document.Markdown;
            var hash = SafeFile.Hash(markdown);
            var previous = HedgeDocShareMemory.Get(document.FilePath);
            if (previous != null)
            {
                var previousResult = new HedgeDocShareResult { NoteUrl = previous.NoteUrl, PublishedUrl = previous.PublishedUrl };
                if (previous.ContentHash == hash)
                {
                    await ShowShareResultAsync(previousResult, Loc.Get("HedgeDocUnchanged"));
                    return;
                }
                var dialog = new ContentDialog { Title = Loc.Get("Shared"), Content = new TextBlock { Text = Loc.Get("HedgeDocChangedPrompt"), TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = Loc.Get("ReUpload"), SecondaryButtonText = Loc.Get("UseOldLink"), CloseButtonText = Loc.Get("Cancel"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
                var choice = await ShowDialogAsync(dialog);
                if (choice == ContentDialogResult.Secondary) { await ShowShareResultAsync(previousResult, null); return; }
                if (choice != ContentDialogResult.Primary) return;
            }
            SetStatus("HedgeDoc…");
            var result = await HedgeDocService.ShareAsync(settings.HedgeDocServer, markdown, settings.HedgeDocEmail, settings.HedgeDocPassword, settings.HedgeDocPublishReadOnly);
            HedgeDocShareMemory.Set(document.FilePath, result, hash);
            await ShowShareResultAsync(result, null);
            SetStatus(result.ShareUrl);
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
        }
    }

    /// <summary>Shows the HedgeDoc links (read-only + editable) with copy / open-in-browser, optionally under a note.</summary>
    private async Task ShowShareResultAsync(HedgeDocShareResult result, string? note)
    {
        var panel = new StackPanel { Spacing = 8, MinWidth = 420 };
        if (note != null) panel.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap });
        if (result.PublishedUrl != null) { panel.Children.Add(new TextBlock { Text = Loc.Get("ReadOnlyLink") }); panel.Children.Add(new TextBox { Text = result.PublishedUrl, IsReadOnly = true, Width = 420 }); }
        panel.Children.Add(new TextBlock { Text = Loc.Get("EditLink") });
        panel.Children.Add(new TextBox { Text = result.NoteUrl, IsReadOnly = true, Width = 420 }); // a long link would widen the dialog
        if (result.PublishedUrl == null) panel.Children.Add(new TextBlock { Text = Loc.Get("EditableWarning"), Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        var dialog = new ContentDialog { Title = Loc.Get("Shared"), Content = panel, PrimaryButtonText = Loc.Get("CopyLink"), SecondaryButtonText = Loc.Get("OpenInBrowser"), CloseButtonText = Loc.Get("Close"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
        var choice = await ShowDialogAsync(dialog);
        if (choice == ContentDialogResult.Primary) { var p = new DataPackage(); p.SetText(result.ShareUrl); Services.ClipboardWrite.Set(p); }
        else if (choice == ContentDialogResult.Secondary) await Launcher.LaunchUriAsync(new Uri(result.ShareUrl));
    }

    // ---- window ----------------------------------------------------------------------------------------------------

    private void HookWindowClosing()
    {
        try
        {
            if (window?.AppWindow is { } appWindow)
                appWindow.Closing += (_, args) =>
                {
                    if (closing) return;
                    args.Cancel = true;
                    DispatcherQueue.TryEnqueue(async () => await ExitAsync());
                };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[Typedown.Uno] AppWindow.Closing unavailable: {ex.Message}");
        }
    }

    /// <summary>
    /// Closes this window. <paramref name="quit"/> (File > Exit) also ends the program when this is its last window,
    /// which closing the window alone no longer does on macOS (Services.MacKeepRunning).
    /// </summary>
    private async Task ExitAsync(bool quit = false)
    {
        if (closing) return;
        if (tabs != null && !await tabs.AskToSaveAllAsync()) return;
        closing = true;
        // Where it is, kept before the settings are written: the last window closed decides where the next start comes up.
        KeepPlacementNow();
        tabs?.SaveSession(workFolder);
        // The last window: the scratchpad closed first, so its place (a setting) is in the settings written now.
        if (App.Windows.Count <= 1) Views.ScratchpadWindow.CloseForExit();
        await Task.WhenAll(settings.FlushAsync(), SessionMemory.FlushAsync(), CursorMemory.FlushAsync(), HedgeDocShareMemory.FlushAsync(), ScratchpadStore.Shared.FlushAsync());
        document?.Dispose();
        // Closing the window is enough: the app exits once the last one is gone (except on macOS, see above).
        var last = App.Windows.Count <= 1;
        if (window != null) window.Close();
        else Application.Current.Exit();
        if (quit && last && Services.MacKeepRunning.Active) Application.Current.Exit();
    }

    /// <summary>
    /// Opens another window, optionally with a file already loaded. A file open in a window already (this one too) is
    /// shown there instead: a window of its own would have come up empty, the file not opened twice.
    /// </summary>
    private void NewWindow(string? file = null)
    {
        if (file != null && App.ShowWhereOpen(file) != null) return;
        // This window's place kept first: the new one comes set off from it, not from wherever a window was kept last.
        KeepPlacementNow();
        App.CreateWindow(file);
    }

    private void RegisterForAutomation()
    {
        automationWindow = new Automation.AutomationWindow
        {
            Document = document!,
            Tabs = tabs!,
            StartupReady = automationStartup.Task,
            IsVisible = () => window?.Visible ?? true,
            Activate = () => window?.Activate(),
            Window = () => window,
            EditorSize = () => (EditorView.ActualWidth, EditorView.ActualHeight),
            SetConnected = connected => { automationConnected = connected; UpdateTitle(); },
            ShowNotice = notice => { automationNotice = notice; UpdateTitle(); },
            Notice = () => automationNotice,
        };
        Automation.AutomationWindows.Register(automationWindow, DispatcherQueue);
        Automation.AutomationRuntime.Initialize(settings);
    }

    private void UpdateTitle()
    {
        var title = document?.Title ?? "Typedown";
        if (settings.ReadOnly) title += " \u00b7 " + Loc.Get("ReadOnly");
        // Neither can be turned off by a client: the reader always sees that a program is connected or just wrote.
        if (automationNotice != null) title += " \u00b7 " + automationNotice;
        else if (automationConnected) title += " \u00b7 " + Loc.Get("AutomationConnected");
        if (window != null) window.Title = title;
        // Uno publishes the title as Latin-1 and, under a window manager, not at all after the window is up;
        // non-ASCII titles need UTF-8, and each window gets its own. Pass the full title (with the reading-mode
        // suffix) so it reaches the native title bar too, not just document.Title.
        PublishNativeChrome(title);
        StatusText.Text = document?.FilePath ?? Loc.Get("Untitled");
    }

    /// <summary>
    /// About: what this build is, and the versions a bug report needs — the editor bundle, Uno, the .NET
    /// runtime and the system web engine all change what the same document looks like. One button puts the
    /// whole block on the clipboard so it can be pasted into an issue.
    /// </summary>
    private async Task ShowAboutAsync()
    {
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = Loc.Get("AboutText"), TextWrapping = TextWrapping.Wrap });
        var details = new StackPanel { Spacing = 2 };
        foreach (var (label, value) in Services.AppInfo.Lines())
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var name = new TextBlock { Text = label, Opacity = 0.7 };
            var text = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            Grid.SetColumn(text, 1);
            row.Children.Add(name);
            row.Children.Add(text);
            details.Children.Add(row);
        }
        panel.Children.Add(details);
        panel.Children.Add(new TextBlock { Text = Loc.Get("AboutIssue"), Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new HyperlinkButton { Content = Loc.Get("ReportIssue"), NavigateUri = new Uri("https://github.com/flintt/Typedown-Uno/issues"), Padding = new Thickness(0) });
        var dialog = new ContentDialog
        {
            Title = Loc.Get("About"),
            Content = panel,
            PrimaryButtonText = Loc.Get("CopyInfo"),
            CloseButtonText = Loc.Get("OK"),
            XamlRoot = XamlRoot,
            RequestedTheme = DialogTheme,
        };
        if (await ShowDialogAsync(dialog) == ContentDialogResult.Primary)
        {
            var package = new DataPackage();
            package.SetText(Services.AppInfo.Summary());
            Services.ClipboardWrite.Set(package);
            SetStatus(Loc.Get("Copied"));
        }
    }

    /// <summary>
    /// The X11 window backing this page. Looking it up can fail while the window is still coming up (and it
    /// always failed on a normal desktop before the search became recursive), so it is retried until found.
    /// </summary>
    private IntPtr NativeWindow()
    {
        if (nativeWindow == IntPtr.Zero) nativeWindow = Services.X11Window.FindByTitle(options.Marker);
        return nativeWindow;
    }

    private DateTime lastXamlWheel;

    /// <summary>
    /// Scrolling with the wheel over the shell (the file tree, the outline, a dialog) does nothing in a VNC
    /// session: Uno reads the wheel from XInput2 scroll valuators, which a pointer driven through XTEST does
    /// not have. <see cref="Services.X11Window.ListenForWheel"/> reports the legacy wheel buttons instead, and
    /// what arrives here is applied to the scroll viewer under the pointer — but only while Uno itself is not
    /// delivering wheel events, so a normal mouse keeps its own (smooth) scrolling and never scrolls twice.
    /// </summary>
    private void HookWheelFallback()
    {
        AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => lastXamlWheel = DateTime.UtcNow), true);
        Services.X11Window.WheelScrolled += OnNativeWheel;
    }

    private void OnNativeWheel(IntPtr source, int x, int y, int notches)
    {
        if (source != nativeWindow) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            // Give Uno's own wheel handling a moment: when it delivers the notch (a mouse with a scroll axis)
            // this fallback stays out of the way. The suppression is per notch rather than permanent, so one
            // stray wheel event cannot switch the fallback off for the rest of the session.
            await Task.Delay(60);
            if ((DateTime.UtcNow - lastXamlWheel).TotalMilliseconds < 400) return;
            var scale = XamlRoot?.RasterizationScale ?? 1;
            if (scale <= 0) scale = 1;
            var point = new Windows.Foundation.Point(x / scale, y / scale);
            if (WheelOverTabs(point, notches)) return;
            var scroller = ScrollerAt(point);
            // three lines per notch, the usual step for a ScrollViewer
            scroller?.ChangeView(null, scroller.VerticalOffset - notches * 48, null, true);
        });
    }

    private void OnTabBarWheel(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(TabBar).Properties.MouseWheelDelta;
        if (tabs == null || delta == 0) return;
        e.Handled = true;
        _ = tabs.SwitchRelativeAsync(delta > 0 ? -1 : 1);
    }

    /// <summary>
    /// handledEventsToo: once there are more tabs than fit, the strip's own scroll viewer takes the wheel and
    /// marks it handled, so a plain handler never sees it and the wheel only slid the strip sideways.
    /// </summary>
    private void HookTabBarWheel() =>
        TabBar.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnTabBarWheel), true);

    /// <summary>
    /// The wheel over the tab strip moves between tabs rather than scrolling anything: up goes to the tab on
    /// the left, down to the one on the right. This is the fallback path for X11, where the wheel does not
    /// reach XAML at all (see <see cref="OnNativeWheel"/>); <see cref="OnTabBarWheel"/> is the same thing for
    /// the platforms where it does.
    /// </summary>
    private bool WheelOverTabs(Windows.Foundation.Point point, int notches)
    {
        if (tabs == null || TabBar.Visibility != Visibility.Visible || notches == 0) return false;
        if (XamlRoot?.Content is not UIElement reference || !Contains(TabBar, point, reference)) return false;
        _ = tabs.SwitchRelativeAsync(notches > 0 ? -1 : 1);
        return true;
    }

    /// <summary>
    /// The innermost scrollable ScrollViewer under a point. Hit testing through FindElementsInHostCoordinates
    /// comes back empty here, so the visual tree is walked instead and each scroll viewer's bounds are mapped
    /// into window coordinates. Open dialogs and flyouts live in their own popups and are checked first.
    /// </summary>
    private ScrollViewer? ScrollerAt(Windows.Foundation.Point point)
    {
        if (XamlRoot?.Content is not UIElement reference) return null;
        var roots = new List<DependencyObject>();
        foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(XamlRoot))
            if (popup.Child != null) roots.Add(popup.Child);
        roots.Add(this);
        foreach (var root in roots)
        {
            var found = DeepestScroller(root, point, reference);
            if (found != null) return found;
        }
        return null;
    }

    private static ScrollViewer? DeepestScroller(DependencyObject root, Windows.Foundation.Point point, UIElement reference)
    {
        ScrollViewer? best = null;
        var bestDepth = -1;
        void Walk(DependencyObject node, int depth)
        {
            if (depth > 32) return;
            // A hidden branch keeps its layout: the file tree and the outline sit on top of each other and only
            // one is visible, so without this the hidden one's scroll viewer could win the hit test and the
            // wheel would appear to do nothing.
            if (node is UIElement { Visibility: Visibility.Collapsed }) return;
            if (node is ScrollViewer { ScrollableHeight: > 0 } scroller && depth > bestDepth && Contains(scroller, point, reference))
            {
                best = scroller;
                bestDepth = depth;
            }
            var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++) Walk(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(node, i), depth + 1);
        }
        Walk(root, 0);
        return best;
    }

    private static bool Contains(FrameworkElement element, Windows.Foundation.Point point, UIElement reference)
    {
        try
        {
            var origin = element.TransformToVisual(reference).TransformPoint(new Windows.Foundation.Point(0, 0));
            return point.X >= origin.X && point.X <= origin.X + element.ActualWidth
                && point.Y >= origin.Y && point.Y <= origin.Y + element.ActualHeight;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Publishes the UTF-8 title and, once, the app icon on this window.</summary>
    private void PublishNativeChrome(string? title = null)
    {
        var handle = NativeWindow();
        if (handle == IntPtr.Zero) return;
        Services.X11Window.SetTitle(handle, title ?? document?.Title ?? "Typedown");
        // The handle can arrive late, so the wheel listener is started here rather than once at load time.
        Services.X11Window.ListenForWheel(handle);
        if (nativeIconApplied) return;
        nativeIconApplied = true;
        Services.X11Window.SetIcon(handle, Path.Combine(AppContext.BaseDirectory, "Assets", "typedown.png"));
    }

    private static void OpenContainingFolder(string path) => OpenPath(Path.GetDirectoryName(path));

    /// <summary>A picture's address in the Markdown as a file on this computer: file:// or a path, relative to the document's folder.</summary>
    internal static string? LocalImagePath(string? src, string? basePath)
    {
        if (string.IsNullOrWhiteSpace(src)) return null;
        try
        {
            if (Uri.TryCreate(src, UriKind.Absolute, out var uri) && !(OperatingSystem.IsWindows() && src.Length > 1 && src[1] == ':'))
                return uri.IsFile ? uri.LocalPath : null;
            var path = Uri.UnescapeDataString(src.Split('?', '#')[0]);
            return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(basePath ?? Environment.CurrentDirectory, path));
        }
        catch (Exception) { return null; }
    }

    private static void OpenPath(string? path)
    {
        if (path == null) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Services.Log.Error($"open {path} failed", ex);
        }
    }

    private void SetStatus(string text)
    {
        _ = DispatcherQueue.TryEnqueue(() => StatusText.Text = text);
        Services.Log.Write(text);
    }

    // ---- IHostUi ------------------------------------------------------------------------------------------------------

    private static void InitPicker(object picker)
    {
#if WINDOWS
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
#endif
    }

    /// <summary>
    /// Linux gets the app's own chooser: the platform pickers there go through the XDG desktop portal, which is
    /// absent on many desktops, and then the dialog simply never appears. Windows and macOS keep the native one.
    /// </summary>
    private bool fullScreen;

    /// <summary>Full screen through the window presenter; not every platform backend has one.</summary>
    private void ToggleFullScreen()
    {
        try
        {
            var appWindow = window?.AppWindow;
            if (appWindow == null) return;
            fullScreen = !fullScreen;
            appWindow.SetPresenter(fullScreen
                ? Microsoft.UI.Windowing.AppWindowPresenterKind.FullScreen
                : Microsoft.UI.Windowing.AppWindowPresenterKind.Default);
        }
        catch (Exception ex)
        {
            Services.Log.Error("full screen", ex);
        }
    }

    private static bool UseBuiltInPicker => OperatingSystem.IsLinux();

    private string PickerStartDirectory => workFolder
        ?? (document?.FilePath != null ? Path.GetDirectoryName(document.FilePath) : null)
        ?? settings.LastFolder
        ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    private async Task<string?> ShowBuiltInPickerAsync(FilePickerDialog.PickerMode mode, string? suggestedName = null, IEnumerable<string>? extensions = null)
    {
        var dialog = new FilePickerDialog(mode, PickerStartDirectory, suggestedName, extensions) { XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
        await ShowDialogAsync(dialog);
        return dialog.SelectedPath;
    }

    public async Task<string?> PickOpenFileAsync()
    {
        if (UseBuiltInPicker) return await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.OpenFile, null, FolderItem.MarkdownExtensions);
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        foreach (var ext in FolderItem.MarkdownExtensions) picker.FileTypeFilter.Add(ext);
        InitPicker(picker);
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    public async Task<string?> PickSaveFileAsync(string? suggestedName)
    {
        if (UseBuiltInPicker) return await ShowBuiltInPickerAsync(FilePickerDialog.PickerMode.SaveFile, suggestedName ?? "Untitled.md");
        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = suggestedName ?? "Untitled.md" };
        picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
        picker.FileTypeChoices.Add("Text", new List<string> { ".txt" });
        InitPicker(picker);
        var file = await picker.PickSaveFileAsync();
        return file?.Path;
    }

    /// <summary>Each document open in this window: its id and file (the one shown as it is now, not as last captured).</summary>
    private IEnumerable<(string DocumentId, string? Path)> OpenDocuments() =>
        tabs == null ? Enumerable.Empty<(string, string?)>()
            : tabs.Tabs.Select(t => t == tabs.ActiveTab && document != null ? (document.DocumentId, document.FilePath) : (t.DocumentId, t.FilePath)).ToList();

    /// <summary>The files of the documents open in this window (none for an untitled one).</summary>
    public IEnumerable<string?> OpenPaths() => OpenDocuments().Select(d => d.Path);

    /// <summary>
    /// This window brought to the front with the tab of <paramref name="path"/>, which it has open, shown: an open of
    /// the file from another window, the folder pane or another launch comes here (App.ShowWhereOpen).
    /// </summary>
    public void ShowOpenFile(string path)
    {
        window?.Activate();
        // Asked by another launch, nothing typed in the program: the window manager would leave it behind (X11Window.Activate).
        if (OperatingSystem.IsLinux())
        {
            Services.Log.Write($"open: window 0x{(long)NativeWindow():x} asked to the front");
            Services.X11Window.Activate(NativeWindow());
        }
        if (tabs?.FindByPath(path) is not { } tab || tab == tabs.ActiveTab) return;
        DispatcherQueue.TryEnqueue(async () =>
        {
            if (tabs.Tabs.Contains(tab) && tab != tabs.ActiveTab) await tabs.SwitchToAsync(tab);
        });
    }

    // A save as onto a file open in another tab, or in another window of the program, is refused (Services.SaveAsRun).
    public bool IsOpenElsewhere(string path, string documentId) =>
        SaveAsRun.HeldByAnother(path, documentId, App.Pages.SelectMany(page => page.OpenDocuments()));

    public async Task<DocumentViewModel.AskResult> AskSaveAsync(string fileName)
    {
        var dialog = new ContentDialog
        {
            Title = Loc.Get("SaveChanges"),
            Content = Loc.Format("HasUnsaved", fileName),
            PrimaryButtonText = Loc.Get("Save"),
            SecondaryButtonText = Loc.Get("DontSave"),
            CloseButtonText = Loc.Get("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = XamlRoot, RequestedTheme = DialogTheme,
        };
        return await ShowDialogAsync(dialog) switch
        {
            ContentDialogResult.Primary => DocumentViewModel.AskResult.Yes,
            ContentDialogResult.Secondary => DocumentViewModel.AskResult.No,
            _ => DocumentViewModel.AskResult.Cancel,
        };
    }

    public async Task<bool> ConfirmAsync(string title, string message, string yes, string no, bool noIsDefault = false)
    {
        var dialog = new ContentDialog { Title = title, Content = message, PrimaryButtonText = yes, CloseButtonText = no, XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
        if (noIsDefault) dialog.DefaultButton = ContentDialogButton.Close;
        return await ShowDialogAsync(dialog) == ContentDialogResult.Primary;
    }

    /// <summary>
    /// An image inserted while its action is Upload: its web address, or - when the upload fails - the error is shown
    /// and the picture goes in as it would without uploading (copied to the images folder).
    /// </summary>
    private async Task<string> UploadOrKeepAsync(string path, Func<string>? keepOnFailure = null)
    {
        try
        {
            SetStatus(Loc.Get("UploadImagesTitle") + "…");
            return (await ImageUploader.UploadAsync(settings, path, document?.FilePath)).url;
        }
        catch (Exception ex)
        {
            Services.Log.Error("upload image", ex);
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
            return keepOnFailure?.Invoke() ?? ImagePaths.PlaceImage(path, document?.FilePath, settings);
        }
    }

    /// <summary>
    /// File > Upload local images, with a progress dialog that can cancel and a dialog with the result. False when
    /// nothing was uploaded because there is no configuration or the person cancelled.
    /// </summary>
    private async Task<bool> UploadLocalImagesAsync()
    {
        if (automationWindow == null || document == null) return false;
        var title = Loc.Get("UploadImagesTitle");
        try
        {
            var batch = new ImageBatchUpload(settings, automationWindow);
            if ((await batch.LocalImagesOfDocumentAsync()).Count == 0)
            {
                await ShowErrorAsync(title, Loc.Get("UploadNone"));
                return true;
            }
            if (!ImageUploader.IsConfigured(settings))
            {
                var open = new ContentDialog { Title = title, Content = new TextBlock { Text = Loc.Get("UploadNoConfig"), TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = Loc.Get("UploadOpenSettings"), CloseButtonText = Loc.Get("Cancel"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
                if (await ShowDialogAsync(open) == ContentDialogResult.Primary) await ShowSettingsAsync();
                return false;
            }

            var status = new TextBlock { Text = string.Format(Loc.Get("UploadProgress"), 1, "…"), TextWrapping = TextWrapping.Wrap };
            var bar = new ProgressBar { IsIndeterminate = true, Margin = new Thickness(0, 12, 0, 0), MinWidth = 320 };
            var panel = new StackPanel();
            panel.Children.Add(status);
            panel.Children.Add(bar);
            var progressDialog = new ContentDialog { Title = title, Content = panel, CloseButtonText = Loc.Get("Cancel"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
            using var cancel = new CancellationTokenSource();
            var finished = false;
            // Hidden before it has opened, a dialog would open anyway and wait for a click: the uploads (instant when
            // the history knows every picture) start once it is on screen.
            var opened = new TaskCompletionSource();
            progressDialog.Opened += (_, _) => opened.TrySetResult();
            var shown = ShowDialogAsync(progressDialog);
            await Task.WhenAny(opened.Task, Task.Delay(3000));
            _ = shown.ContinueWith(_ => { if (!finished) cancel.Cancel(); }, TaskScheduler.FromCurrentSynchronizationContext());
            var progress = new Progress<(int done, int total)>(p =>
            {
                status.Text = string.Format(Loc.Get("UploadProgress"), Math.Min(p.done + 1, p.total), p.total);
                bar.IsIndeterminate = false;
                bar.Maximum = Math.Max(p.total, 1);
                bar.Value = p.done;
            });
            ImageBatchUpload.Result result;
            try { result = await batch.RunAsync(progress, cancel.Token); }
            finally
            {
                finished = true;
                progressDialog.Hide();
                await shown;
            }
            if (result.NoConfig) return false;

            var summary = string.Format(Loc.Get(result.Cancelled ? "UploadCancelled" : "UploadDone"), result.Uploaded, result.Files);
            if (result.Reused > 0) summary += " " + string.Format(Loc.Get("UploadReused"), result.Reused);
            var content = new StackPanel { Spacing = 8 };
            content.Children.Add(new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap });
            if (result.Failures.Count > 0)
            {
                content.Children.Add(new TextBlock { Text = Loc.Get("UploadNotUploaded"), TextWrapping = TextWrapping.Wrap });
                content.Children.Add(new ScrollViewer
                {
                    MaxHeight = 240,
                    Content = new TextBlock { Text = string.Join("\n", result.Failures.Select(f => $"{f.Address}: {f.Reason}")), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                });
            }
            await ShowDialogAsync(new ContentDialog { Title = title, Content = content, CloseButtonText = Loc.Get("OK"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme });
            SetStatus(summary);
            return !result.Cancelled;
        }
        catch (Exception ex)
        {
            await ShowErrorAsync(Loc.Get("Error"), ex.Message);
            return false;
        }
    }

    public async Task ShowErrorAsync(string title, string message)
    {
        var dialog = new ContentDialog { Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, CloseButtonText = Loc.Get("OK"), XamlRoot = XamlRoot, RequestedTheme = DialogTheme };
        await ShowDialogAsync(dialog);
    }
}

internal static class MenuExtensions
{
    public static MenuFlyoutItem OnClick(this MenuFlyoutItem item, Action action)
    {
        item.Click += (_, _) => action();
        return item;
    }
}
