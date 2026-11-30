# 测试

Uno 版的编辑器页面、自动化接口和图片上传代码大多来自 Windows 原生版（`Tools/sync-*.sh` 同步过来），那部分的测试在 Windows 版仓库里，见那边的 `docs/testing.md`。这里测的是 Uno 宿主自己的部分：文件读写、窗口、键盘焦点、拖放、主题、设置，以及它和页面、自动化接口的衔接。

| 层 | 在哪里 | 测什么 | CI |
| --- | --- | --- | --- |
| 可靠性测试 | `Tests/Typedown.Uno.ReliabilityTests` | 原子写入与恢复副本、编码和换行往返、会话快照、Linux 凭据存储、备份路径兼容 | 每次构建 |
| 生成文件检查 | `Tools/Translations/generate.py --check`、`packaging/check-app-assets.sh` | 翻译表与生成的 `Locales/*.cs` 一致、应用图标等资源齐全 | 每次构建 |
| 编辑器文字检查 | `Tools/check-editor-strings.py` | 编辑器页面请求的界面文字宿主都提供了 | 否 |
| 桌面检查 | `Tools/*-check.sh` | 真实窗口里的按键、点击、拖放和截图：下面逐个列出 | 否，本地跑 |
| 自动化检查 | Windows 版仓库的 `Tools/AutomationE2E/linux` | 在真实桌面上用 `typedownctl`、MCP 和 Python 客户端读写；Linux 专有的文件名、链接、大文档；与 Windows 一致的等价场景 | 否 |

## 运行

```bash
dotnet run --project Tests/Typedown.Uno.ReliabilityTests/Typedown.Uno.ReliabilityTests.csproj -c Release
python3 Tools/Translations/generate.py --check
```

桌面检查先构建（`dotnet build Typedown.Uno.sln`，读文字的检查还要 `Typedown.Cli`），再直接运行脚本，例如 `bash Tools/drop-check.sh`。

- 每个脚本在 Xvfb 加 xfwm4 窗口管理器里启动程序，用一份临时的独立配置（通过 `XDG_*`，部分脚本也设置 `HOME`），不碰本机的 Typedown。需要 `Xvfb`、`xfwm4`、`xdotool`，部分脚本还要 `xwininfo`、ImageMagick 或带 GTK 3 的 python3，脚本开头写明。
- 一定要带窗口管理器：没有它，焦点、光标和窗口激活的问题看不出来。
- 默认运行 Debug 构建。要换程序位置或 Xvfb 显示号，多数脚本用第 1、2 个参数；`image-upload-check.sh` 用环境变量 `APP`、`DISPLAY_NUMBER`。
- 结果看输出里的 `PASS` / `FAIL` 行；检查多项的脚本最后还有一行 `OVERALL`。失败时附带程序日志的最后几行，有的还保留截图目录。

## 桌面检查

每个脚本开头的注释说明它防的是哪一个问题、怎样算通过。

