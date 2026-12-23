using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor.Tests;

public sealed class DiffTests : IDisposable
{
    const string DocumentId = "diff:a.cs";

    readonly OpenTextDocuments registry = new();
    readonly FakeComparison comparison = new();
    readonly HeadlessGui gui = new(1000, 400);
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();

    public void Dispose() => gui.Dispose();

    static string Numbered(int count, Func<int, string>? line = null) =>
        string.Concat(Enumerable.Range(1, count).Select(i => (line?.Invoke(i) ?? $"line {i}") + "\n"));

    static DiffContent Content(IReadOnlyList<string> before, IReadOnlyList<string> after) =>
        DiffContent.Create(TextChanges.Create(Bytes(before), null, TextFile.Decode(Bytes(after))));

    static byte[] Bytes(IReadOnlyList<string> lines) => Encoding.UTF8.GetBytes(string.Join('\n', lines));

    DiffDocument Open() => new(comparison,
        new DocumentOpenContext(comparison.Path, DocumentId, true, new FakeHistory()),
        new TextEditorPreferences(), registry, null, NullLogger.Instance);

    DiffPanel Panel() => new(registry, new TextEditorPreferences(), opener, null, DocumentId);

    static void Load(DiffDocument document)
    {
        var watch = Stopwatch.StartNew();
        document.Update();
        while (document.IsWaiting)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The versions were not read.");
            Thread.Sleep(1);
            document.Update();
        }
    }

    [Fact]
    public void LaysEqualLinesOutOnTheSameRow()
    {
        var content = Content(["a", "old", "b", "gone"], ["a", "new", "more", "b"]);

        Assert.Equal([new LineGap(2, 1)], content.BeforeGaps);
        Assert.Equal([new LineGap(4, 1)], content.AfterGaps);
        Assert.Equal((2, 2), (content.Added, content.Removed));
        Assert.Equal([1, 2, 3, 4], content.Before.Select(static line => line.Number));
        Assert.Equal(
            [LineChangeKind.None, LineChangeKind.Removed, LineChangeKind.None, LineChangeKind.Removed],
            content.Before.Select(static line => line.Change));
        Assert.Equal(default, content.BeforeAt(4));
        Assert.Equal(default, content.BeforeAt(-1));
    }

    [Fact]
    public void HidesUnchangedLinesButThreeOnEachSideOfAChange()
    {
        var before = Enumerable.Range(0, 40).Select(static i => $"{i}").ToArray();
        var after = before.ToArray();
        after[10] = "x";
        after[30] = "y";

        var content = Content(before, after);

        Assert.Equal([new FoldingRange(0, 6), new FoldingRange(13, 26), new FoldingRange(33, 39)],
            content.Unchanged.Select(static range => range.Before));
        Assert.All(content.Unchanged, static range => Assert.Equal(range.Before, range.After));
    }

    [Fact]
    public void HidesNothingInShortGapsOrBetweenEqualTexts()
    {
        Assert.Empty(Content(["1", "2", "3", "4", "5"], ["1", "2", "3", "4", "x"]).Unchanged);
        var lines = Enumerable.Range(0, 40).Select(static i => $"{i}").ToArray();
        Assert.Empty(Content(lines, lines).Unchanged);
    }

    [Fact]
    public void IsAReadOnlyTabWithoutASource()
    {
        using var document = Open();

        Assert.Equal((DocumentId, "gaya.text", "a.cs (diff)"), (document.Id, document.Kind, document.Title));
        Assert.Null(document.SourcePath);
        Assert.True(document.IsReadOnly);
        Assert.False(document.IsDirty);
        Assert.Null(document.Conflict);
        Assert.False(document.Save().Succeeded);
        Assert.Same(document, registry.FindDiff(DocumentId));
        Assert.Null(registry.Find(DocumentId));
    }

    [Fact]
    public void ShowsBothVersionsAtTheFirstChangeWithTheRestFolded()
    {
        comparison.Set(Numbered(40), Numbered(40, static i => i == 30 ? "changed 30" : $"line {i}"));
        using var document = Open();

        Load(document);

        Assert.Null(document.Message);
        Assert.Contains("line 30", document.Before.Text, StringComparison.Ordinal);
        Assert.Contains("changed 30", document.After.Text, StringComparison.Ordinal);
        Assert.True(document.Before.IsFolded(0));
        Assert.True(document.After.IsFolded(0));
        Assert.Equal(30, document.CurrentLine());

        document.ShowsAll = true;
        Assert.False(document.After.IsFolded(0));
    }

    [Fact]
    public void StepsThroughTheChangesAndWrapsAround()
    {
        comparison.Set(Numbered(40), Numbered(40, static i => i is 5 or 20 or 35 ? "x" : $"line {i}"));
        using var document = Open();
        Load(document);
        Assert.Equal(5, document.CurrentLine());

        var visited = new List<int>();
        foreach (var forward in new[] { true, true, true, false })
        {
            document.GoToChange(forward);
            visited.Add(document.CurrentLine());
        }

        Assert.Equal([20, 35, 5, 35], visited);
    }

    [Fact]
    public void ReadsAgainWhenTheComparisonChangesAndStopsWhenClosed()
    {
        comparison.Set("a\n", "b\n");
        var document = Open();
        Load(document);

        comparison.Set("a\n", "c\n");
        Load(document);
        Assert.Equal("c\n", document.After.Text);

        document.After.ScrollY = 5f;
        comparison.Set("a\n", "c\n");
        Load(document);
        Assert.Equal(5f, document.After.ScrollY);

        document.Dispose();
        document.Dispose();
        Assert.True(document.IsDisposed);
        Assert.False(comparison.IsWatched);
        Assert.Null(registry.FindDiff(DocumentId));
        document.Update();
        Assert.False(document.IsLoading);
    }

    [Fact]
    public void SaysWhyThereIsNothingToCompare()
    {
        comparison.Set("same\r\n", "same\n");
        using var document = Open();
        Load(document);
        Assert.Equal("Both versions have the same lines.", document.Message);
        Assert.NotNull(document.Content);

        comparison.Set("a\0b", "c");
        Load(document);
        Assert.Equal("The file is binary.", document.Message);
        Assert.Null(document.Content);

        comparison.Set(new string('a', 9 * 1024 * 1024), "c");
        Load(document);
        Assert.Equal("The file is too large to compare.", document.Message);

        comparison.Fail(new IOException("The blob is gone."));
        Load(document);
        Assert.Equal("The blob is gone.", document.Message);

        comparison.Set("a", "b");
        Load(document);
        Assert.Null(document.Message);
    }

    [Fact]
    public void AFailedReadKeepsTheVersionsShownAndItsMessageGoesWithTheNextRead()
    {
        comparison.Set("a", "b");
        using var document = Open();
        Load(document);

        comparison.Fail(new IOException("Busy."));
        Load(document);
        Assert.Equal(("Busy.", "b"), (document.Message, document.After.Text));

        comparison.Set("a", "b");
        Load(document);
        Assert.Null(document.Message);
    }

    [Fact]
    public void ANewOrDeletedFileFillsTheOtherColumn()
    {
        comparison.Set(null, "a\nb\n");
        using var document = Open();
        Load(document);
        Assert.Equal((2, 0), (document.Content!.Added, document.Content.Removed));
        Assert.Equal([new LineGap(0, 2)], document.Before.Gaps);
        Assert.True(document.HasFile);

        comparison.Set("a\nb\n", null);
        Load(document);
        Assert.Equal((0, 2), (document.Content.Added, document.Content.Removed));
        Assert.False(document.HasFile);
        Assert.Equal(1, document.CurrentLine());
    }

    [Fact]
    public void ThePanelDrawsBothColumnsAndScrollsThemTogether()
    {
        comparison.Set(Numbered(100), Numbered(100, static i => i % 2 == 0 ? $"line {i}" : $"other {i}"));
        using var document = Open();
        var panel = Panel();
        Load(document);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);
        var before = gui.Find("/before")!.Rect;
        var after = gui.Find("/after")!.Rect;
        Assert.Equal(before.W, after.W, 1f);
        Assert.Equal(before.Y, after.Y, 1f);
        Assert.True(after.X >= before.X + before.W);

        document.Before.ScrollY = 200f;
        gui.Frame(panel.Render);
        Assert.Equal(200f, document.After.ScrollY, 0.1f);

        document.After.ScrollY = 340f;
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);
        Assert.Equal(340f, document.Before.ScrollY, 0.1f);
        Assert.Equal(340f, document.After.ScrollY, 0.1f);
    }

    [Fact]
    public void AColumnOfShortLinesDoesNotHoldTheOtherOneBack()
    {
        comparison.Set("short\n", new string('w', 400) + "\n");
        using var document = Open();
        var panel = Panel();
        Load(document);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);

        document.After.ScrollX = 300f;
        for (var i = 0; i < 4; i++)
        {
            gui.Frame(panel.Render);
        }

        Assert.Equal(300f, document.After.ScrollX, 0.1f);
    }

    [Fact]
    public void AFoldOpenedOrClosedInOneColumnDoesTheSameInTheOther()
    {
        comparison.Set(Numbered(60), Numbered(60, static i => i == 30 ? "x" : $"line {i}"));
        using var document = Open();
        Load(document);
        var scroll = new DiffScroll();

        document.After.ToggleFold(0);
        Assert.True(scroll.Follow(document, document.Content!, document.After));
        Assert.False(document.Before.IsFolded(0));

        document.Before.ToggleFold(0);
        Assert.True(scroll.Follow(document, document.Content!, document.Before));
        Assert.True(document.After.IsFolded(0));
        Assert.False(scroll.Follow(document, document.Content!, document.After));
    }

    [Fact]
    public void TheHeaderStepsUnfoldsAndOpensTheFileAtTheShownLine()
    {
        comparison.Set(Numbered(60), Numbered(60, static i => i is 10 or 30 ? "x" : $"line {i}"));
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        using var document = Open();
        var panel = Panel();
        Load(document);
        gui.Frame(panel.Render);

        gui.Click(panel.Render, "/next");
        gui.Frame(panel.Render);
        Assert.Equal(30, document.CurrentLine());
        gui.Click(panel.Render, "/previous");
        gui.Frame(panel.Render);
        Assert.Equal(10, document.CurrentLine());

        gui.Click(panel.Render, "/all");
        gui.Frame(panel.Render);
        Assert.True(document.ShowsAll);

        gui.Click(panel.Render, "/open");
        gui.Frame(panel.Render);
        _ = opener.Received(1).OpenAsync(comparison.Path, 10, Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ThePanelSaysSoWhileReadingAndWhenClosed()
    {
        comparison.Set("a\0", "b");
        var document = Open();
        var panel = Panel();
        gui.Frame(panel.Render);
        Assert.Null(gui.Find("/columns"));
        Load(document);
        gui.Frame(panel.Render);
        Assert.Null(gui.Find("/columns"));

        document.Dispose();
        gui.Frame(panel.Render);
        Assert.Null(gui.Find("/header"));
    }

    /// <summary>Two versions a test sets; setting them reports a change.</summary>
    sealed class FakeComparison : IFileComparison
    {
        Func<FileVersions> read = static () => new FileVersions([], []);

        public string Id => "a.cs";

        public string Title => "a.cs (diff)";

        public string Path => System.IO.Path.GetFullPath("/work/a.cs");

        public bool IsWatched => Changed is not null;

        public event Action? Changed;

        public void Set(string? before, string? after)
        {
            var versions = new FileVersions(Bytes(before), Bytes(after));
            read = () => versions;
            Changed?.Invoke();
        }

        public void Fail(Exception exception)
        {
            read = () => throw exception;
            Changed?.Invoke();
        }

        public Task<FileVersions> ReadAsync(CancellationToken cancellation) => Task.FromResult(read());

        static byte[]? Bytes(string? text) => text is null ? null : Encoding.UTF8.GetBytes(text);
    }
}
