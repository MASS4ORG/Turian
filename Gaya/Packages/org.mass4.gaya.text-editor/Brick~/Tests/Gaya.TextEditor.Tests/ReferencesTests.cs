using System.Numerics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

/// <summary>The References panel: its model groups a result by file with line previews, and a click opens the
/// place.</summary>
public sealed class ReferencesTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly OpenTextDocuments registry = new();
    readonly ReferenceResults results = new();
    readonly HeadlessGui gui = new();

    public void Dispose()
    {
        gui.Dispose();
        folder.Dispose();
    }

    sealed class Workspace(string? root) : IWorkspaceContext
    {
        public string? RootPath { get; } = root;

        public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

        public event Action? Changed
        {
            add { }
            remove { }
        }
    }

    ReferencesModel Model(string? root = null) => new(results, registry, root is null ? null : new Workspace(root));

    async Task<ReferencesModel> LoadedAsync(ReferenceSet set, string? root = null)
    {
        var model = Model(root);
        results.Show(set);
        model.Update();
        await model.Ready;
        return model;
    }

    ReferenceLocation At(string name, int line, int column = 1) => new(folder.PathOf(name), line, column);

    /// <summary>The result is grouped by file, files and places are ordered, repeats are dropped and each place carries
    /// the trimmed text of its line.</summary>
    [Fact]
    public async Task GroupsFilesOrderPlacesAndPreviewLinesFromDisk()
    {
        folder.Write("b.txt", "x\r\n\ty  \r\nz");
        folder.Write("a.txt", "one\n  two\nthree\n");
        var set = new ReferenceSet("References", "two",
            [At("b.txt", 2), At("a.txt", 3, 2), At("a.txt", 1), At("a.txt", 1), At("a.txt", 2, 3)]);

        var model = await LoadedAsync(set, folder.Root);

        Assert.Same(set, model.Set);
        Assert.False(model.IsLoading);
        Assert.Equal(["a.txt", "b.txt"], model.Groups.Select(static group => group.Label));
        Assert.Equal(
            [new ReferenceEntry(1, 1, "one"), new ReferenceEntry(2, 3, "two"), new ReferenceEntry(3, 2, "three")],
            model.Groups[0].Entries);
        Assert.Equal([new ReferenceEntry(2, 1, "y")], model.Groups[1].Entries);
        Assert.Equal(folder.PathOf("a.txt"), model.Groups[0].Path);
    }

    /// <summary>The text of an open document, with its unsaved edits, wins over the file on disk.</summary>
    [Fact]
    public async Task AnOpenDocumentPreviewsItsUnsavedText()
    {
        folder.Write("a.txt", "saved\nline");
        var document = folder.Open("a.txt", registry: registry);
        TestFolder.TypeAtEnd(document, " and edited");

        var model = await LoadedAsync(new ReferenceSet("References", "", [At("a.txt", 1), At("a.txt", 2)]));

        Assert.Equal(["saved", "line and edited"], model.Groups.Single().Entries.Select(static entry => entry.Preview));
    }

    /// <summary>A file that cannot be read, a line past its end and a very long line leave an empty or shortened
    /// preview.</summary>
    [Fact]
    public async Task UnreadableFilesAndOddLinesGiveEmptyOrShortenedPreviews()
    {
        folder.Write("long.txt", new string('x', 1000) + "\nshort");
        var model = await LoadedAsync(new ReferenceSet("References", "x",
            [At("missing.txt", 4), At("long.txt", 1), At("long.txt", 9), At("long.txt", 0)]), folder.Root);

        Assert.Equal(["long.txt", "missing.txt"], model.Groups.Select(static group => group.Label));
        Assert.Equal([0, 240, 0], model.Groups[0].Entries.Select(static entry => entry.Preview.Length));
        Assert.Equal("", model.Groups[1].Entries.Single().Preview);
        Assert.Equal([0, 1, 9], model.Groups[0].Entries.Select(static entry => entry.Line));
    }

    /// <summary>Files outside the workspace keep their full path, and without a workspace every path is full.</summary>
    [Fact]
    public async Task FilesOutsideTheWorkspaceKeepTheirFullPath()
    {
        folder.Write("a.txt", "a");
        var set = new ReferenceSet("References", "a", [At("a.txt", 1)]);

        var inside = await LoadedAsync(set, folder.Root);
        var outside = await LoadedAsync(set, Path.Combine(folder.Root, "elsewhere"));
        var none = await LoadedAsync(set);

        Assert.Equal("a.txt", inside.Groups.Single().Label);
        Assert.Equal(folder.PathOf("a.txt"), outside.Groups.Single().Label);
        Assert.Equal(folder.PathOf("a.txt"), none.Groups.Single().Label);
    }

    /// <summary>A newer result replaces the groups, and clearing the result empties them.</summary>
    [Fact]
    public async Task ANewResultReplacesTheGroupsAndClearingEmptiesThem()
    {
        folder.Write("a.txt", "a");
        folder.Write("b.txt", "b");
        var model = await LoadedAsync(new ReferenceSet("References", "a", [At("a.txt", 1)]));

        results.Show(new ReferenceSet("Implementations", "b", [At("b.txt", 1)]));
        model.Update();
        await model.Ready;
        Assert.Equal(folder.PathOf("b.txt"), model.Groups.Single().Path);
        Assert.Equal("Implementations", model.Set!.Title);

        results.Clear();
        model.Update();
        Assert.Null(model.Set);
        Assert.Empty(model.Groups);
        Assert.False(model.IsLoading);
    }

    /// <summary>A finished lookup of open documents by path ignores relative segments and closed documents.</summary>
    [Fact]
    public void OpenDocumentsAreFoundByPath()
    {
        folder.Write("a.txt", "a");
        var document = folder.Open("a.txt", registry: registry);

        Assert.Same(document, registry.FindByPath(Path.Combine(folder.Root, "sub", "..", "a.txt")));
        Assert.Null(registry.FindByPath(folder.PathOf("b.txt")));
        document.Dispose();
        Assert.Null(registry.FindByPath(folder.PathOf("a.txt")));
    }

    /// <summary>The summary names the symbol, the count and the files.</summary>
    [Theory]
    [InlineData("References", "Foo", 1, 1, "References of 'Foo': 1 result in 1 file")]
    [InlineData("Implementations", "", 3, 2, "Implementations: 3 results in 2 files")]
    public void TheSummaryNamesTheSymbolAndTheCounts(
        string title, string symbol, int count, int files, string text)
    {
        var locations = Enumerable.Range(0, count)
            .Select(index => new ReferenceLocation(folder.PathOf($"f{index % files}.txt"), index + 1, 1)).ToList();

        Assert.Equal(text, ReferencesPanel.Summary(new ReferenceSet(title, symbol, locations)));
    }

    ReferencesPanel Panel(ISourceOpener? opener = null, ReferencesModel? model = null) =>
        new(model ?? Model(), opener, NullLogger.Instance);

    void Frames(ReferencesPanel panel, int count = 3)
    {
        for (var i = 0; i < count; i++)
        {
            gui.Frame(panel.Render);
        }
    }

    // Hovers a row's right end, where no label sits, then presses and releases the left button over it.
    void ClickRow(ReferencesPanel panel, int row)
    {
        var rect = gui.Find($"treeview/row{row}")!.Rect;
        gui.Input.MoveTo(new Vector2(rect.X + rect.W - 20, rect.Y + rect.H / 2f));
        gui.Frame(panel.Render);
        gui.Input.Press(MouseButton.Left);
        gui.Frame(panel.Render);
        gui.Input.Release(MouseButton.Left);
        gui.Frame(panel.Render);
    }

    ISourceOpener Opener(bool opens = true)
    {
        var opener = Substitute.For<ISourceOpener>();
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(opens);
        return opener;
    }

    /// <summary>Before any result the panel is empty.</summary>
    [Fact]
    public void WithoutAResultThePanelIsEmpty()
    {
        Frames(Panel());

        Assert.Null(gui.Find("gaya.text.references/tree"));
        Assert.Null(gui.Find("gaya.text.references/summary"));
        Assert.Null(gui.Find("treeview/row0"));
    }

    /// <summary>A result without places shows its count and draws no tree.</summary>
    [Fact]
    public void AResultWithoutPlacesShowsOnlyItsCount()
    {
        results.Show(new ReferenceSet("References", "Foo", []));

        Frames(Panel());

        Assert.NotNull(gui.Find("gaya.text.references/summary"));
        Assert.Null(gui.Find("gaya.text.references/tree"));
        Assert.Null(gui.Find("treeview/row0"));
    }

    /// <summary>Each file is a row followed by its places; a click on a place opens it, a click on a file does
    /// not.</summary>
    [Fact]
    public async Task ClickingAPlaceOpensItThroughTheSourceOpener()
    {
        folder.Write("a.txt", "one\ntwo");
        var opener = Opener();
        var model = Model();
        var panel = Panel(opener, model);
        results.Show(new ReferenceSet("References", "two", [At("a.txt", 2, 3), At("a.txt", 1)]));
        Frames(panel, 1);
        await model.Ready;
        Frames(panel);

        Assert.NotNull(gui.Find("gaya.text.references/summary"));
        ClickRow(panel, 0);
        _ = opener.DidNotReceive()
            .OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        ClickRow(panel, 2);

        _ = opener.Received(1).OpenAsync(folder.PathOf("a.txt"), 2, 3, Arg.Any<CancellationToken>());
    }

    /// <summary>A place that cannot be opened is reported, and nothing opens without an opener.</summary>
    [Fact]
    public async Task ARefusedOpenIsReportedAndNoOpenerDoesNothing()
    {
        folder.Write("a.txt", "one");
        var model = Model();
        var panel = Panel(Opener(opens: false), model);
        results.Show(new ReferenceSet("References", "one", [At("a.txt", 1)]));
        Frames(panel, 1);
        await model.Ready;
        Frames(panel);

        ClickRow(panel, 1);
        Frames(panel);
        Assert.NotNull(gui.Find("gaya.text.references/error"));

        results.Show(new ReferenceSet("References", "one", [At("a.txt", 1)]));
        Frames(panel, 1);
        await model.Ready;
        Frames(panel);
        Assert.Null(gui.Find("gaya.text.references/error"));

        var silent = Panel(null, model);
        ClickRow(silent, 1);
        Assert.Null(gui.Find("gaya.text.references/error"));
    }

    /// <summary>An opener that throws is logged and shown, and a second click waits for the first to finish.</summary>
    [Fact]
    public async Task AFailingOpenerIsShownAndClicksWaitForThePendingOpen()
    {
        folder.Write("a.txt", "one");
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var opener = Substitute.For<ISourceOpener>();
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_ => pending.Task);
        var model = Model();
        var panel = Panel(opener, model);
        results.Show(new ReferenceSet("References", "one", [At("a.txt", 1)]));
        Frames(panel, 1);
        await model.Ready;
        Frames(panel);

        ClickRow(panel, 1);
        ClickRow(panel, 1);
        _ = opener.Received(1)
            .OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        pending.SetException(new IOException("The editor is gone"));
        Frames(panel);

        Assert.NotNull(gui.Find("gaya.text.references/error"));
    }
}