<!-- BEGIN generated: checks -->
- `clipboard-held-check.sh`: A clipboard held by another program that never answers: Ctrl+V pastes nothing and shows no error - the editor goes on taking keys at once - and Ctrl+C then puts the document's text on the clipboard.
- `context-menu-check.sh`: The editor's context menu by the object right-clicked (Typedown's ContextMenuTarget items): a link's Open link, Copy link address, Edit link and Remove link; a picture's Open image location; a table's Copy table and its Table submenu - each menu taller than the one on plain text by its own rows, and the items doing what they say: Copy link address puts the address on the clipboard, Remove link keeps the link's text and Ctrl+Z puts it back, Open image location opens the picture's folder, Copy table copies the table's Markdown, Table > Insert row below adds a row under the cell's and Ctrl+Z takes it away.
- `details-blocks-check.sh`: With Settings > Editor > Foldable <details> blocks on (the default) a <details> block is drawn as one block that a click opens and closes, and with it off as an HTML block, the Markdown in it on its own; the switch redraws at once.
- `drop-check.sh`: Files dragged in from a file manager (a GTK drag source here, as Thunar or Nautilus are): two images dropped on the editor go in at the caret (copied next to the document, as Settings > Images says), a document dropped on the tab strip opens, and typing still reaches the editor afterwards (the drop layer over the editor takes no keys).
- `editor-refresh-check.sh`: A restored session shows both tabs but reads only the active file.
- `encoding-open-check.sh`: A file in a legacy East Asian encoding with no byte order mark (GBK, Shift-JIS) opens showing its text, and an edit saved is written back in that encoding: the file's bytes are its text and the edit's, in GBK or Shift-JIS, its line endings kept.
- `find-results-check.sh`: The find results list (Typedown's FindResultsOpen / FindResults / FindActivate): the find bar's search, its list opened by the bar's list button, shows one entry for every match in the side pane; a click on the third entry selects the third match in the document - Edit > Cut then takes out that word and no other - and Ctrl+Z puts it back.
- `focus-after-dialog-check.sh`: After the settings dialog is closed with Escape, the keyboard is the editor's again: a letter typed without a click reaches the document, and Ctrl+, opens the settings again.
- `folder-search-encoding-check.sh`: Folder search finds Chinese and Japanese in files of a legacy East Asian encoding with no byte order mark (GBK, Shift-JIS): their text is read as the editor reads it and in each such encoding that reads it; read as UTF-8 only, their ASCII words were found and their Chinese or Japanese never (Typedown's audit of 2026-11-24, F5).
- `hide-done-check.sh`: View > Hide done items: ticked tasks and list items struck through whole are folded away, each run of them one line ("4 hidden · Show"), in the visual editor and reading mode; a click on that line shows the run; the switch off shows them all again.
- `image-paste-check.sh`: A picture copied in Chromium ("Copy image": the picture as image/png and an <img> as text/html, no plain text) and pasted with Ctrl+V goes into the document: saved next to it, as Settings > Images says, and linked.
- `image-upload-check.sh`: File > Upload local images on Linux, with real keys: each local picture goes up once (a command of the person's own here; the S3 path is the Windows edition's code, tested there against a real bucket), every use of it changes to its address, a web image, a missing file and code stay; an undo and a second run take every address from the upload history without calling the command again.
- `large-document-check.sh`: Three large restored tabs: progressive drawing, tab switching, edits, saves, and external reload.
- `launch-files-check.sh`: Several files on the command line each open in a tab of their own, in their order, every one with its file's text: at a fresh start (Typedown.Uno a.md b.md ...), handed over to the app running (a second launch, SingleInstance) and handed over while it is still starting.
- `lossy-save-check.sh`: A save by hand of a file whose encoding could not be read exactly (bytes no encoding reads whole, shown as U+FFFD) asks first: "Save as UTF-8?".
- `new-from-clipboard-check.sh`: File > New from clipboard (Alt+Shift+N): a new untitled tab, shown, with the clipboard's text in it (its Markdown as written), in reading mode too; with no text on the clipboard a dialog says so and no tab is made.
- `open-elsewhere-check.sh`: A file open in one window, opened again from another (the Open dialog, another launch of the program), is not opened a second time: the window that has it comes to the front with the file's tab shown, and the other window is left as it was.
- `outline-drag-check.sh`: A heading dragged in the side pane's outline moves its section in the document (Typedown 7fdbe8e72, e8fe8b1e5): let go on a row's upper third, before that heading; on its middle, into it as its last sub-section, the levels lowered with it; Ctrl+Z puts the document back in one step.
- `put-back-check.sh`: A file this window saved, found on disk holding an earlier save's text (not the last), is asked about as put back: the text here stays, Enter or Escape keeps it and writes it to the file at once, "Use the older version" shows the disk text with the newer one a Ctrl+Z away.
- `quick-open-check.sh`: File > Quick open (Ctrl+P): a few letters of a name, in order, find a file of the side pane's folder ("tdl" finds notes/todo-list.md) or one opened lately outside it, and Enter opens it in a tab; Esc closes the box with nothing opened; the letters typed go to the box, not into the document.
- `reading-copy-check.sh`: Reading mode, with real keys and the page's own context menu: Ctrl+Z after an edit changes nothing (the history's undo replaced the text there), Ctrl+A selects the document, Copy puts the Markdown on the clipboard and Copy as plain text the text without it.
- `recovery-refresh-check.sh`: A dirty restored document writes a crash backup.
- `reload-unsaved-check.sh`: A file changed on disk while it has unsaved changes here: with Ask before reloading off and Reload even with unsaved changes on, the disk's version goes in with no question, the changes here kept as a copy in Backup/Kept and one Ctrl+Z back; with the switch off (the asking off too) it is asked about, the text here kept until answered.
- `reveal-change-check.sh`: reveal: "change" scrolls a change made off screen into view; "document" leaves the page where it was.
- `save-as-open-check.sh`: Save As onto a file open in another tab, or in another window of the program, is refused: the file keeps its text, the document saving stays untitled and unsaved, and a dialog says the file is open elsewhere (Typedown's audit 12).
- `scratchpad-check.sh`: The scratchpad (Settings > General, off by default): off, its key does nothing; on, Ctrl+Shift+J shows a window of its own over the others, what is typed in it is in scratchpad.json, Esc and its key close it and it comes back with its text; Ctrl+Alt+J puts the document's selection at its end; its pin lets it go from on top; after a restart it has its text, its place and its pin still.
- `session-backup-check.sh`: A file of the last session that is gone (moved, renamed or deleted elsewhere) with unsaved text - its crash backup - comes back at the next start as an untitled tab of that text, unsaved, in its place; it was dropped with the file, and the backup stayed on disk with no restore offering it (Typedown's A06).
- `settings-revision-check.sh`: settingsRevision moves with the exposed settings only.
- `settings-wrap-check.sh`: Settings: a switch's description wraps in its row and nothing is cut off at the dialog's right edge - the "Foldable <details> blocks" description (two lines) and the others on Settings > Editor, in the window as it opens and in a window narrower than the dialog was (720x600).
- `status-bar-check.sh`: The status bar's save state and zoom: "Saved · <time>" for a file as it opens (its time on disk), "Not saved · <time>" once it is edited, "Saved · <the new time>" after Ctrl+S; the zoom's percent 100%, 113% after Ctrl+= (the font size 18), back after Ctrl+- and Ctrl+0.
- `tab-menu-check.sh`: A tab's right-click menu: Copy path puts the tab's file's path on the clipboard, Show in file manager opens its folder, Close tabs to the right closes the tabs after it, Close others closes every other tab and shows it; an untitled tab's file items are off (its Copy path copies nothing).
- `theme-switch-check.sh`: The theme changed while the app runs must look the way it does after a restart.
- `window-placement-check.sh`: The main window comes back where it was: moved and sized, then closed with its close button, it starts again at that place and size; maximized and closed, it starts maximized, and un-maximized goes back to where it was before; ended without a close (SIGTERM) a second after a move, it has that place still; a place saved that is on no screen now (a monitor unplugged) brings it up on the screen; a second window (Ctrl+Shift+N) comes 8 px lower right of the first, not on top of it.
- `windows-check.sh`: Two windows and dialogs, as the reader meets them.
<!-- END generated: checks -->

## 保持本文与脚本一致

上面的列表由 `Tools/testing-index.py` 从脚本开头的注释生成，CI 的“Check generated assets”一步检查它：

```bash
python3 Tools/testing-index.py           # 文档落后于脚本时失败，并给出差异
python3 Tools/testing-index.py --write   # 更新文档
```

新加检查脚本时命名为 `Tools/<名称>-check.sh`，第一段注释写清它检查什么。
