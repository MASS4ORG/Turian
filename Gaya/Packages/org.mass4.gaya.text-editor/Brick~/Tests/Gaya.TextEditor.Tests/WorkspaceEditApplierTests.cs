namespace Gaya.TextEditor.Tests;

/// <summary>Workspace edits: all or nothing across open documents and closed files, versions, ranges, line breaks,
/// encodings and file creation.</summary>
public sealed class WorkspaceEditApplierTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly WorkspaceEditApplier applier;

    public WorkspaceEditApplierTests() => applier = new WorkspaceEditApplier(registry);

    public void Dispose() => folder.Dispose();

    static RangeEdit Replace(int line, int start, int end, string text) => new(line, start, line, end, text);

    FileEditsChange Edits(string name, int? version, params RangeEdit[] edits) =>
        new(folder.PathOf(name), version, edits);

    async Task<WorkspaceEditResult> ApplyAsync(params WorkspaceChange[] changes)
    {
        var task = applier.ApplyAsync(new WorkspaceEditRequest(changes, "Rename"));
        Assert.False(task.IsCompleted);
        applier.Update();
        return await task;
    }

    byte[] Bytes(string name) => File.ReadAllBytes(folder.PathOf(name));

    /// <summary>An open document changes as one undo step with the edit's label, and undo restores it.</summary>
    [Fact]
    public async Task AnOpenDocumentChangesAsOneLabelledUndoStep()
    {
        folder.Write("a.txt", "one two\nthree");
        var document = folder.Open("a.txt", registry: registry);

        var result = await ApplyAsync(Edits("a.txt", document.State.Document.Version,
            Replace(0, 0, 3, "1"), Replace(1, 0, 5, "3"), Replace(0, 4, 7, "2")));

        Assert.True(result.Applied);
        Assert.Equal(1, result.FilesChanged);
        Assert.Equal("1 2\n3", document.State.Text);
        Assert.Equal(1, folder.History.Steps);
        Assert.Equal("Rename", folder.History.UndoLabel);
        folder.History.Undo();
        Assert.Equal("one two\nthree", document.State.Text);
    }

    /// <summary>An open document's unsaved text is what the edit is applied to, and the file on disk stays.</summary>
    [Fact]
    public async Task AnOpenDocumentIsEditedInMemoryNotOnDisk()
    {
        folder.Write("a.txt", "saved");
        var document = folder.Open("a.txt", registry: registry);
        TestFolder.TypeAtEnd(document, " text");

        var result = await ApplyAsync(Edits("a.txt", null, Replace(0, 0, 5, "SAVED")));

        Assert.True(result.Applied);
        Assert.Equal("SAVED text", document.State.Text);
        Assert.Equal("saved", File.ReadAllText(folder.PathOf("a.txt")));
        Assert.True(document.IsDirty);
    }

    /// <summary>A closed file is read, edited and replaced with its byte order mark and line breaks kept, and no
    /// temporary file stays behind.</summary>
    [Fact]
    public async Task AClosedFileIsWrittenBackWithItsBomAndLineBreaks()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        folder.Write("b.txt", [.. bom, .. "a\r\nb\r\n"u8.ToArray()]);

        var result = await ApplyAsync(Edits("b.txt", null, Replace(1, 0, 1, "B\nC")));

        Assert.True(result.Applied);
        Assert.Equal([.. bom, .. "a\r\nB\r\nC\r\n"u8.ToArray()], Bytes("b.txt"));
        Assert.Equal(["b.txt"], Directory.GetFiles(folder.Root).Select(Path.GetFileName));
    }

    /// <summary>A file with LF breaks and no mark keeps them, and a character past the end of a line means its
    /// end.</summary>
    [Fact]
    public async Task LineBreaksStayAndACharacterPastTheLineMeansItsEnd()
    {
        folder.Write("b.txt", "ab\ncd");

        var result = await ApplyAsync(Edits("b.txt", null, new RangeEdit(0, 1, 0, 99, "X\nY")));

        Assert.True(result.Applied);
        Assert.Equal("aX\nY\ncd", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>A UTF-16 file is written back as UTF-16 with its mark.</summary>
    [Fact]
    public async Task AUtf16FileKeepsItsEncoding()
    {
        var utf16 = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        folder.Write("b.txt", [.. utf16.Preamble.ToArray(), .. utf16.GetBytes("héllo")]);

        var result = await ApplyAsync(Edits("b.txt", null, Replace(0, 1, 2, "e")));

        Assert.True(result.Applied);
        Assert.Equal([.. utf16.Preamble.ToArray(), .. utf16.GetBytes("hello")], Bytes("b.txt"));
    }

    /// <summary>Ranges count UTF-16 units, so a surrogate pair is two characters.</summary>
    [Fact]
    public async Task RangesCountUtf16Units()
    {
        folder.Write("b.txt", "a😀b");

        var result = await ApplyAsync(Edits("b.txt", null, Replace(0, 3, 4, "c")));

        Assert.True(result.Applied);
        Assert.Equal("a😀c", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>An open and a closed file change together, and undo reverts only the open one.</summary>
    [Fact]
    public async Task OpenAndClosedFilesChangeTogether()
    {
        folder.Write("a.txt", "x x");
        folder.Write("b.txt", "x\ny");
        var document = folder.Open("a.txt", registry: registry);

        var result = await ApplyAsync(
            Edits("a.txt", document.State.Document.Version, Replace(0, 0, 1, "z"), Replace(0, 2, 3, "z")),
            Edits("b.txt", null, Replace(0, 0, 1, "z")));

        Assert.Equal((true, 2), (result.Applied, result.FilesChanged));
        Assert.Equal("z z", document.State.Text);
        Assert.Equal("z\ny", File.ReadAllText(folder.PathOf("b.txt")));
        folder.History.Undo();
        Assert.Equal("x x", document.State.Text);
        Assert.Equal("z\ny", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>The result names the files written while no document had them open, and whether each was created; open
    /// documents and a refused edit name none.</summary>
    [Fact]
    public async Task TheResultNamesTheClosedFilesThatWereWritten()
    {
        folder.Write("a.txt", "x");
        folder.Write("b.txt", "x");
        var document = folder.Open("a.txt", registry: registry);

        var result = await ApplyAsync(
            Edits("a.txt", null, Replace(0, 0, 1, "z")),
            Edits("b.txt", null, Replace(0, 0, 1, "z")),
            new CreateFileChange(folder.PathOf("c.txt")),
            Edits("c.txt", null, Replace(0, 0, 0, "new")));

        Assert.Equal([new WrittenFile(folder.PathOf("b.txt"), false), new WrittenFile(folder.PathOf("c.txt"), true)],
            result.WrittenFiles);
        var refused = await ApplyAsync(
            Edits("b.txt", null, Replace(0, 0, 1, "y")), Edits("a.txt", document.State.Document.Version + 5));
        Assert.False(refused.Applied);
        Assert.Null(refused.WrittenFiles);
    }

    /// <summary>A version that is not the open document's changes nothing anywhere.</summary>
    [Fact]
    public async Task AVersionMismatchChangesNothing()
    {
        folder.Write("a.txt", "one");
        folder.Write("b.txt", "two");
        var document = folder.Open("a.txt", registry: registry);

        var result = await ApplyAsync(
            Edits("b.txt", null, Replace(0, 0, 3, "2")),
            Edits("a.txt", document.State.Document.Version + 1, Replace(0, 0, 3, "1")));

        Assert.False(result.Applied);
        Assert.Equal(1, result.FailedChange);
        Assert.Contains("changed after the edit was computed", result.FailureReason);
        Assert.Equal("one", document.State.Text);
        Assert.Equal(0, folder.History.Steps);
        Assert.Equal("two", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>An edit that lies outside the text, ends before it starts, or overlaps another refuses the whole
    /// edit, including the files that were valid.</summary>
    [Theory]
    [InlineData(9, 0, 9, 1, "outside")]
    [InlineData(0, -1, 0, 1, "outside")]
    [InlineData(0, 2, 0, 1, "before its start")]
    public async Task ARangeThatDoesNotFitRefusesTheWholeEdit(
        int line, int start, int endLine, int end, string reason)
    {
        folder.Write("a.txt", "one");
        folder.Write("b.txt", "two");
        var document = folder.Open("a.txt", registry: registry);

        var result = await ApplyAsync(
            Edits("a.txt", null, Replace(0, 0, 3, "1")),
            Edits("b.txt", null, new RangeEdit(line, start, endLine, end, "x")));

        Assert.False(result.Applied);
        Assert.Contains(reason, result.FailureReason);
        Assert.Equal("one", document.State.Text);
        Assert.Equal("two", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>Overlapping edits refuse the edit, but insertions at one place are kept in order.</summary>
    [Fact]
    public async Task OverlappingEditsAreRefusedAndInsertionsKeepTheirOrder()
    {
        folder.Write("b.txt", "abc");

        var overlap = await ApplyAsync(Edits("b.txt", null, Replace(0, 0, 2, "x"), Replace(0, 1, 3, "y")));
        var inserts = await ApplyAsync(Edits("b.txt", null, Replace(0, 1, 1, "1"), Replace(0, 1, 1, "2")));

        Assert.Contains("overlap", overlap.FailureReason);
        Assert.True(inserts.Applied);
        Assert.Equal("a12bc", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>A file named twice, a read-only document, a missing file and a file that is not UTF-8 refuse the
    /// edit.</summary>
    [Fact]
    public async Task FilesThatCannotBeEditedRefuseTheEdit()
    {
        folder.Write("a.txt", "one");
        folder.Write("latin.txt", [0xE9, 0x61]);
        _ = folder.Open("a.txt", readOnly: true, registry: registry);

        folder.Write("c.txt", "x");
        var twice = await ApplyAsync(Edits("c.txt", null), Edits("c.txt", null));
        var readOnly = await ApplyAsync(Edits("a.txt", null, Replace(0, 0, 1, "x")));
        var missing = await ApplyAsync(Edits("none.txt", null, Replace(0, 0, 0, "x")));
        var latin = await ApplyAsync(Edits("latin.txt", null, Replace(0, 0, 1, "x")));

        Assert.Contains("more than once", twice.FailureReason);
        Assert.Contains("read-only", readOnly.FailureReason);
        Assert.Contains("could not be read", missing.FailureReason);
        Assert.Contains("cannot be edited", latin.FailureReason);
    }

    /// <summary>A text the file encoding cannot hold is refused when the content is built.</summary>
    [Fact]
    public void TextTheEncodingCannotHoldRefusesTheEdit()
    {
        var ascii = Encoding.GetEncoding(
            "us-ascii", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        var editor = new EditPlan.FilePlan(folder.PathOf("x.txt")) { Text = "a", Encoding = ascii };
        Assert.Null(editor.Convert([Replace(0, 0, 1, "é")]));

        Assert.Contains("cannot hold", editor.Build());
    }

    /// <summary>Changes the applier cannot make refuse the edit with a reason; nothing else changes.</summary>
    [Fact]
    public async Task UnsupportedChangesRefuseTheWholeEdit()
    {
        folder.Write("b.txt", "two");

        var result = await ApplyAsync(
            Edits("b.txt", null, Replace(0, 0, 3, "2")),
            new UnsupportedChange(folder.PathOf("b.txt"), "Renaming a file"));

        Assert.False(result.Applied);
        Assert.Equal(1, result.FailedChange);
        Assert.Equal("Renaming a file is not supported", result.FailureReason);
        Assert.Equal("two", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>A created file starts empty, takes later edits, and keeps the line breaks the edits use.</summary>
    [Fact]
    public async Task ACreatedFileTakesTheEditsThatFollow()
    {
        var path = folder.PathOf("sub/new.txt");

        var result = await ApplyAsync(new CreateFileChange(path),
            new FileEditsChange(path, null, [new RangeEdit(0, 0, 0, 0, "a\r\nb")]));

        Assert.True(result.Applied);
        Assert.Equal("a\r\nb", File.ReadAllText(path));
        Assert.Equal(1, result.FilesChanged);
    }

    /// <summary>A file that exists is not created again unless the edit says to ignore it; overwriting is
    /// refused.</summary>
    [Fact]
    public async Task CreatingAnExistingFileFollowsTheOptions()
    {
        folder.Write("b.txt", "keep");
        var path = folder.PathOf("b.txt");

        var fails = await ApplyAsync(new CreateFileChange(path));
        var overwrite = await ApplyAsync(new CreateFileChange(path, Overwrite: true));
        var ignored = await ApplyAsync(new CreateFileChange(path, true, IgnoreIfExists: true));

        Assert.Contains("exists already", fails.FailureReason);
        Assert.Contains("Overwriting", overwrite.FailureReason);
        Assert.True(ignored.Applied);
        Assert.Equal("keep", File.ReadAllText(path));
    }

    /// <summary>A file changed on disk after it was read refuses the write, and so does one that appeared.</summary>
    [Fact]
    public void AFileThatChangedOnDiskIsNoticed()
    {
        folder.Write("b.txt", "one");
        var plan = new EditPlan(registry);
        Assert.Null(plan.Add(Edits("b.txt", null, Replace(0, 0, 3, "1"))));
        Assert.Null(plan.Add(new CreateFileChange(folder.PathOf("new.txt"))));
        Assert.Null(plan.ChangedSinceRead(plan.Files));

        File.WriteAllText(folder.PathOf("b.txt"), "other");
        File.WriteAllText(folder.PathOf("new.txt"), "appeared");

        Assert.Contains("b.txt changed on disk", plan.ChangedSinceRead(plan.Files.Take(1)));
        Assert.Contains("new.txt changed on disk", plan.ChangedSinceRead(plan.Files.Skip(1)));
    }

    /// <summary>When a file cannot be replaced, the files already replaced are put back and the edit fails.</summary>
    [Fact]
    public async Task AFailedWritePutsTheEarlierFilesBack()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to replace a file another handle holds.");
        folder.Write("a.txt", "one");
        folder.Write("b.txt", "two");
        using var held = new FileStream(folder.PathOf("b.txt"), FileMode.Open, FileAccess.Read, FileShare.Read);

        var result = await ApplyAsync(
            Edits("a.txt", null, Replace(0, 0, 3, "1")), Edits("b.txt", null, Replace(0, 0, 3, "2")));

        Assert.False(result.Applied);
        Assert.Contains("b.txt could not be written", result.FailureReason);
        Assert.Equal("one", File.ReadAllText(folder.PathOf("a.txt")));
        Assert.Equal(["a.txt", "b.txt"], Directory.GetFiles(folder.Root).Select(Path.GetFileName).Order());
    }

    /// <summary>Nothing happens until the UI thread pumps the queue, an abandoned request is cancelled, and an empty
    /// edit is applied at once.</summary>
    [Fact]
    public async Task RequestsWaitForThePumpAndCanBeAbandoned()
    {
        folder.Write("b.txt", "one");
        using var cancel = new CancellationTokenSource();
        var abandoned = applier.ApplyAsync(
            new WorkspaceEditRequest([Edits("b.txt", null, Replace(0, 0, 3, "1"))], "x"), cancel.Token);
        var empty = applier.ApplyAsync(new WorkspaceEditRequest([], "x"), TestContext.Current.CancellationToken);

        Assert.False(abandoned.IsCompleted);
        cancel.Cancel();
        applier.Update();

        await Assert.ThrowsAsync<TaskCanceledException>(() => abandoned);
        Assert.True((await empty).Applied);
        Assert.Equal("one", File.ReadAllText(folder.PathOf("b.txt")));
    }

    /// <summary>A path that cannot be a file path refuses the edit.</summary>
    [Fact]
    public async Task AnInvalidPathRefusesTheEdit()
    {
        var result = await ApplyAsync(new FileEditsChange("bad\0path", null, [Replace(0, 0, 0, "x")]));

        Assert.False(result.Applied);
        Assert.Contains("not a usable file path", result.FailureReason);
    }
}
