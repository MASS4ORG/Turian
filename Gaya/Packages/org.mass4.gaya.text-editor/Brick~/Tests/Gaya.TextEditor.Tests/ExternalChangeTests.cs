namespace Gaya.TextEditor.Tests;

public sealed class ExternalChangeTests : IDisposable
{
    readonly TestFolder folder = new();

    public void Dispose() => folder.Dispose();

    [Fact]
    public void ReportsAConflictWhenAnEditedFileChangedOnDisk()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        TestFolder.TypeAtEnd(document, "!");
        var changes = 0;
        document.Changed += () => changes++;

        File.WriteAllText(path, "changed elsewhere");
        document.CheckSource();

        Assert.Equal("The file changed on disk.", document.Conflict);
        Assert.Equal(1, changes);
        Assert.Equal("one!", document.State.Text);
        var refused = document.Save();
        Assert.False(refused.Succeeded);
        Assert.Equal("The file changed on disk.", refused.Error);
        Assert.Equal("changed elsewhere", File.ReadAllText(path));

        var overwritten = document.Save(overwrite: true);

        Assert.True(overwritten.Succeeded);
        Assert.Equal("one!", File.ReadAllText(path));
        Assert.Null(document.Conflict);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void LooksAtAConflictedFileOnlyOncePerChange()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        TestFolder.TypeAtEnd(document, "!");
        File.WriteAllText(path, "changed elsewhere");
        document.CheckSource();
        var changes = 0;
        document.Changed += () => changes++;

        document.CheckSource();
        document.CheckSource();

        Assert.Equal(0, changes);
    }

    [Fact]
    public void ReloadsACleanDocumentSilentlyWithANotice()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        var clears = folder.History.ClearCount;

        File.WriteAllText(path, "rewritten by another program");
        document.CheckSource();

        Assert.Equal("rewritten by another program", document.State.Text);
        Assert.Equal("The file changed on disk and was reloaded.", document.Notice);
        Assert.Null(document.Conflict);
        Assert.False(document.IsDirty);
        Assert.Equal(clears + 1, folder.History.ClearCount);

        document.DismissNotice();
        Assert.Null(document.Notice);
    }

    [Fact]
    public void IgnoresAFileRewrittenWithTheSameContent()
    {
        var path = folder.Write("a.txt", "same");
        var document = folder.Open("a.txt");

        File.WriteAllText(path, "same");
        File.SetLastWriteTimeUtc(path, new DateTime(2021, 5, 6, 7, 8, 9, DateTimeKind.Utc));
        document.CheckSource();

        Assert.Null(document.Notice);
        Assert.Null(document.Conflict);
        Assert.Equal(1, folder.History.ClearCount);
    }

    [Fact]
    public void TreatsAFileDeletedFromACleanDocumentAsAConflictAndRestoresItOnOverwrite()
    {
        var path = folder.Write("a.txt", "keep me");
        var document = folder.Open("a.txt");

        File.Delete(path);
        document.CheckSource();

        Assert.Equal("The file was deleted.", document.Conflict);
        Assert.True(document.IsDirty);
        Assert.Equal("keep me", document.State.Text);
        Assert.False(document.Save().Succeeded);

        var restored = document.Save(overwrite: true);

        Assert.True(restored.Succeeded);
        Assert.Equal("keep me", File.ReadAllText(path));
        Assert.Null(document.Conflict);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void ClearsTheDeletedConflictWhenTheSameFileComesBack()
    {
        var path = folder.Write("a.txt", "back again");
        var document = folder.Open("a.txt");
        File.Delete(path);
        document.CheckSource();

        File.WriteAllText(path, "back again");
        document.CheckSource();

        Assert.Null(document.Conflict);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void ReloadsADeletedFileThatComesBackWithOtherContent()
    {
        var path = folder.Write("a.txt", "before");
        var document = folder.Open("a.txt");
        File.Delete(path);
        document.CheckSource();

        File.WriteAllText(path, "after the restore");
        document.CheckSource();

        Assert.Equal("after the restore", document.State.Text);
        Assert.Null(document.Conflict);
    }

    [Fact]
    public void DoesNotFlagADeletedFileAsUnsavedEditsWhenItIsReadOnly()
    {
        var path = folder.Write("a.txt", "locked");
        var document = folder.Open("a.txt", readOnly: true);

        File.Delete(path);
        document.CheckSource();

        Assert.NotNull(document.Conflict);
        Assert.False(document.IsDirty);
    }

    [Fact]
    public void AnnouncesTheDeletedFileOnce()
    {
        var path = folder.Write("a.txt", "a");
        var document = folder.Open("a.txt");
        var changes = 0;
        document.Changed += () => changes++;

        File.Delete(path);
        document.CheckSource();
        document.CheckSource();

        Assert.Equal(1, changes);
    }

    [Fact]
    public void ChecksNoMoreOftenThanTheInterval()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        document.ExternalCheckInterval = TimeSpan.FromHours(1);

        File.WriteAllText(path, "changed elsewhere");
        document.CheckSource();

        Assert.Equal("one", document.State.Text);
        Assert.Null(document.Notice);
    }

    [Fact]
    public void ChecksNothingOnceClosed()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        document.Dispose();

        File.WriteAllText(path, "changed elsewhere");
        document.CheckSource();

        Assert.True(document.IsDisposed);
        Assert.Equal("one", document.State.Text);
    }

    [Fact]
    public void ReloadsOnRequestDroppingEditsAndTheConflict()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        TestFolder.TypeAtEnd(document, "!");
        File.WriteAllText(path, "disk version");
        document.CheckSource();
        var clears = folder.History.ClearCount;

        document.Reload();

        Assert.Equal("disk version", document.State.Text);
        Assert.Null(document.Conflict);
        Assert.Null(document.Notice);
        Assert.False(document.IsDirty);
        Assert.Equal(clears + 1, folder.History.ClearCount);
        Assert.False(folder.History.CanUndo);
    }

    [Fact]
    public void KeepsTheTextAndReportsAConflictWhenAReloadFindsNoFile()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        File.Delete(path);

        document.Reload();

        Assert.Equal("one", document.State.Text);
        Assert.Equal("The file was deleted.", document.Conflict);
    }

    [Fact]
    public void ReportsAFileThatCannotBeReadOnReload()
    {
        var path = folder.Write("a.txt", "one");
        var document = folder.Open("a.txt");
        using var lockedByAnotherProgram = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);

        document.Reload();

        Assert.StartsWith("The file could not be read", document.Conflict);
    }

    [Fact]
    public void LeavesReadOnlyModeWhenTheFileBecomesValidUtf8()
    {
        var path = folder.Write("a.txt", [0x63, 0xE9]);
        var document = folder.Open("a.txt");
        Assert.True(document.IsReadOnly);

        File.WriteAllText(path, "valid text now", new UTF8Encoding(false));
        document.CheckSource();

        Assert.False(document.IsReadOnly);
        Assert.False(document.State.Settings.ReadOnly);
        Assert.Equal("valid text now", document.State.Text);
    }
}
