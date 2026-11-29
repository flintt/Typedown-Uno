using System.Globalization;

namespace Typedown.Uno.Services;

/// <summary>UI strings (English and Simplified Chinese). Menus are built in code, so a dictionary is enough.</summary>
public static class Loc
{
    private static readonly Dictionary<string, string> En = new()
    {
        ["CopyContent"] = "Copy Content",
        ["CtrlAndClickOpenLink"] = "Ctrl+Click to Open Link",
        ["InputFootnoteDefine"] = "Input Footnote Definition...",
        ["PlantUmlOff"] = "PlantUML diagrams are off (drawing sends the source to plantuml.com). Turn them on in Settings > Editor.",
        ["FirstEditWarning"] = "Editing this document in visual mode may rewrite some of its raw HTML. To keep it exactly as it is, edit it in source mode.",
        ["InputYAMLFrontMatter"] = "Input YAML Front Matter...",
        ["InputMathFormula"] = "Input Math...",
        ["InputLanguageIdentifier"] = "Input Language Identifier...",
        ["ClickToAddAnImage"] = "Click to add an image",
        ["LoadImageFail"] = "Failed to Load Image",
        ["FootnoteNotFound"] = "Footnote marker not found [^{identifier}]:",
        ["Create"] = "Create",
        ["GoTo"] = "Go to",
        ["File"] = "File", ["New"] = "New", ["NewTab"] = "New tab", ["Open"] = "Open…", ["OpenFolder"] = "Open folder…", ["Recent"] = "Open recent",
        ["RecentFolders"] = "Recent folders", ["ParentFolder"] = "Parent folder", ["OpenAsRoot"] = "Open as sidebar root",
        // A tab's right-click menu (MainPage.OnTabContextFlyoutOpening).
        ["TabCloseOthers"] = "Close others", ["TabCloseToTheRight"] = "Close tabs to the right", ["TabNotSavedYet"] = "Not saved to a file yet", ["TabShowInSidePane"] = "Show in side pane",
        ["Favorites"] = "Favorites", ["AddFavorite"] = "Add to favorites", ["RemoveFavorite"] = "Remove from favorites", ["ClearFavorites"] = "Clear favorites", ["RevealCurrentFile"] = "Show current file in folder",
        ["NoRecent"] = "(none)", ["ClearRecent"] = "Clear list", ["Save"] = "Save", ["SaveAs"] = "Save as…", ["ExportHtml"] = "Export HTML…",
        ["Home"] = "Home", ["HomeOnEmptyTab"] = "Show Home in an empty tab", ["HomeRecentFiles"] = "Recent files",
        ["ShareHedgeDoc"] = "Share to HedgeDoc…", ["Settings"] = "Settings…", ["CloseTab"] = "Close tab", ["Exit"] = "Exit",
        ["Edit"] = "Edit", ["Find"] = "Find…", ["FindNext"] = "Find next", ["FindPrevious"] = "Find previous", ["SelectAll"] = "Select all",
        ["Undo"] = "Undo", ["Redo"] = "Redo", ["Cut"] = "Cut", ["Copy"] = "Copy", ["Paste"] = "Paste",
        ["PasteAsPlainText"] = "Paste as plain text", ["DeleteSelection"] = "Delete", ["CopyAsPlainText"] = "Copy as plain text",
        ["CopyAsMarkdown"] = "Copy as Markdown", ["CopyAsHtml"] = "Copy as HTML", ["Replace"] = "Replace…",
        // The editor's context menu (uno-bridge): Copy as > Plain text; the items for the object right-clicked.
        ["CopyAsMenu"] = "Copy as", ["PlainTextFormat"] = "Plain text", ["CopyTable"] = "Copy table", ["TableSubmenu"] = "Table",
        ["OpenLinkItem"] = "Open link", ["CopyLinkAddress"] = "Copy link address", ["EditLinkItem"] = "Edit link", ["RemoveLink"] = "Remove link",
        ["CopyCodeItem"] = "Copy code", ["CopyFormulaItem"] = "Copy formula", ["CopyDiagramItem"] = "Copy diagram", ["OpenImageLocation"] = "Open image location",
        ["CmdUndo"] = "Undo", ["CmdRedo"] = "Redo", ["CmdReplace"] = "Replace",
        ["ReplaceWith"] = "Replace with", ["ReplaceAction"] = "Replace", ["ReplaceAll"] = "Replace all",
        ["LargeDocumentSourceMode"] = "A {0}k-character document opens in source mode; the View menu switches back.", ["ExportPdf"] = "Export PDF…", ["ExportImage"] = "Export picture…", ["ImageFailed"] = "The picture could not be written.", ["ImportHtml"] = "Import HTML…", ["CmdExportPdf"] = "Export PDF", ["Exporting"] = "Exporting…",
        ["PdfFailed"] = "The PDF could not be written.", ["PdfUnavailable"] = "PDF export needs WebKitGTK, which is not available here.",
        ["Paragraph"] = "Paragraph", ["Heading"] = "Heading", ["HeadingN"] = "Heading {0}", ["ParagraphPlain"] = "Paragraph", ["IncreaseHeading"] = "Increase heading level",
        ["DecreaseHeading"] = "Decrease heading level", ["Table"] = "Table…", ["ResizeTable"] = "Resize Table", ["CodeFences"] = "Code fences", ["MathBlock"] = "Math block", ["Quote"] = "Quote",
        ["QuoteIncrease"] = "Increase quote level", ["QuoteDecrease"] = "Decrease quote level", ["OrderedList"] = "Ordered list", ["UnorderedList"] = "Unordered list",
        ["DetailsBlock"] = "Details block",
        ["TaskList"] = "Task list", ["InsertBefore"] = "Insert paragraph before", ["InsertAfter"] = "Insert paragraph after", ["Chart"] = "Diagram", ["Mermaid"] = "Mermaid",
        ["FlowChart"] = "Flowchart", ["Sequence"] = "Sequence diagram", ["VegaLite"] = "Vega-Lite", ["PlantUml"] = "PlantUML", ["HorizontalLine"] = "Horizontal line",
        ["Toc"] = "Table of contents", ["FrontMatter"] = "YAML front matter", ["Footnote"] = "Footnote", ["LinkReference"] = "Link reference",
        ["Format"] = "Format", ["Strong"] = "Bold", ["Emphasis"] = "Italic", ["Underline"] = "Underline", ["InlineCode"] = "Inline code", ["InlineMath"] = "Inline math",
        ["Strikethrough"] = "Strikethrough", ["Highlight"] = "Highlight", ["Hyperlink"] = "Link", ["Image"] = "Image", ["ClearFormat"] = "Clear format",
        ["View"] = "View", ["NextTab"] = "Next tab", ["PreviousTab"] = "Previous tab", ["LastUsedTab"] = "Last used tab", ["FullScreen"] = "Full screen", ["CmdFullScreen"] = "Full screen", ["SourceCode"] = "Source code mode", ["FocusMode"] = "Focus mode", ["Typewriter"] = "Typewriter mode", ["ReadOnly"] = "Reading mode",
        ["HideDone"] = "Hide done items", ["HideDoneRun"] = "{0} hidden · Show",
        // The editor's zoom (View > Zoom in and the status bar's buttons) and the status bar's save state.
        ["ZoomIn"] = "Zoom in", ["ZoomOut"] = "Zoom out", ["ResetZoom"] = "Reset zoom", ["CmdZoomIn"] = "Zoom in", ["CmdZoomOut"] = "Zoom out", ["CmdResetZoom"] = "Reset zoom",
        ["SaveStateSaved"] = "Saved", ["SaveStateUnsaved"] = "Not saved", ["SaveStateLastSaved"] = "Last saved {0}",
        ["SidePane"] = "Side pane", ["Theme"] = "Theme", ["ThemeSystem"] = "System", ["ThemeLight"] = "Light", ["ThemeDark"] = "Dark", ["ThemeBlack"] = "Black",
        ["Help"] = "Help", ["About"] = "About",
        ["Files"] = "Files", ["Outline"] = "Outline", ["Search"] = "Search", ["SearchPlaceholder"] = "Search in folder…", ["NoFolder"] = "No folder open",
        // A heading dragged in the outline and its section not moved (MainPage.OutlineDrag.cs).
        ["OutlineMoveTooDeepNamed"] = "Not moved: “{0}” is a level {1} heading and would become level {2}, but Markdown has only six levels. Raise its level first, then drag again.",
        ["OutlineMoveTooDeep"] = "Not moved: a heading would go past level 6.", ["OutlineMoveIntoItself"] = "Not moved: a section can't go into itself.",
        ["FindResultsTitle"] = "Search in document", ["FindResultsCapped"] = "{0} matches (first {1} shown)",
        ["NoHeadings"] = "No headings", ["NoResults"] = "No results", ["Results"] = "{1} matches in {0} files",
        ["SearchNames"] = "Filename matches", ["SearchContents"] = "Content matches", ["SearchHits"] = "{0} results", ["SearchAlsoInContent"] = "Also in content",
        ["Untitled"] = "Untitled", ["Words"] = "{0} words", ["SaveChanges"] = "Save changes?", ["HasUnsaved"] = "{0} has unsaved changes.",
        ["DontSave"] = "Don't save", ["Cancel"] = "Cancel", ["OK"] = "OK", ["FileChanged"] = "File changed on disk", ["ReloadPrompt"] = "{0} was modified outside Typedown. Reload it and lose your changes?",
        ["Reload"] = "Reload", ["KeepMine"] = "Keep mine",
        ["PutBackTitle"] = "The file went back to an older version", ["PutBackContent"] = "“{0}” on disk went back to what was saved at {1}, older than the text in the editor. Sync folders sometimes do this. Keep the current text to save it to the file again.",
        ["KeepCurrentAndSave"] = "Keep current text", ["UseOlderVersion"] = "Use the older version",
        ["LossySaveTitle"] = "Save as UTF-8?", ["LossySaveContent"] = "This file's encoding could not be read exactly. Saving writes it as UTF-8, and the characters shown as � are lost for good.",
        ["LossySaveAsUtf8"] = "Save as UTF-8",
        ["CannotOpen"] = "Cannot open file", ["CannotSave"] = "Cannot save file", ["Error"] = "Error", ["EditorNotResponding"] = "The editor did not respond. The operation was stopped so recent text is not lost.",
        ["SaveAsTargetOpen"] = "This file is open in another tab or window. Close it there first, or save under another name.",
        ["FindPlaceholder"] = "Find", ["Close"] = "Close",
        ["FilesSection"] = "Files", ["StartupAction"] = "On startup", ["StartupNewFile"] = "New empty document", ["StartupOpenLast"] = "Open the last file", ["StartupRestoreSession"] = "Restore all documents of the last session",
        ["FolderStartup"] = "Folder on startup", ["FolderStartupNone"] = "None", ["FolderStartupOpenLast"] = "Last folder", ["FolderStartupOpenFixed"] = "A fixed folder",
        ["StartupFolder"] = "Fixed folder", ["Browse"] = "Browse…", ["OpenFilesInNewTab"] = "Open files in a new tab", ["StatusBar"] = "Show the status bar",
        ["WordCountMethod"] = "Status bar count", ["CountWords"] = "Words", ["CountCharacters"] = "Characters", ["CountParagraphs"] = "Paragraphs",
        ["AskBeforeReload"] = "Ask before reloading",
        ["ReloadUnsavedWithoutAsking"] = "Reload a file changed on disk even with unsaved changes",
        ["ReloadUnsavedWithoutAskingDescription"] = "With “Ask before reloading” off: the disk’s version is loaded with no question even when there are unsaved changes, which are kept as a copy and one undo step back",
        ["OpenFolderAfterExport"] = "Open the folder after exporting",
        ["LocalAutomation"] = "Allow local automation", ["LocalAutomationDescription"] = "Programs you run on this computer can read and edit open documents. The window title shows when one is connected.", ["HighlightAutomationChanges"] = "Highlight changes made by programs", ["HighlightAutomationChangesDescription"] = "Briefly highlights the text a connected program changed, so you can see what moved.", ["AutomationConnected"] = "Automation connected", ["AutomationWrote"] = "{0} edited {1}", ["TrimCodeBlock"] = "Trim unnecessary empty lines in code blocks",
        ["DetailsBlocks"] = "Foldable <details> blocks", ["DetailsBlocksDescription"] = "A <details> block, its summary and the Markdown in it are shown as one block that opens and closes; the file keeps its text as written.",
        ["AutoPairBracket"] = "Auto-pair brackets", ["AutoPairQuote"] = "Auto-pair quotes", ["AutoPairMarkdown"] = "Auto-pair Markdown syntax",
        ["RenderPlantUml"] = "Draw PlantUML diagrams", ["RenderPlantUmlDescription"] = "Sends the diagram's source to plantuml.com, which draws it",
        ["MermaidRenderer"] = "Mermaid diagram renderer",
        ["PlantUmlServer"] = "PlantUML server",
        ["ImagesInserted"] = "{0} images inserted",
        ["UploadLocalImages"] = "Upload local images",
        ["CmdUploadLocalImages"] = "Upload local images",
        ["UploadImagesTitle"] = "Upload local images",
        ["UploadProgress"] = "Uploading image {0} of {1}…",
        ["UploadDone"] = "{0} of {1} images uploaded. Their addresses in the document now point to the uploaded copies; Undo puts the local paths back.",
        ["UploadCancelled"] = "Cancelled. {0} of {1} images were uploaded, and their addresses in the document were changed.",
        ["UploadReused"] = "{0} of them had been uploaded before with these settings, so their earlier addresses were used.",
        ["UploadNotUploaded"] = "Not changed:",
        ["UploadNone"] = "This document has no local images.",
        ["UploadNoConfig"] = "No upload method is set. Choose one under Settings > Upload images.",
        ["UploadOpenSettings"] = "Open settings",
        ["UploadFileNotFound"] = "The file was not found.",
        ["UploadNoAddress"] = "The upload did not return an address.",
        ["UploadDocumentClosed"] = "The document was closed during the upload.",
        ["UploadApplyFailed"] = "The document could not be changed. The image is online at",
        ["UploadHedgeDocPrompt"] = "This document has {0} local images. They are files on this computer, so readers of the note will not see them. Upload them first?",
        ["UploadFirst"] = "Upload first",
        ["ShareAnyway"] = "Share anyway",
        ["S3Incomplete"] = "The S3 settings are incomplete: fill in Endpoint, Bucket, Access Key ID and Secret Access Key.",
        ["UploadCommandTimeout"] = "The upload command did not finish within 60 seconds.",
        ["UploadCommandFailed"] = "The upload command failed",
        ["ImageUpload"] = "Upload",
        ["UploadSection"] = "Upload images",
        ["UploadMethod"] = "Upload with",
        ["UploadMethodNone"] = "None",
        ["UploadMethodCommand"] = "A command",
        ["S3Endpoint"] = "Endpoint",
        ["S3Region"] = "Region",
        ["S3Bucket"] = "Bucket",
        ["S3AccessKey"] = "Access Key ID",
        ["S3SecretKey"] = "Secret Access Key",
        ["S3PathStyle"] = "Path-style addresses (MinIO and some providers)",
        ["S3KeyPrefix"] = "Folder in bucket",
        ["S3PublicUrl"] = "Public URL",
        ["UploadCommand"] = "Upload command",
        ["UploadCommandHint"] = "Run by /bin/sh with the image's path as $1; the last line it prints is the image's address.",
        ["UploadTest"] = "Test upload",
        ["UploadHistory"] = "Upload history",
        ["UploadHistoryDescription"] = "A picture already uploaded with the same settings is not uploaded again; its earlier address is used. Clear it after deleting uploaded files.",
        ["UploadHistoryCount"] = "{0} remembered",
        ["Clear"] = "Clear",
        ["VimMode"] = "Vim keys", ["VimModeDescription"] = "Vim in source mode (:w saves, :q closes the tab); j/k, gg/G, ]] and / to move around in reading mode. Not in the visual editor.",
        ["ShowBlankLines"] = "Show extra blank lines", ["ShowMarkdownMarks"] = "Always show Markdown marks",
        ["ProgressiveRendering"] = "Draw long documents progressively", ["ProgressiveRenderingDescription"] = "Show the first screen, then draw the rest while the editor is idle.",
        ["PredictHeights"] = "Predict long document layout (experimental)", ["PredictHeightsDescription"] = "Estimate the height of content not drawn yet to improve scroll and outline positions.",
        ["TextDirection"] = "Text direction", ["Dirauto"] = "Automatic", ["Dirltr"] = "Left to right", ["Dirrtl"] = "Right to left",
        ["FontFamily"] = "Font family", ["FontFamilyPlaceholder"] = "Empty = default font", ["CustomCss"] = "Custom CSS",
        ["FindSection"] = "Find", ["FindCaseSensitive"] = "Match case", ["FindWholeWord"] = "Whole word", ["FindRegex"] = "Regular expression",
        ["TestConnection"] = "Test connection", ["Test"] = "Test",
        ["InsertImage"] = "Insert image…", ["PrintPdf"] = "Print…", ["PrintOpened"] = "Opened in the browser — use its print dialog to save as PDF",
        ["NewFileHere"] = "New file here", ["NewFolderHere"] = "New folder here", ["Rename"] = "Rename", ["Delete"] = "Delete", ["CopyPath"] = "Copy path", ["RecoverTitle"] = "Restore unsaved changes", ["RecoverContent"] = "Typedown kept an unsaved backup of this document from before it closed. Restore it?", ["Restore"] = "Restore",
        ["RevealInFileManager"] = "Show in file manager", ["Refresh"] = "Refresh", ["DeleteConfirm"] = "Delete {0}? This cannot be undone.",
        ["ImageSection"] = "Images", ["ImageAction"] = "When inserting an image", ["ImageCopy"] = "Copy next to the document", ["ImageKeep"] = "Keep the original path",
        ["ImageCopyPath"] = "Image folder", ["ImageCopyPathHint"] = "supports ${filename} ${filedir} ${year} ${month} ${day}",
        ["PreferRelativeImagePaths"] = "Use relative paths", ["EncodeImageLinks"] = "Escape spaces and brackets in links",
        ["FileName"] = "File name", ["FolderName"] = "Folder",
        ["ShortcutSection"] = "Shortcuts", ["ShortcutHint"] = "Click a box and press the combination; Esc clears it, ↺ restores the default", ["ShortcutNone"] = "(none)", ["ShortcutReset"] = "Restore the default",
        ["CmdNewTab"] = "New tab", ["CmdOpen"] = "Open file", ["CmdOpenFolder"] = "Open folder", ["CmdSave"] = "Save", ["CmdSaveAs"] = "Save as",
        ["CmdExportHtml"] = "Export HTML", ["CmdPrint"] = "Print", ["CmdShareHedgeDoc"] = "Share to HedgeDoc", ["CmdSettings"] = "Settings",
        ["CmdCloseTab"] = "Close tab", ["CmdExit"] = "Exit", ["CmdFind"] = "Find", ["CmdFindNext"] = "Find next", ["CmdFindPrevious"] = "Find previous",
        ["CmdSearchInFolder"] = "Search in folder", ["CmdSelectAll"] = "Select all", ["CmdNextTab"] = "Next tab", ["CmdPreviousTab"] = "Previous tab",
        ["CmdSidePane"] = "Side pane", ["CmdReadingMode"] = "Reading mode", ["CmdSourceCode"] = "Source code mode", ["CmdInsertImage"] = "Insert image",
        ["SearchInFolder"] = "Search in folder",
        ["NewWindow"] = "New window", ["OpenInNewWindow"] = "Open in a new window", ["CmdNewWindow"] = "New window",
        // File > New from clipboard (MainPage.NewFromClipboardAsync).
        ["NewFromClipboard"] = "New from clipboard", ["CmdNewFromClipboard"] = "New from clipboard", ["NoClipboardText"] = "There is no text on the clipboard.",
        // The scratchpad (Views/ScratchpadWindow): View > Scratchpad, Edit > Put in scratchpad, Settings > General.
        ["Scratchpad"] = "Scratchpad", ["CmdScratchpad"] = "Scratchpad", ["ScratchpadPlaceholder"] = "Text to keep for a while", ["ScratchpadTopmost"] = "Keep on top",
        ["PutInScratchpad"] = "Put in scratchpad", ["CmdPutInScratchpad"] = "Put in scratchpad",
        ["ScratchpadEnabled"] = "Scratchpad", ["ScratchpadEnabledDescription"] = "A small window for text kept for a while, the same in every window and tab. View > Scratchpad or its shortcut shows and hides it.",
        // File > Quick open (MainPage.QuickOpen.cs).
        ["QuickOpen"] = "Quick open…", ["CmdQuickOpen"] = "Quick open", ["QuickOpenPlaceholder"] = "Type part of a file name", ["QuickOpenNone"] = "No file found",
        ["SettingsTitle"] = "Settings", ["General"] = "General", ["Language"] = "Language", ["LangSystem"] = "System", ["Appearance"] = "Appearance", ["Editor"] = "Editor",
        ["FontSize"] = "Font size", ["LineHeight"] = "Line height", ["EditorWidth"] = "Editor width", ["TabSize"] = "Tab size", ["ListIndentation"] = "List indentation",
        ["TableAlign"] = "Align table columns", ["LooseList"] = "Loose list items", ["ParagraphMarker"] = "Show paragraph markers", ["Spellcheck"] = "Spell check",
        ["AutoSave"] = "Auto save", ["RememberPosition"] = "Remember caret and scroll position", ["AlwaysShowTabBar"] = "Always show the tab bar",
        ["HedgeDoc"] = "HedgeDoc", ["Server"] = "Server", ["Email"] = "Email (optional)", ["Password"] = "Password", ["PublishReadOnly"] = "Also publish a read-only link",
        ["Shared"] = "Shared to HedgeDoc", ["ReadOnlyLink"] = "Read-only link", ["EditLink"] = "Editable link", ["CopyLink"] = "Copy link", ["OpenInBrowser"] = "Open in browser",
        ["NotConfigured"] = "Set the HedgeDoc server address in Settings first.", ["EditableWarning"] = "Anyone with this link can edit the note.", ["HedgeDocUnchanged"] = "The document hasn't changed since it was last shared, so here are the existing links.", ["HedgeDocChangedPrompt"] = "The document has changed since it was last shared. HedgeDoc can't update a note, so re-uploading creates a new link.", ["ReUpload"] = "Re-upload", ["UseOldLink"] = "Use old link",
        ["Exported"] = "Exported: {0}", ["AboutText"] = "Typedown (Uno Platform edition)\nCross-platform Markdown editor; editing engine from MarkText/Muya.",
        ["AboutEditor"] = "Editor engine", ["AboutWebEngine"] = "Web engine", ["AboutSystem"] = "System", ["AboutSession"] = "Desktop session",
        // A copy the clipboard never took (Services.ClipboardWrite: another program held it for the whole retry).
        ["ClipboardWriteFailed"] = "The copy was not made: another program is holding the clipboard",
        ["CopyInfo"] = "Copy details", ["Copied"] = "Copied", ["AboutIssue"] = "Please include these details in a bug report.", ["ReportIssue"] = "Report an issue on GitHub",
        ["Copy"] = "Copy", ["Cut"] = "Cut", ["Paste"] = "Paste", ["ThemeFolder"] = "Theme folder", ["ReloadThemes"] = "Reload themes",
        ["ThemeDocument"] = "How to write a theme", ["ThemeDesigner"] = "Theme designer…", ["PasswordSessionOnly"] = "No system credential store was found. The password is kept only until Typedown exits.",
        ["Duplicate"] = "Duplicate", ["DeleteParagraph"] = "Delete paragraph",
        ["InsertRowAbove"] = "Insert row above", ["InsertRowBelow"] = "Insert row below", ["DeleteRow"] = "Delete row",
        ["InsertColumnLeft"] = "Insert column left", ["InsertColumnRight"] = "Insert column right", ["DeleteColumn"] = "Delete column",
    };

