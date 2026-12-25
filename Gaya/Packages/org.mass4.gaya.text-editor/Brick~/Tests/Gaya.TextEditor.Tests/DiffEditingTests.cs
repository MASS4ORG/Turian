using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

/// <summary>
/// A comparison with the file on disk edits that file, through the file's own editor when one is open.
/// </summary>
public sealed class DiffEditingTests : IDisposable
{
    const string DocumentId = "diff:a.txt";

    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly FakeStaging staging = new();
    readonly HeadlessGui gui = new(1000, 400);
    readonly FakeFile comparison;

    public DiffEditingTests()
    {
        folder.Write("a.txt", "a\nnew\nb\n");
        comparison = new FakeFile(folder.PathOf("a.txt")) { Before = "a\nold\nb\n" };
    }

    public void Dispose()
    {
        gui.Dispose();
        folder.Dispose();
    }

    DiffDocument Open()
    {
        var document = new DiffDocument(comparison, new DocumentOpenContext(comparison.Path, DocumentId, false,
            folder.History), folder.Preferences, registry, staging, NullLogger.Instance);
        Load(document);
        return document;
    }

    static void Load(DiffDocument document)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The versions were not compared.");
            Thread.Sleep(1);
            document.Update();
        }
        while (document.IsWaiting);
    }

    TextWorkspaceDocument OpenFile() =>
        (TextWorkspaceDocument)new TextDocumentKind(folder.Preferences, registry, static () => [])
        .Open(new DocumentOpenContext(comparison.Path, "file:a.txt", false, folder.History));

    [Fact]
    public void EditsSavesAndUndoesTheFileAndComparesAsTheTextChanges()
    {
        using var document = Open();
        var changes = 0;
        document.Changed += () => changes++;
        Assert.False(document.IsReadOnly);
        Assert.Equal(comparison.Path, document.SourcePath);

        document.After.GoTo(1, 3);
        document.After.Type("er");
        document.After.Type("\n");
        Load(document);

        Assert.True(document.IsDirty);
        Assert.True(changes > 0);
        Assert.Equal([new LineGap(2, 1)], document.Before.Gaps);
        Assert.Equal(LineChangeKind.Added, document.AfterAt(2).Change);
        Assert.Equal(LineChangeKind.None, document.AfterAt(3).Change);

        Assert.True(document.Save().Succeeded);
        Assert.Equal("a\nnewer\n\nb\n", File.ReadAllText(comparison.Path));
        Assert.False(document.IsDirty);

        document.After.Execute(TextWorkspaceDocument.UndoCommand);
        Assert.NotEqual("a\nnewer\n\nb\n", document.After.Text);
    }

    [Fact]
    public void SharesTheUnsavedTextWithTheEditorOfTheFile()
    {
        using var file = OpenFile();
        using var document = Open();
        Assert.Same(file, document.Working);

        document.After.GoTo(0, 0);
        document.After.Type("x");
        Assert.Equal(file.State.Text, document.After.Text);
        Assert.True(file.IsDirty && document.IsDirty);

        file.State.Execute("undo");
        Assert.False(document.IsDirty);

        // The file is read from disk again once its editor is gone.
        file.State.Type("dropped");
        file.Dispose();
        Load(document);
        Assert.Equal("a\nnew\nb\n", document.After.Text);
        Assert.False(document.IsReadOnly);
    }

    [Fact]
    public void HandsUnsavedTextOverToTheEditorThatOpensLater()
    {
        using var document = Open();
        document.After.GoTo(0, 0);
        document.After.Type("mine ");

        using var file = OpenFile();

        Assert.Same(file, document.Working);
        Assert.Equal("mine a\nnew\nb\n", file.State.Text);
        Assert.True(file.IsDirty);
        Load(document);
        Assert.Single(registry.All);
    }

    [Fact]
    public void KeepsTheRegionsTheUserOpenedWhileTyping()
    {
        var lines = Enumerable.Range(0, 60).Select(static i => $"line {i}").ToArray();
        comparison.Before = string.Join('\n', lines);
        lines[30] = "changed";
        folder.Write("a.txt", string.Join('\n', lines));
        using var document = Open();
        Assert.True(document.After.IsFolded(0));
        document.After.ToggleFold(0);
        document.Before.ToggleFold(0);

        document.After.GoTo(30, 0);
        document.After.Type("\n");
        Load(document);

        Assert.False(document.After.IsFolded(0));
        Assert.False(document.Before.IsFolded(0));
        Assert.True(document.After.IsFolded(34));
        Assert.True(document.Before.IsFolded(33));
    }

    [Fact]
    public void TheButtonsFollowThePointerAndStageOrRestoreTheChange()
    {
        var staged = new List<string?>();
        staging.Text = comparison.Before;
        staging.Written = staged.Add;
        using var document = Open();
        var panel = new DiffPanel(registry, folder.Preferences, null, null, DocumentId);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);
        Assert.NotNull(gui.Find("/hunk"));

        gui.Click(panel.Render, "/hunk/stage");
        gui.Frame(panel.Render);
        var watch = Stopwatch.StartNew();
        while (staged.Count == 0)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "Nothing was staged.");
            Thread.Sleep(1);
        }

        Assert.Equal(["a\nnew\nb\n"], staged);
        Thread.Sleep(20);
        gui.Frame(panel.Render);
        gui.Click(panel.Render, "/hunk/restore");
        gui.Frame(panel.Render);
        Assert.Equal("a\nold\nb\n", document.After.Text);
        Load(document);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);
        Assert.Null(gui.Find("/hunk"));
    }

    [Fact]
    public void AStagedVersionIsNotEditedButItsChangesCanBeUnstaged()
    {
        comparison.Newer = ComparedVersion.Staged;
        using var document = Open();

        Assert.Null(document.SourcePath);
        Assert.True(document.IsReadOnly);
        Assert.Null(document.Working);
        var changes = document.Content!.Changes;
        Assert.Equal([.. changes.Hunks], [.. changes.Staged]);
        Assert.Equal("a\nold\nb\n", Encoding.UTF8.GetString(changes.Stage(changes.Hunks[0], stage: false)!));
    }

    /// <summary>The file on disk against a text a test sets.</summary>
    sealed class FakeFile(string path) : IFileComparison
    {
        public string? Before { get; set; }

        public ComparedVersion Newer { get; set; } = ComparedVersion.WorkingFile;

        public string Id => "a.txt";

        public string Title => "a.txt";

        public string Path => path;

        public event Action? Changed
        {
            add { }
            remove { }
        }

        public Task<FileVersions> ReadAsync(CancellationToken cancellation) => Task.FromResult(new FileVersions(
            Before is null ? null : Encoding.UTF8.GetBytes(Before), File.ReadAllBytes(path)));
    }
}
