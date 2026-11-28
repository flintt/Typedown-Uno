using System.Text;
using Typedown.Uno.Services;

var failures = new List<string>();

void Check(bool condition, string name)
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} {name}");
    if (!condition) failures.Add(name);
}

var root = Path.Combine(Path.GetTempPath(), "typedown-uno-reliability-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
Environment.SetEnvironmentVariable("XDG_DATA_HOME", root);
if (OperatingSystem.IsLinux())
{
    var fakeSecretTool = Path.Combine(root, "secret-tool");
    var fakeSecretFile = Path.Combine(root, "fake-secret");
    await File.WriteAllTextAsync(fakeSecretTool, """
#!/bin/sh
case "$1" in
  store) cat > "$TYPEDOWN_FAKE_SECRET" ;;
  lookup) [ -f "$TYPEDOWN_FAKE_SECRET" ] || exit 1; cat "$TYPEDOWN_FAKE_SECRET" ;;
  clear) unlink "$TYPEDOWN_FAKE_SECRET" 2>/dev/null || true ;;
esac
""");
    File.SetUnixFileMode(fakeSecretTool, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    Environment.SetEnvironmentVariable("TYPEDOWN_FAKE_SECRET", fakeSecretFile);
    Environment.SetEnvironmentVariable("PATH", root + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH"));
}
try
{
    var atomicPath = Path.Combine(root, "atomic.txt");
    await SafeFile.WriteAllTextAtomicAsync(atomicPath, "old");
    await SafeFile.WriteAllTextAtomicAsync(atomicPath, "new");
    Check(File.ReadAllText(atomicPath) == "new", "atomic write replaces complete content");
    Check(!Directory.EnumerateFiles(root, ".atomic.txt.*.tmp").Any(), "successful atomic write removes temp file");

    var impossibleTarget = Path.Combine(root, "target-directory");
    Directory.CreateDirectory(impossibleTarget);
    var replaceFailed = false;
    try { await SafeFile.WriteAllTextAtomicAsync(impossibleTarget, "recoverable"); }
    catch (IOException) { replaceFailed = true; }
    catch (UnauthorizedAccessException) { replaceFailed = true; }
    var recovery = Directory.EnumerateFiles(root, ".target-directory.*.tmp").ToList();
    Check(replaceFailed, "failed replace reports an error");
    Check(Directory.Exists(impossibleTarget), "failed replace leaves destination intact");
    Check(recovery.Count == 1 && File.ReadAllText(recovery[0]) == "recoverable", "failed replace keeps a complete recovery copy");

    var utf8Path = Path.Combine(root, "utf8.md");
    await File.WriteAllTextAsync(utf8Path, "中文\r\ntext", new UTF8Encoding(false));
    var (utf8Text, utf8Format) = await TextFileFormat.ReadAsync(utf8Path);
    Check(!utf8Format.LossyDecode, "valid UTF-8 is lossless");
    Check(utf8Text == "中文\ntext", "line endings normalize in memory");
    Check(utf8Format.GetBytes(utf8Text).SequenceEqual(await File.ReadAllBytesAsync(utf8Path)), "UTF-8 bytes and line endings round-trip");

    var legacyPath = Path.Combine(root, "legacy.md");
    await File.WriteAllBytesAsync(legacyPath, new byte[] { 0xD6, 0xD0, 0xCE, 0xC4 }); // GBK: 中文
    var (_, legacyFormat) = await TextFileFormat.ReadAsync(legacyPath);
    Check(legacyFormat.LossyDecode, "non-UTF-8 bytes are marked lossy");

    // Folder search in files of a legacy encoding with no byte order mark, a few characters each (Typedown's audit of
    // 2026-11-24, F5): read as UTF-8 only, their ASCII words were found and their Chinese or Japanese not. Two
    // characters do not tell GBK from Big5 or Shift-JIS, so each reading that works is looked in.
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    foreach (var (encoding, phrase) in new[] { ("gb18030", "北京"), ("gbk", "北京"), ("big5", "東京"), ("shift_jis", "東京"), ("euc-kr", "서울"), ("utf-8", "東京") })
    {
        var bytes = Encoding.GetEncoding(encoding).GetBytes("keyword " + phrase + "\r\nsecond line");
        var found = FolderSearchText.FindLine(bytes, phrase);
        Check(found == "keyword " + phrase, $"folder search: {phrase} found in a {encoding} file ({found ?? "not found"})");
        // The ASCII words found in the editor's reading first, as the editor shows the file.
        Check(FolderSearchText.FindLine(bytes, "KEYWORD")?.StartsWith("keyword ") == true && FolderSearchText.FindLine(bytes, "second") == "second line",
            $"folder search: the ASCII words of a {encoding} file still found, line by line");
    }
    var gbkParagraph = Encoding.GetEncoding("gb18030").GetBytes("今天的会议记录：讨论了产品发布计划和市场推广方案，下周继续跟进。\n");
    Check(FolderSearchText.FindLine(gbkParagraph, "产品发布") != null, "folder search: a GBK paragraph found");
    Check(FolderSearchText.FindLine(gbkParagraph, "东京") == null && FolderSearchText.FindLine(gbkParagraph, "東京") == null,
        "folder search: no false match in a GBK paragraph from another reading");
    var utf8Bytes = Encoding.UTF8.GetBytes("中文 text");
    Check(FolderSearchText.Readings(utf8Bytes).Count() == 1, "folder search: a UTF-8 file read once, as UTF-8");
    var utf16Bytes = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("中文 in UTF-16")).ToArray();
    Check(FolderSearchText.FindLine(utf16Bytes, "中文") == "中文 in UTF-16" && FolderSearchText.Readings(utf16Bytes).Count() == 1,
        "folder search: a file with a byte order mark read by it, once");

    var writes = new List<string>();
    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var active = 0;
    var maxActive = 0;
    async Task SlowWriter(string _, string value)
    {
        var now = Interlocked.Increment(ref active);
        maxActive = Math.Max(maxActive, now);
        lock (writes) writes.Add(value);
        if (value == "one")
        {
            firstStarted.TrySetResult();
            await gate.Task;
        }
        Interlocked.Decrement(ref active);
    }

    var queue = new SerializedFileWriter(Path.Combine(root, "queue.json"), SlowWriter);
    queue.Queue("one");
    await firstStarted.Task;
    queue.Queue("two");
    queue.Queue("three");
    gate.SetResult();
    await queue.FlushAsync();
    Check(maxActive == 1, "snapshot writes never overlap");
    Check(writes.SequenceEqual(new[] { "one", "three" }), "bursts coalesce to the newest pending snapshot");

    var attempts = 0;
    var errorQueue = new SerializedFileWriter(Path.Combine(root, "error.json"), (_, _) =>
    {
        attempts++;
        return attempts == 1 ? Task.FromException(new IOException("injected")) : Task.CompletedTask;
    });
    errorQueue.Queue("bad");
    await errorQueue.FlushAsync();
    Check(errorQueue.LastWriteError is IOException, "write error is observable");
    errorQueue.Queue("good");
    await errorQueue.FlushAsync();
    Check(errorQueue.LastWriteError == null, "later successful write clears the error");

    if (OperatingSystem.IsLinux())
    {
        CredentialStore.Queue("credential test value");
        await CredentialStore.FlushAsync();
        Check(CredentialStore.LastWriteError == null && CredentialStore.Load() == "credential test value",
            "Linux credential adapter stores and retrieves through Secret Service tooling");
        CredentialStore.Queue("");
        await CredentialStore.FlushAsync();
        Check(CredentialStore.Load() == null, "Linux credential adapter clears a stored password");
    }

    var hostileCss = "body{} </script><script>window.pwned=1</script>";
    var designer = ThemeDesignerPage.EmbedCatalog(ThemeDesignerPage.EmptyCatalog,
        new ThemeDesignerCatalog { SelectedId = "unsafe", Themes = new[] { new ThemeDesignerEntry { Id = "unsafe", Css = hostileCss } } });
    Check(!designer.Contains("</script><script>window.pwned", StringComparison.Ordinal), "theme catalog cannot break out of its JSON script element");
    var badPlaceholderRejected = false;
    try { ThemeDesignerPage.EmbedCatalog("missing", new ThemeDesignerCatalog()); }
    catch (InvalidDataException) { badPlaceholderRejected = true; }
    Check(badPlaceholderRejected, "theme designer rejects a missing catalog placeholder");

    var firstDraft = Guid.NewGuid().ToString("N");
    var secondDraft = Guid.NewGuid().ToString("N");
    Check(await AutoBackup.BackupAsync(null, firstDraft, "first draft"), "first untitled backup succeeds");
    Check(await AutoBackup.BackupAsync(null, secondDraft, "second draft"), "second untitled backup succeeds");
    Check(AutoBackup.Read(null, firstDraft) == "first draft" && AutoBackup.Read(null, secondDraft) == "second draft",
        "untitled tabs keep independent crash backups");

    var namedDocument = Path.Combine(root, "named.md");
    await AutoBackup.BackupAsync(namedDocument, Guid.NewGuid().ToString("N"), "named backup");
    var oldNamedBackup = Path.Combine(CursorMemory.DataFolder, "Backup", $"{SafeFile.Hash(Path.GetFullPath(namedDocument)):x}_{Path.GetFileName(namedDocument)}");
    Check(File.Exists(oldNamedBackup), "named backup path remains compatible with v1.1.3");

    var legacyUntitled = Path.Combine(CursorMemory.DataFolder, "Backup", $"{SafeFile.Hash(""):x}_");
    await SafeFile.WriteAllTextAtomicAsync(legacyUntitled, "legacy draft");
    var upgradedDraft = Guid.NewGuid().ToString("N");
    Check(AutoBackup.Read(null, upgradedDraft) == "legacy draft" && !File.Exists(legacyUntitled),
        "v1.1.3 untitled backup is claimed during migration");

    SessionMemory.Save(new[]
    {
        new SessionMemory.DocumentEntry { FilePath = null, DocumentId = firstDraft },
        new SessionMemory.DocumentEntry { FilePath = null, DocumentId = secondDraft },
    }, 1, root);
    await SessionMemory.FlushAsync();
    var session = SessionMemory.Load();
    Check(session?.Documents.Count == 2 && session.Documents[1].DocumentId == secondDraft && session.ActiveIndex == 1,
        "session preserves multiple untitled document ids and the active tab");

    // The session read at start with a file on a place that does not answer (an offline network share): each file
    // looked for once, all together, for 1.5 s at most; the file gone dropped, the one not answering kept.
    var hereFile = Path.Combine(root, "here.md");
    await File.WriteAllTextAsync(hereFile, "x");
    var goneFile = Path.Combine(root, "gone.md");
    var offlineFile = "/mnt/offline-share/notes.md";
    var looked = 0;
    SessionMemory.FileExists = path =>
    {
        Interlocked.Increment(ref looked);
        if (path == offlineFile) { Thread.Sleep(10000); return false; }
        return File.Exists(path);
    };
    SessionMemory.Save(new[]
    {
        new SessionMemory.DocumentEntry { FilePath = goneFile },
        new SessionMemory.DocumentEntry { FilePath = offlineFile },
        new SessionMemory.DocumentEntry { FilePath = hereFile },
    }, 2, root);
    await SessionMemory.FlushAsync();
    var restoreClock = System.Diagnostics.Stopwatch.StartNew();
    var slowSession = SessionMemory.Load();
    restoreClock.Stop();
    SessionMemory.FileExists = File.Exists;
    Check(restoreClock.Elapsed < TimeSpan.FromSeconds(3), $"session: a place not answering does not hold the start (Load took {restoreClock.Elapsed.TotalSeconds:0.0} s)");
    Check(slowSession != null && slowSession.Documents.Select(d => d.FilePath).SequenceEqual(new[] { offlineFile, hereFile }),
        "session: the file gone dropped, the one not answering kept");
    Check(slowSession?.ActiveIndex == 1, "session: the active document followed");
    Check(looked == 3, $"session: each file looked for once ({looked})");

    // A file of the session gone with unsaved text (Typedown's A06): its backup taken over as an untitled document's,
    // the entry kept in its place with its id and no path - dropped with the file, the backup stayed on disk unread.
    // A file gone with no backup is dropped as before; a file there keeps its own backup.
    var goneEdited = Path.Combine(root, "gone-edited.md");
    var goneEditedId = Guid.NewGuid().ToString("N");
    var keptHere = Path.Combine(root, "kept-here.md");
    await File.WriteAllTextAsync(keptHere, "on disk");
    var keptHereId = Guid.NewGuid().ToString("N");
    await AutoBackup.BackupAsync(goneEdited, goneEditedId, "unsaved words");
    await AutoBackup.BackupAsync(keptHere, keptHereId, "edits to a file still there");
    SessionMemory.Save(new[]
    {
        new SessionMemory.DocumentEntry { FilePath = goneFile },
        new SessionMemory.DocumentEntry { FilePath = goneEdited, DocumentId = goneEditedId },
        new SessionMemory.DocumentEntry { FilePath = keptHere, DocumentId = keptHereId },
    }, 2, root);
    await SessionMemory.FlushAsync();
    var recovered = SessionMemory.Load();
    Check(recovered != null && recovered.Documents.Select(d => (d.FilePath, d.DocumentId)).SequenceEqual(new[] { ((string?)null, goneEditedId), (keptHere, keptHereId) }),
        "session: a file gone with unsaved text kept as an untitled document with its id; one gone with none dropped");
    Check(AutoBackup.Read(null, goneEditedId) == "unsaved words" && !AutoBackup.Exists(goneEdited, goneEditedId),
        "session: the gone file's backup moved to the untitled document, not copied");
    Check(AutoBackup.Read(keptHere, keptHereId) == "edits to a file still there", "session: a file still there keeps its own backup");
    Check(recovered?.ActiveIndex == 1, "session: the active document followed");
    Check(!AutoBackup.AdoptAsUntitled(goneEdited, goneEditedId), "session: nothing left to take over the second time");

    // A file put back to an older save of this window's (a sync folder writing the server's copy over the save): known
    // by the hashes of the last 20 writes per file, not the last one; the last write, or a text never written, is an
    // ordinary change.
    var putBackPath = Path.Combine(root, "synced.md");
    var writes20 = new RecentWrites();
    writes20.Note(putBackPath, 1);
    writes20.Note(putBackPath, 2);
    writes20.Note(putBackPath, 3);
    Check(writes20.Before(putBackPath, 1) != null && writes20.Before(putBackPath, 2) != null, "put back: a file back at an earlier write of this window's is known");
    Check(writes20.Before(putBackPath, 3) == null, "put back: the file holding the last write is not");
    Check(writes20.Before(putBackPath, 99) == null && writes20.Before(Path.Combine(root, "other.md"), 1) == null, "put back: a text never written, or another file's, is not");
    writes20.Note(putBackPath, 1);
    Check(writes20.Before(putBackPath, 1) == null && writes20.Before(putBackPath, 3) != null, "put back: a text written again is the last write again");
    for (ulong h = 100; h < 120; h++) writes20.Note(putBackPath, h);
    Check(writes20.Before(putBackPath, 2) == null && writes20.Before(putBackPath, 100) != null, "put back: only the last 20 writes are kept");

    // Save as with each of its waits held (Services.SaveAsRun): untitled A saved as while untitled B comes into the
    // same tab. Before the write nothing is written and B is given nothing; during it, A's file keeps A's text and B
    // is given nothing; nothing changing, A's text is written and A given the path; the lock always given back.
    async Task<(string? file, string? returned, string? docPath, int said, bool lockBack)> SaveAsWith(string stage)
    {
        var docId = "doc-A";
        var docText = "document A";
        string? docPath = null;
        var target = Path.Combine(root, $"save-as-{stage}.md");
        var id = docId; // taken as the command comes in, before any wait
        var saveLock = new SemaphoreSlim(1, 1);
        var picker = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var said = new List<string>();
        void BComes() { docId = "doc-B"; docText = "document B"; }
        if (stage == "lock") await saveLock.WaitAsync();
        var run = new SaveAsRun
        {
            Still = () => docId == id && docPath == null,
            Lock = saveLock,
            Pick = stage == "picker" ? () => picker.Task : () => Task.FromResult<string?>(target),
            Flush = async () =>
            {
                await Task.Yield();
                if (stage == "flush") BComes();
                return true;
            },
            Text = () => docText,
            Write = async (path, text) =>
            {
                await File.WriteAllTextAsync(path, text);
                if (stage == "write") BComes();
                return true;
            },
            Commit = (path, _) => docPath = path,
            Say = message => { lock (said) said.Add(message); },
        }.RunAsync();
        if (stage == "picker") { BComes(); picker.SetResult(target); }
        if (stage == "lock") { BComes(); saveLock.Release(); }
        var returned = await run;
        return (File.Exists(target) ? File.ReadAllText(target) : null, returned, docPath, said.Count, saveLock.CurrentCount == 1);
    }

    var plain = await SaveAsWith("none");
    Check(plain.file == "document A" && plain.returned != null && plain.docPath != null && plain.lockBack, "save as: nothing changing, A's text written and A given the path");
    foreach (var stage in new[] { "picker", "lock", "flush" })
    {
        var held = await SaveAsWith(stage);
        Check(held.file == null && held.returned == null && held.docPath == null && held.said == 1 && held.lockBack,
            $"save as: B coming during the {stage} - nothing written, B given nothing, the stop logged");
    }
    var during = await SaveAsWith("write");
    Check(during.file == "document A" && during.returned == null && during.docPath == null && during.lockBack, "save as: B coming during the write - A's file holds A's text, B given nothing");
    var cancelledWrite = false;
    var cancelled = await new SaveAsRun
    {
        Still = () => true,
        Pick = () => Task.FromResult<string?>(null),
        Flush = () => Task.FromResult(true),
        Text = () => "x",
        Write = (_, _) => { cancelledWrite = true; return Task.FromResult(true); },
        Commit = (path, _) => path,
    }.RunAsync();
    Check(cancelled == null && !cancelledWrite, "save as: a cancelled picker writes nothing");

    // Save as onto a file open in another tab or window (Typedown's audit 12): refused, nothing written, the document
    // given no path - two documents with one path wrote over each other and shared one crash backup. The document's
    // own file is not another's; a link to the file open is that file; on Linux a name differing in case is another.
    var heldFile = Path.Combine(root, "held.md");
    await File.WriteAllTextAsync(heldFile, "the other tab's text");
    var heldLink = Path.Combine(root, "held-link.md");
    File.CreateSymbolicLink(heldLink, heldFile);
    var openNow = new (string, string?)[] { ("doc-A", Path.Combine(root, "a.md")), ("doc-B", heldFile), ("doc-C", null) };
    Check(SaveAsRun.HeldByAnother(heldFile, "doc-A", openNow), "save as target: a file open in another tab is held by another");
    Check(!SaveAsRun.HeldByAnother(heldFile, "doc-B", openNow), "save as target: the document's own file is not");
    Check(SaveAsRun.HeldByAnother(heldLink, "doc-A", openNow), "save as target: a link to a file open elsewhere is that file");
    Check(!SaveAsRun.HeldByAnother(Path.Combine(root, "free.md"), "doc-A", openNow), "save as target: a file open nowhere, or an untitled document, is not");
    if (OperatingSystem.IsLinux())
        Check(!SaveAsRun.HeldByAnother(Path.Combine(root, "HELD.md"), "doc-A", openNow), "save as target: on Linux, a name differing in case is another file");
    async Task<(string? returned, bool wrote, bool committed, int refused, bool lockBack)> SaveAsOnto(int openAfterLook)
    {
        var looks = 0;
        var refused = 0;
        var wrote = false;
        var committed = false;
        var saveLock = new SemaphoreSlim(1, 1);
        var returned = await new SaveAsRun
        {
            Still = () => true,
            Lock = saveLock,
            Pick = () => Task.FromResult<string?>(heldFile),
            Flush = () => Task.FromResult(true),
            Text = () => "document A",
            Write = (_, _) => { wrote = true; return Task.FromResult(true); },
            Commit = (path, _) => { committed = true; return path; },
            OpenElsewhere = path => ++looks >= openAfterLook && SaveAsRun.HeldByAnother(path, "doc-A", openNow),
            Refuse = () => { refused++; return Task.CompletedTask; },
        }.RunAsync();
        return (returned, wrote, committed, refused, saveLock.CurrentCount == 1);
    }
    var ontoHeld = await SaveAsOnto(1);
    Check(ontoHeld.returned == null && !ontoHeld.wrote && !ontoHeld.committed && ontoHeld.refused == 1 && ontoHeld.lockBack,
        "save as target: open in another tab - refused once, nothing written, the document given no path");
    Check(File.ReadAllText(heldFile) == "the other tab's text", "save as target: the other tab's file keeps its text");
    var openedMeanwhile = await SaveAsOnto(2);
    Check(openedMeanwhile.returned == null && !openedMeanwhile.wrote && !openedMeanwhile.committed && openedMeanwhile.refused == 1 && openedMeanwhile.lockBack,
        "save as target: opened elsewhere while the save waited - asked again before the write, refused");

    // The theme designer through a loopback address (a Snap or Flatpak browser may not read ~/.local/share): the page
    // at the address given, nothing without the random token in the path, and the newest page under its name.
    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
    {
        var address = LocalPageServer.Serve("theme-designer.html", "<html>first 中文</html>");
        Check(address != null && address.StartsWith("http://127.0.0.1:"), "local page: served at a loopback address");
        if (address != null)
        {
            var page = await http.GetAsync(address);
            Check(page.IsSuccessStatusCode && await page.Content.ReadAsStringAsync() == "<html>first 中文</html>", "local page: the page is there, its text as given");
            var guessed = new Uri(address).GetLeftPart(UriPartial.Authority) + "/theme-designer.html";
            Check((int)(await http.GetAsync(guessed)).StatusCode == 404, "local page: without the token in the path, nothing");
            var again = LocalPageServer.Serve("theme-designer.html", "<html>second</html>");
            Check(again == address && await (await http.GetAsync(again!)).Content.ReadAsStringAsync() == "<html>second</html>", "local page: served again, the same address with the new page");
        }
    }
}
finally
{
    try { Directory.Delete(root, true); } catch { }
}

if (failures.Count > 0)
{
    Console.Error.WriteLine($"{failures.Count} reliability check(s) failed: {string.Join(", ", failures)}");
    return 1;
}

Console.WriteLine("All reliability checks passed.");
return 0;