    /// <summary>
    /// The language in use, one of the keys of <see cref="LocaleTables.All"/> or "en". English is built in
    /// above and is the fallback for anything a table does not carry, so a half-finished translation shows
    /// English rather than a key.
    /// </summary>
    public static string Language { get; private set; } = "en";

    private static Dictionary<string, string>? table;

    public static void Apply(string? setting)
    {
        var name = string.IsNullOrEmpty(setting) ? CultureInfo.CurrentUICulture.Name : setting!;
        Language = Match(name);
        table = LocaleTables.All.TryGetValue(Language, out var found) ? found : null;
    }

    /// <summary>Maps a culture name ("de-AT", "zh-TW", "pt-BR") onto one of the tables.</summary>
    private static string Match(string name)
    {
        if (LocaleTables.All.ContainsKey(name)) return name;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
                || name.Contains("TW", StringComparison.OrdinalIgnoreCase)
                || name.Contains("HK", StringComparison.OrdinalIgnoreCase)
                || name.Contains("MO", StringComparison.OrdinalIgnoreCase) ? "zh-Hant" : "zh-Hans";
        var prefix = name.Split('-')[0];
        return LocaleTables.All.ContainsKey(prefix) ? prefix : "en";
    }

    public static string Get(string key) =>
        table != null && table.TryGetValue(key, out var value) ? value : En.TryGetValue(key, out var fallback) ? fallback : key;

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);
}
