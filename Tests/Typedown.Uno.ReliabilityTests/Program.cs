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

    // A file's encoding found from its bytes, and the file written back in it (Typedown 412395bf, its TextFileFormatTests):
    // every file with no byte order mark was read as UTF-8, a GBK, Big5, Shift-JIS or EUC-KR file came up as
    // replacement characters and a save by hand wrote those over its text. A paragraph or so of each, with Markdown in
    // it, read in a program running in English (code page 1252), so the language cannot be what found it.
    Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    foreach (var (encoding, label, text) in new[]
    {
        ("gb18030", "GB18030", "# 标题\n\n这是一段中文文本，用来测试编码识别是否正确。我们在这里写一些常见的汉字：天气、学习、工作、朋友、电脑、软件。\n\n- 列表项一\n- 列表项二\n\n```js\nconst 名字 = '值'\n```\n"),
        ("big5", "BIG5", "# 標題\n\n這是一段繁體中文文本，用來測試編碼識別是否正確。我們在這裡寫一些常見的漢字：天氣、學習、工作、朋友、電腦、軟體。\n\n- 清單項目一\n- 清單項目二\n"),
        ("shift_jis", "SHIFT_JIS", "# 見出し\n\nこれは文字コードの判定をテストするための日本語の文章です。ひらがな、カタカナ、漢字が混ざっています。東京、大阪、京都。\n\n- 項目一\n- 項目二\n"),
        ("euc-kr", "EUC-KR", "# 제목\n\n이것은 인코딩 감지를 테스트하기 위한 한국어 문장입니다. 서울, 부산, 대구. 컴퓨터와 소프트웨어.\n\n- 항목 하나\n- 항목 둘\n"),
        ("windows-1252", "WINDOWS-1252", "# Titre\n\nCeci est un texte français avec des accents : élève, à côté, garçon, Noël. Und ein deutscher Satz: Größe, Übung, schön, Mädchen.\n"),
    })
    {
        foreach (var lineEnding in new[] { "\n", "\r\n" })
        {
            var bytes = Encoding.GetEncoding(encoding).GetBytes(text.Replace("\n", lineEnding));
            var (read, format) = TextFileFormat.Read(bytes, ansiCodePage: 1252);
            Check(read == text && format.EncodingLabel == label && !format.LossyDecode && format.GetBytes(read).SequenceEqual(bytes),
                $"encoding: a {encoding} document ({(lineEnding == "\n" ? "LF" : "CRLF")}) read as written, {label}, saved byte for byte ({format.EncodingLabel})");
            // Edited and saved: the file stays in its encoding, the edit in it, the line endings its own.
            var edited = read + text.Split('\n')[0] + " 2\n";
            var expected = Encoding.GetEncoding(encoding).GetBytes(edited.Replace("\n", lineEnding));
            Check(format.GetBytes(edited).SequenceEqual(expected), $"encoding: a {encoding} document edited is saved in {encoding}, its line endings kept");
        }
        // As the editor opens a file from disk: the same.
        var onDisk = Path.Combine(root, "legacy-" + encoding + ".md");
        await File.WriteAllBytesAsync(onDisk, Encoding.GetEncoding(encoding).GetBytes(text));
        var (fromDisk, diskFormat) = await TextFileFormat.ReadAsync(onDisk);
        Check(fromDisk == text && !diskFormat.LossyDecode, $"encoding: a {encoding} file opened from disk shows its text ({diskFormat.EncodingLabel})");
    }
    foreach (var (encoding, label) in new (Encoding, string)[]
    {
        (new UTF8Encoding(false), "UTF-8"), (new UTF8Encoding(true), "UTF-8 BOM"),
        (new UnicodeEncoding(false, true), "UTF-16 LE"), (new UnicodeEncoding(true, true), "UTF-16 BE"),
    })
    {
        var text = "# 标题\n\n中文、日本語、한국어 and English.\n";
        var bytes = encoding.GetPreamble().Concat(encoding.GetBytes(text)).ToArray();
        var (read, format) = TextFileFormat.Read(bytes, ansiCodePage: 936);
        Check(read == text && format.EncodingLabel == label && !format.LossyDecode && format.GetBytes(read).SequenceEqual(bytes),
            $"encoding: {label} read as written and saved byte for byte, its mark kept or not ({format.EncodingLabel})");
    }
    foreach (var bigEndian in new[] { false, true })
    {
        var text = "# Notes\n\nSome text, 一些中文, and more text.\n";
        var bytes = new UnicodeEncoding(bigEndian, false).GetBytes(text);
        var (read, format) = TextFileFormat.Read(bytes, ansiCodePage: 936);
        Check(read == text && !format.HasByteOrderMark && format.GetBytes(read).SequenceEqual(bytes),
            $"encoding: UTF-16 {(bigEndian ? "BE" : "LE")} without its mark told by its zero bytes ({format.EncodingLabel})");
    }
    // A few Chinese characters: too short for the detector. The language's code page decides (936 in Chinese); in
    // another language, pairs of high bytes that all read as Chinese are GBK; a few Western accents are not.
    foreach (var text in new[] { "中文", "你好，世界", "# 笔记\n\n今天\n" })
        foreach (var codePage in new[] { 936, 1252 })
        {
            var (read, format) = TextFileFormat.Read(Encoding.GetEncoding("gb18030").GetBytes(text), ansiCodePage: codePage);
            Check(read == text && format.EncodingLabel == "GB18030" && !format.LossyDecode, $"encoding: \"{text.Replace("\n", " ")}\" in GBK, code page {codePage}, is GBK ({format.EncodingLabel})");
        }
    foreach (var text in new[] { "Größe", "élève à côté" })
    {
        var (read, format) = TextFileFormat.Read(Encoding.GetEncoding(1252).GetBytes(text), ansiCodePage: 1252);
        Check(read == text && format.EncodingLabel != "GB18030", $"encoding: \"{text}\" in Windows-1252 is not taken for Chinese ({format.EncodingLabel})");
    }
    foreach (var text in new[] { "", "# Title\n\nplain text\n" })
    {
        var (read, format) = TextFileFormat.Read(Encoding.ASCII.GetBytes(text), ansiCodePage: 936);
        Check(read == text && format.EncodingLabel == "UTF-8", $"encoding: {(text == "" ? "an empty file" : "plain ASCII")} is UTF-8");
    }
    // Bytes no encoding reads whole stay UTF-8 marked lossy, whatever the language: nothing saves over them unasked
    // (DocumentViewModel.WriteFileAsync refuses an automatic save of such a file).
    var undecodable = new byte[] { 0x23, 0x20, 0xFF, 0xFE, 0x80, 0x81, 0xC0, 0x0A, 0xF5, 0x90 };
    foreach (var codePage in new[] { 65001, 936, 932, 1252 })
    {
        var (_, format) = TextFileFormat.Read(undecodable, ansiCodePage: codePage);
        Check(format.EncodingLabel == "UTF-8" && format.LossyDecode, $"encoding: bytes no encoding reads whole, code page {codePage}, are UTF-8 marked lossy");
    }
    var legacyPath = Path.Combine(root, "legacy.md");
    await File.WriteAllBytesAsync(legacyPath, undecodable);
    var (_, legacyFormat) = await TextFileFormat.ReadAsync(legacyPath);
    Check(legacyFormat.LossyDecode, "encoding: an undecodable file opened from disk is marked lossy");
    // A save by hand over a file not read exactly asks first (Typedown's R07); one read exactly, a new file, or one
    // gone from disk does not.
    Check(legacyFormat.NeedsConsentToOverwrite(fileExists: true), "lossy save: a save over a file not read exactly asks first");
    Check(!legacyFormat.NeedsConsentToOverwrite(fileExists: false), "lossy save: a file gone from disk has no bytes to lose, nothing asked");
    var (_, exactFormat) = TextFileFormat.Read(Encoding.UTF8.GetBytes("# Notes\n"), ansiCodePage: 1252);
    Check(!exactFormat.NeedsConsentToOverwrite(fileExists: true), "lossy save: a file read exactly asks nothing");
    Check(!TextFileFormat.Default.NeedsConsentToOverwrite(fileExists: true), "lossy save: a new document asks nothing");
    var (_, gbkFormat) = TextFileFormat.Read(Encoding.GetEncoding("gb18030").GetBytes("# 会议记录\n\n今天的会议讨论了产品发布计划。"), ansiCodePage: 1252);
    Check(!gbkFormat.NeedsConsentToOverwrite(fileExists: true), "lossy save: a GBK file read as GBK asks nothing");
    // "Save as UTF-8": the text as shown, the replacement characters and all, as valid UTF-8 with no mark and the
    // file's line ending; nothing asked again after it.
    var crlfUndecodable = new byte[] { 0x23, 0x20, 0x41, 0x0D, 0x0A, 0x0D, 0x0A, 0x53, 0x6F, 0x6D, 0x65, 0x20, 0xFF, 0xFE, 0x80, 0x81, 0xC0, 0x20, 0xF5, 0x90 };
    var (shown, lossyCrlf) = TextFileFormat.Read(crlfUndecodable, ansiCodePage: 1252);
    var asUtf8 = lossyCrlf.AsUtf8();
    var written = asUtf8.GetBytes(shown + "Q");
    string? strictText = null;
    try { strictText = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(written); } catch (DecoderFallbackException) { }
    Check(lossyCrlf.LossyDecode && shown.Contains('�'), "lossy save: the undecodable bytes are shown as U+FFFD");
    Check(!asUtf8.NeedsConsentToOverwrite(fileExists: true) && asUtf8.EncodingLabel == "UTF-8" && asUtf8.LineEnding == "\r\n",
        "lossy save: saved as UTF-8 it is read exactly from now on, its CRLF kept");
    Check(strictText == shown.Replace("\n", "\r\n") + "Q" && written[0] != 0xEF, "lossy save: Save as UTF-8 writes the text as shown, valid UTF-8, no byte order mark");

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

    // Opening a file open in another window (Typedown's open flow, TryGetOpenedWindow): that window is the one shown,
    // nothing opens a second time. Asked from window A: B has it - B; A's own file is A's to switch to (not
    // elsewhere); a link to B's file is B's; a file open nowhere, or untitled documents, nowhere; asked from no
    // window (another launch, Open in new window), A's own file is A's; on Linux a name differing in case is another.
    var windowA = new object();
    var windowB = new object();
    var aFile = Path.Combine(root, "a.md");
    var windows = new (object, IEnumerable<string?>)[] { (windowA, new[] { aFile, null }), (windowB, new string?[] { null, heldFile }) };
    Check(OpenElsewhere.Holder(heldFile, windowA, windows) == windowB, "open elsewhere: a file open in window B, opened from A, is shown in B");
    Check(OpenElsewhere.Holder(heldFile, windowB, windows) == null, "open elsewhere: opened from B itself, it is not elsewhere (B switches to its tab)");
    Check(OpenElsewhere.Holder(aFile, windowA, windows) == null, "open elsewhere: A's own file opened from A is not elsewhere");
    Check(OpenElsewhere.Holder(heldLink, windowA, windows) == windowB, "open elsewhere: a link to B's file is B's file");
    Check(OpenElsewhere.Holder(Path.Combine(root, "free.md"), windowA, windows) == null, "open elsewhere: a file open nowhere opens here; untitled documents hold none");
    Check(OpenElsewhere.Holder(aFile, null, windows) == windowA && OpenElsewhere.Holder(heldFile, null, windows) == windowB,
        "open elsewhere: from another launch or a new window, the window that has it");
    if (OperatingSystem.IsLinux())
        Check(OpenElsewhere.Holder(Path.Combine(root, "HELD.md"), windowA, windows) == null, "open elsewhere: on Linux, a name differing in case is another file");

    // Quick open (Ctrl+P, Typedown's QuickOpenTests): the folder's files listed as the folder search walks it - nearer ones
    // first, no dot folder, node_modules or hidden file, only the editor's files - and found by a few letters of the name
    // in order, the best match first, a word of the path finding what is in that folder, files opened lately first.
    var quickRoot = Path.Combine(root, "quick-open");
    foreach (var relative in new[] { "b.md", "a.txt", "deep/c.md", "node_modules/x.md", ".git/y.md", "pic.png", ".hidden.md" })
    {
        var at = Path.Combine(quickRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(at)!);
        File.WriteAllText(at, "x");
    }
    bool Editable(string name) => name.EndsWith(".md") || name.EndsWith(".txt");
    var quickFiles = QuickOpen.Files(quickRoot, Editable, CancellationToken.None).Select(p => Path.GetRelativePath(quickRoot, p).Replace('\\', '/')).ToList();
    Check(string.Join(",", quickFiles) == "a.txt,b.md,deep/c.md", $"quick open: the folder's files nearer first, no dot folder, node_modules, hidden file or picture ({string.Join(",", quickFiles)})");
    Check(QuickOpen.Files(quickRoot, Editable, CancellationToken.None, max: 1).Count == 1, "quick open: a folder listed up to the most it is asked for");
    Check(QuickOpen.Files(Path.Combine(root, "no-such-folder"), Editable, CancellationToken.None).Count == 0 && QuickOpen.Files(null, Editable, CancellationToken.None).Count == 0,
        "quick open: no folder, or one not there, lists nothing");
    QuickOpenCandidate C(string relative, bool recent = false) => new(relative, Path.GetFileName(relative), relative, recent);
    var quickAll = new[] { C("notes/todo-later.md"), C("todo.md"), C("docs/tools.md"), C("today/plan.md"), C("archive/my todo.md") };
    Check(QuickOpen.Rank("todo", quickAll)[0].Relative == "todo.md", "quick open: the name that is the query first");
    Check(string.Join(",", QuickOpen.Rank("todo", quickAll).Take(3).Select(c => c.Relative)) == "todo.md,notes/todo-later.md,archive/my todo.md",
        "quick open: then a name starting with it, then one having it");
    Check(QuickOpen.Rank("tdo", quickAll).Any(c => c.Relative == "todo.md") && QuickOpen.Rank("tdo", quickAll).All(c => c.Relative != "docs/tools.md"),
        "quick open: letters in order, not together, find a name (tdo: todo.md, not tools.md)");
    var byFolder = QuickOpen.Rank("today plan", quickAll);
    Check(byFolder.Count == 1 && byFolder[0].Relative == "today/plan.md", "quick open: a word of the path finds what is in that folder");
    Check(QuickOpen.Rank("zzz", quickAll).Count == 0, "quick open: nothing found, an empty list");
    Check(QuickOpen.Rank("TODO", quickAll)[0].Relative == "todo.md", "quick open: letters found whatever their case");
    var quickRecent = new[] { C("a/readme.md"), C("b/readme.md", recent: true), C("c.md") };
    Check(QuickOpen.Rank("", quickRecent)[0].Relative == "b/readme.md" && QuickOpen.Rank("readme", quickRecent)[0].Relative == "b/readme.md",
        "quick open: a file opened lately first with no query, and ahead of an equal match");
    Check(QuickOpen.Rank("", Enumerable.Range(0, 80).Select(i => C($"f{i}.md"))).Count == 50, "quick open: at most 50 rows");
    var inRoot = QuickOpen.Candidate(Path.Combine(quickRoot, "deep", "c.md"), quickRoot, recent: false);
    var outside = QuickOpen.Candidate(Path.Combine(root, "elsewhere.md"), quickRoot, recent: true);
    Check(inRoot.Name == "c.md" && inRoot.Relative == Path.Combine("deep", "c.md") && outside.Relative == Path.Combine(root, "elsewhere.md") && outside.Recent,
        "quick open: a row says where the file is in the folder, or its whole path when it is elsewhere");

    // The editor's zoom (View > Zoom, the status bar's buttons): a tenth of the font size a step, at least one, within 8
    // to 48, the percent of 16; and the status bar's last saved time, as the home page writes it (Typedown's RecentTimeTests).
    Check(EditorZoom.In(16) == 18 && EditorZoom.Out(16) == 15 && EditorZoom.Percent(18) == 113 && EditorZoom.Percent(16) == 100,
        $"zoom: 16 in is 18 (113%), out 15 ({EditorZoom.In(16)}, {EditorZoom.Out(16)}, {EditorZoom.Percent(18)}%)");
    Check(EditorZoom.In(8) == 9 && EditorZoom.Out(9) == 8 && EditorZoom.Out(8) == 8 && EditorZoom.In(48) == 48 && EditorZoom.In(46) == 48,
        "zoom: a step of one at least, never past 8 or 48");
    var zoomed = 16;
    for (var i = 0; i < 5; i++) zoomed = EditorZoom.In(zoomed);
    for (var i = 0; i < 5; i++) zoomed = EditorZoom.Out(zoomed);
    Check(Math.Abs(zoomed - 16) <= 1, $"zoom: five steps in and five out come back near where they began ({zoomed})");
    string Plain(string text) => text.Replace(' ', ' ').Replace(' ', ' ');
    var savedNow = new DateTime(2026, 10, 24, 10, 0, 0);
    var en = System.Globalization.CultureInfo.GetCultureInfo("en-US");
    Check(Plain(RecentTime.Format(new DateTime(2026, 10, 24, 9, 30, 0), savedNow, en)) == "9:30 AM", "last saved: today, the time");
    Check(Plain(RecentTime.Format(new DateTime(2026, 10, 20, 15, 5, 0), savedNow, en)) == "Tue 3:05 PM", "last saved: within the week, the weekday and the whole time");
    var zhTime = RecentTime.Format(new DateTime(2026, 10, 20, 15, 5, 0), savedNow, System.Globalization.CultureInfo.GetCultureInfo("zh-Hans"));
    Check(zhTime.StartsWith("周二 ") && zhTime.Contains("15:05"), $"last saved: in Chinese the weekday and the time, not the first letter of PM ({zhTime})");
    Check(RecentTime.Format(new DateTime(2026, 10, 1, 9, 30, 0), savedNow, en) == "10/1/2026"
        && RecentTime.Format(new DateTime(2026, 10, 1, 9, 30, 0), savedNow, System.Globalization.CultureInfo.GetCultureInfo("de")) == "01.10.2026",
        "last saved: before the week, the date in the language's form");

    // A file changed on disk reloaded over unsaved changes (Settings > General, with the asking off): the changes kept as a
    // copy in Backup/Kept, named by the file, the moment and whose version, a second one beside it, never over it.
    Check(AutoBackup.KeptCopyName("/x/notes.md", new DateTime(2026, 11, 28, 14, 32, 5), "unsaved") == "notes 2026-11-28 143205 unsaved.md"
        && AutoBackup.KeptCopyName(null, new DateTime(2026, 11, 28, 14, 32, 5), "unsaved") == "untitled 2026-11-28 143205 unsaved.md",
        "kept copy: named by the file, the moment and whose version (untitled for none)");
    var keptFile = Path.Combine(root, "kept-source.md");
    var keptOne = await AutoBackup.KeepCopyAsync(keptFile, "mine 中文", "unsaved");
    var keptTwo = await AutoBackup.KeepCopyAsync(keptFile, "mine again", "unsaved");
    Check(keptOne != null && keptTwo != null && keptOne != keptTwo && Path.GetDirectoryName(keptOne) == AutoBackup.KeptFolder
        && File.ReadAllText(keptOne) == "mine 中文" && File.ReadAllText(keptTwo) == "mine again",
        "kept copy: written in Backup/Kept as it was, a second one beside the first");
    Check(AutoBackup.KeptFolder.StartsWith(root), "kept copy: in the app's data folder");

    // The scratchpad's text (ScratchpadStore): kept across a restart in scratchpad.json, written half a second after the last
    // change or at once when flushed, atomically; its lines with \n whatever the box gave; Put in at the end after a blank
    // line; a file that cannot be read kept aside as .bad, not lost.
    var padFile = Path.Combine(root, "pad", "scratchpad.json");
    var pad = new ScratchpadStore(padFile);
    Check(pad.Text == "" && !File.Exists(padFile), "scratchpad: empty with no file, nothing written by reading it");
    object? changedBy = "none";
    pad.Changed += source => changedBy = source;
    var box = new object();
    pad.SetText("first note\r\rsecond 中文\r\n", box);
    Check(pad.Text == "first note\n\nsecond 中文\n" && ReferenceEquals(changedBy, box), "scratchpad: a text box's \\r line ends kept as \\n; Changed says who changed it");
    Check(!File.Exists(padFile), "scratchpad: not written at once (half a second after the last change)");
    await Task.Delay(ScratchpadStore.SaveDelay + TimeSpan.FromMilliseconds(700));
    Check(File.Exists(padFile) && new ScratchpadStore(padFile).Text == "first note\n\nsecond 中文\n", "scratchpad: written by itself after the delay, and read back as it was (a restart)");
    Check(File.ReadAllText(padFile).Contains("second 中文"), "scratchpad: the file has the text as it reads");
    Check(pad.Append("put in\r\nlater") && pad.Text == "first note\n\nsecond 中文\n\nput in\nlater" && changedBy == null,
        "scratchpad: Put in at the end after one blank line, the end's line breaks taken in; Changed by no box");
    Check(!pad.Append("  \n ") && pad.Text.EndsWith("later"), "scratchpad: nothing to put in, nothing added");
    await pad.FlushAsync();
    Check(new ScratchpadStore(padFile).Text.EndsWith("put in\nlater"), "scratchpad: flushed, on disk at once");
    Check(!Directory.EnumerateFiles(Path.GetDirectoryName(padFile)!, "*.tmp").Any(), "scratchpad: no temporary file left by its atomic writes");
    var empty = new ScratchpadStore(Path.Combine(root, "pad", "other.json"));
    Check(empty.Append("only this") && empty.Text == "only this", "scratchpad: Put in on an empty scratchpad, no blank line before");
    var badFile = Path.Combine(root, "pad", "bad.json");
    File.WriteAllText(badFile, "{ not json");
    var bad = new ScratchpadStore(badFile);
    Check(bad.Text == "" && File.ReadAllText(badFile + ".bad") == "{ not json", "scratchpad: a file that cannot be read is kept as .bad");
    bad.SetText("new");
    await bad.FlushAsync();
    Check(new ScratchpadStore(badFile).Text == "new" && File.ReadAllText(badFile + ".bad") == "{ not json", "scratchpad: the next change written, the .bad copy kept");

    // Where the main window was (WindowPlacement, Typedown's StartupPlacement): read back from the settings as written,
    // nothing taken from what is not a placement; brought onto a screen when it is on none now; set off for a window
    // opened beside another.
    var placed = new WindowPlacement(140, 90, 1000, 640, true);
    var placedJson = System.Text.Json.JsonSerializer.Serialize(new { WindowBounds = placed.ToSettings(), WindowMaximized = placed.Maximized });
    using (var placedDoc = System.Text.Json.JsonDocument.Parse(placedJson))
    {
        var bounds = placedDoc.RootElement.GetProperty("WindowBounds").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        Check(WindowPlacement.FromSettings(bounds, placedDoc.RootElement.GetProperty("WindowMaximized").GetBoolean()) == placed,
            $"window placement: read back from the settings as written, maximized and its normal bounds ({placedJson})");
    }
    Check(WindowPlacement.FromSettings(null, false) == null && WindowPlacement.FromSettings(new[] { 1, 2, 3 }, false) == null
        && WindowPlacement.FromSettings(new[] { 1, 2, 0, 500 }, false) == null && WindowPlacement.FromSettings(new[] { 1, 2, 800, -5 }, false) == null
        && WindowPlacement.FromSettings(new[] { 1 << 24, 0, 800, 600 }, false) == null,
        "window placement: none saved, too few numbers, no size or far past any screen is no placement");
    var oneScreen = new[] { new ScreenRect(0, 0, 1920, 1050) };
    var onScreen = new WindowPlacement(300, 200, 1130, 700, false);
    Check(onScreen.FitTo(oneScreen) == onScreen, "window placement: on the screen, left as it was");
    var halfOff = new WindowPlacement(1500, 600, 1130, 700, false);
    Check(halfOff.FitTo(oneScreen) == halfOff, "window placement: partly off the screen but its title bar on it, left where it was put");
    var gone = new WindowPlacement(2200, 300, 1130, 700, false).FitTo(oneScreen);
    Check(gone == new WindowPlacement(1920 - 1130, 300, 1130, 700, false), $"window placement: on a screen unplugged (right of this one), brought to its edge ({gone})");
    var above = new WindowPlacement(400, -500, 1130, 700, true).FitTo(oneScreen);
    Check(above == new WindowPlacement(400, 0, 1130, 700, true), $"window placement: its title bar above the screen, brought down onto it, maximized still ({above})");
    var big = new WindowPlacement(-3000, -2000, 2560, 1400, false).FitTo(new[] { new ScreenRect(0, 0, 1366, 738) });
    Check(big == new WindowPlacement(0, 0, 1366, 738, false), $"window placement: larger than the smaller screen now, off it: made the screen's size, put on it ({big})");
    var tiny = new WindowPlacement(10, 10, 20, 5, false).FitTo(oneScreen);
    Check(tiny == new WindowPlacement(10, 10, WindowPlacement.MinWidth, WindowPlacement.MinHeight, false), $"window placement: a size too small for use made {WindowPlacement.MinWidth} x {WindowPlacement.MinHeight} ({tiny})");
    Check(new WindowPlacement(10, 10, 20, 5, false).FitTo(Array.Empty<ScreenRect>()) == new WindowPlacement(10, 10, WindowPlacement.MinWidth, WindowPlacement.MinHeight, false),
        "window placement: no screens known, only the size made sane");
    var twoScreens = new[] { new ScreenRect(1920, 0, 1280, 1024), new ScreenRect(0, 0, 1920, 1080) };
    var onSecond = new WindowPlacement(200, 100, 1000, 700, false);
    Check(onSecond.FitTo(twoScreens) == onSecond, "window placement: on the second of two screens, left there");
    var nowhere = new WindowPlacement(5000, 3000, 1000, 700, false).FitTo(twoScreens);
    Check(nowhere == new WindowPlacement(1920 + 1280 - 1000, 1024 - 700, 1000, 700, false), $"window placement: on no screen, put within the first (the primary) as near as it fits ({nowhere})");
    var mostly = new WindowPlacement(100, 1070, 1000, 700, false).FitTo(twoScreens);
    Check(mostly == new WindowPlacement(100, 1080 - 700, 1000, 700, false), $"window placement: its title bar off the screens, onto the screen most of it is on ({mostly})");
    var framed = new WindowPlacement(3000, 2000, 900, 600, false).FitTo(new[] { new ScreenRect(0, 0, 1400, 900) }, 8, 32);
    Check(framed == new WindowPlacement(1400 - 900 - 8, 900 - 600 - 32, 900, 600, false), $"window placement: brought onto the screen with its frame on it too, borders and title bar ({framed})");
    var framedBig = new WindowPlacement(-3000, 0, 2560, 1400, false).FitTo(new[] { new ScreenRect(0, 0, 1366, 738) }, 8, 32);
    Check(framedBig == new WindowPlacement(0, 0, 1366 - 8, 738 - 32, false), $"window placement: made the screen's size less its frame ({framedBig})");
    var beside = onScreen.Offset(WindowPlacement.NewWindowStep);
    Check(beside == new WindowPlacement(308, 208, 1130, 700, false), $"window placement: a window opened beside another, 8 px lower right of it ({beside})");
    var cascaded = new WindowPlacement(1920 - 1130, 1050 - 40, 1130, 700, false).Offset(WindowPlacement.NewWindowStep * 3).FitTo(oneScreen);
    Check(cascaded.Y + 30 <= 1050 && cascaded.X + 1130 <= 1920, $"window placement: set off past the screen's bottom, brought back onto it ({cascaded})");

    // Another launch's files handed over (SingleInstance): a list longer than one read of the socket comes whole, every
    // file in its order, the last one not cut short - one Receive took what had come so far and dropped the rest.
    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
    {
        var runtime = Path.Combine(root, "run");
        Directory.CreateDirectory(runtime);
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", runtime);
        var handed = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
        SingleInstance.FilesRequested += files => handed.TrySetResult(files);
        Check(!SingleInstance.HandOff(new[] { "/nobody/listens.md" }), "hand-off: with no instance running, this launch serves");
        SingleInstance.Listen();
        var many = Enumerable.Range(0, 3000).Select(i => $"/home/someone/Documents/a folder with a long name {i:D4}/笔记 {i:D4}.md").ToList();
        var sent = SingleInstance.HandOff(many);
        var arrived = await Task.WhenAny(handed.Task, Task.Delay(10000)) == handed.Task ? handed.Task.Result : null;
        Check(sent && arrived != null && arrived.SequenceEqual(many),
            $"hand-off: {many.Count} files ({Encoding.UTF8.GetByteCount(string.Join("\n", many)) / 1024} KB) arrive whole and in order (got {arrived?.Count ?? 0}, the last '{arrived?.LastOrDefault()}')");
    }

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
