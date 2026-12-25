using System.Diagnostics;

namespace Gaya.TextEditor.Tests;

public sealed class ChangeMarksTests : IDisposable
{
    readonly TestFolder folder = new();
    readonly FakeCommits commits = new();
    readonly FakeStaging staging = new();
    readonly OpenTextDocuments registry = new();

    public void Dispose() => folder.Dispose();

    TextWorkspaceDocument Open(string? committed, string text)
    {
        commits.Text = committed;
        folder.Write("a.txt", text);
        var kind = new TextDocumentKind(folder.Preferences, registry, static () => [], () => commits, () => staging);
        var document = (TextWorkspaceDocument)kind.Open(
            new DocumentOpenContext(folder.PathOf("a.txt"), "a.txt", false, folder.History));
        document.Marks!.Delay = TimeSpan.Zero;
        return document;
    }

    static IReadOnlyList<LineChange> Marks(TextWorkspaceDocument document)
    {
        var watch = Stopwatch.StartNew();
        document.Marks!.Update();
        while (document.Marks.IsWaiting)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The text was not compared.");
            Thread.Sleep(1);
            document.Marks.Update();
        }

        return document.State.Changes.All;
    }

    [Fact]
    public void MarksAddedChangedAndRemovedLines()
    {
        using var document = Open("a\nb\nc\nd\ne\n", "a\nB\nc\nnew\nd\n");

        Assert.Equal(
            [
                new LineChange(1, 1, LineChangeKind.Modified), new LineChange(3, 1, LineChangeKind.Added),
                new LineChange(5, 0, LineChangeKind.Removed),
            ],
            Marks(document));
    }

    [Fact]
    public void FollowsTypingWithoutReadingTheCommitAgain()
    {
        using var document = Open("a\nb\n", "a\nb\n");
        Assert.Empty(Marks(document));

        document.State.GoTo(1, 0);
        document.State.Type("x");
        Assert.Equal([new LineChange(1, 1, LineChangeKind.Modified)], Marks(document));

        document.State.Execute("undo");
        Assert.Empty(Marks(document));
        Assert.Equal(1, commits.Reads);
    }

    [Fact]
    public void ComparesAgainAfterACommitAndStopsWhenTheDocumentCloses()
    {
        var document = Open("a\n", "b\n");
        Assert.Single(Marks(document));

        commits.Text = "b\n";
        commits.Raise();
        Assert.Empty(Marks(document));

        document.Dispose();
        Assert.False(commits.IsWatched);
    }

    [Fact]
    public void MarksNothingInAFileTheCommitDoesNotHoldOrCannotBeRead()
    {
        using var document = Open(null, "a\n");
        Assert.Empty(Marks(document));

        commits.Failure = new IOException("gone");
        commits.Raise();
        Assert.Empty(Marks(document));
    }

    [Fact]
    public void ThePanelKeepsTheMarksUpToDate()
    {
        using var document = Open("a\n", "b\n");
        using var gui = new HeadlessGui();
        var panel = new TextEditorPanel(registry, folder.Preferences, "a.txt");
        var watch = Stopwatch.StartNew();
        while (document.State.Changes.All.Count == 0)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The panel did not mark the change.");
            gui.Frame(panel.Render);
        }

        Assert.Equal([new LineChange(0, 1, LineChangeKind.Modified)], document.State.Changes.All);
    }

    [Fact]
    public void ShowsAChangeInPlaceUntilItsMarkIsPressedAgain()
    {
        using var document = Open("a\nold\nolder\nb\n", "a\nnew\nb\n");
        Marks(document);
        var marks = document.Marks!;

        marks.Show(1);
        Assert.Equal(new DiffHunk(1, 2, 1, 1), marks.Shown);
        var gap = Assert.Single(document.State.Gaps);
        Assert.Equal((1, 2), (gap.Line, gap.Rows));
        Assert.Equal(["old", "older"], gap.Lines!);

        // The change moves down with a line typed above it.
        document.State.GoTo(0, 0);
        document.State.Type("\n");
        Marks(document);
        Assert.Equal(2, marks.Shown!.Value.AfterStart);

        document.State.ApplyEdits([marks.Current!.Restore(document.State.Document.Buffer, marks.Shown.Value)]);
        Marks(document);
        Assert.Null(marks.Shown);
        Assert.Empty(document.State.Gaps);
    }

    [Fact]
    public void TheFloatingButtonsStageAndRestoreTheChangeShown()
    {
        using var document = Open("a\nold\nb\n", "a\nnew\nb\n");
        staging.Text = "a\nold\nb\n";
        staging.Written = text =>
        {
            staging.Text = text;
            commits.Raise();
        };
        using var gui = new HeadlessGui();
        var panel = new TextEditorPanel(registry, folder.Preferences, "a.txt");
        Marks(document);
        document.Marks!.Show(1);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);
        var bar = gui.Find("/hunk")!.Rect;
        Assert.InRange(bar.X + bar.W, 800f, 900f);

        gui.Click(panel.Render, "/hunk/stage");
        Wait(gui, panel, () => document.Marks.Current?.Staged.Count == 1);
        Assert.Equal("a\nnew\nb\n", staging.Text);

        gui.Click(panel.Render, "/hunk/restore");
        Wait(gui, panel, () => staging.Text == "a\nold\nb\n" && document.State.Text == "a\nold\nb\n");
        Assert.True(document.IsDirty);
        Wait(gui, panel, () => document.Marks.Shown is null);
        Assert.Null(gui.Find("/hunk"));
    }

    [Fact]
    public void AChangeThatCannotBeStagedSaysWhy()
    {
        using var document = Open("old\n", "new\n");
        staging.Written = static _ => throw new IOException("The index is locked.");
        using var gui = new HeadlessGui();
        var notifications = new FakeNotifications();
        var panel = new TextEditorPanel(registry, folder.Preferences, "a.txt", notifications: notifications);
        Marks(document);
        document.Marks!.Show(0);
        gui.Frame(panel.Render);
        gui.Frame(panel.Render);

        gui.Click(panel.Render, "/hunk/stage");
        Wait(gui, panel, () => !notifications.Shown.IsEmpty);
        Assert.Equal("The index is locked.", Assert.Single(notifications.Shown));
    }

    static void Wait(HeadlessGui gui, TextEditorPanel panel, Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "The panel did not get there.");
            gui.Frame(panel.Render);
            Thread.Sleep(1);
        }
    }

    sealed class FakeCommits : ICommittedFiles
    {
        public string? Text { get; set; }

        public Exception? Failure { get; set; }

        public int Reads { get; private set; }

        public bool IsWatched => Changed is not null;

        public event Action? Changed;

        public void Raise() => Changed?.Invoke();

        public Task<byte[]?> ReadAsync(string path, CancellationToken cancellation)
        {
            Reads++;
            return Failure is { } failure ? Task.FromException<byte[]?>(failure)
                : Task.FromResult(Text is null ? null : Encoding.UTF8.GetBytes(Text));
        }
    }
}
