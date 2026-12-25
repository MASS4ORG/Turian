namespace Gaya.TextEditor.Tests;

public sealed class SearchPanelTests : IDisposable
{
    const string Id = SearchDocument.IdPrefix + "files";

    readonly TestSearch search = new();
    readonly HeadlessGui gui = new();
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly SearchPanel panel;

    public SearchPanelTests() => panel = new SearchPanel(search.Registry, search.Folder.Preferences, opener, Id);

    public void Dispose()
    {
        gui.Dispose();
        search.Dispose();
    }

    void Frames(int count = 1)
    {
        for (var i = 0; i < count; i++)
        {
            gui.Frame(panel.Render);
        }
    }

    void Press(KeyboardKey key)
    {
        gui.Input.PressKey(key);
        Frames(2);
    }

    [Fact]
    public void KeysGoThroughTheMatchesFromTheQueryField()
    {
        search.Folder.Write("a.txt", "one\ntwo one");
        search.Folder.Write("b.txt", "one");
        search.Find("one");
        Frames(3);

        Press(KeyboardKey.F3);
        Assert.Equal(1, search.Document.CurrentIndex());
        Press(KeyboardKey.Enter);
        Press(KeyboardKey.F3);
        Assert.Equal(3, search.Document.CurrentIndex());

        gui.Input.PressKey(KeyboardKey.LeftShift);
        Press(KeyboardKey.F3);
        Assert.Equal(2, search.Document.CurrentIndex());
    }

    [Fact]
    public void AFolderIsNamedRelativeToTheSearchedOne()
    {
        var root = search.Folder.Root;
        Assert.Empty(SourcePaths.Label(root, root));
        Assert.Equal("sub", SourcePaths.Label(Path.Combine(root, "sub"), root));
        Assert.Equal(root, SourcePaths.Label(root, null));
    }

    [Fact]
    public void ReplaceAndFiltersShowOnlyWhenAskedFor()
    {
        Frames(2);
        Assert.Null(gui.Find("/replacement/input"));
        Assert.Null(gui.Find("/filters/include"));

        gui.Click(panel.Render, "search:files/replace");
        gui.Click(panel.Render, "search:files/filters");
        Frames();

        Assert.NotNull(gui.Find("/replacement/input"));
        Assert.NotNull(gui.Find("/filters/include"));
    }

    [Fact]
    public void TypingAQuerySearchesAndTheTogglesChangeIt()
    {
        search.Folder.Write("a.txt", "Cat cat");
        Frames(2);
        gui.Input.Type("cat");
        Frames(2);
        Press(KeyboardKey.Enter);
        search.Wait();
        Assert.Equal(2, search.Document.Total);

        foreach (var name in new[] { "case", "word", "regex" })
        {
            gui.Click(panel.Render, "search:files/" + name);
            Frames();
        }

        Assert.Equal(new SearchQuery("cat", MatchCase: true, WholeWord: true, UseRegex: true), search.Document.Query);
        Assert.True(search.Document.IsWaiting);
    }

    [Fact]
    public void ReplaceAllButtonChangesEveryFile()
    {
        search.Folder.Write("a.txt", "one");
        search.Folder.Write("b.txt", "one");
        search.Find("one");
        search.Document.ShowsReplace = true;
        search.Document.Replacement = "two";
        Frames(2);

        gui.Click(panel.Render, "search:files/replace-all");
        Frames();

        Assert.Equal(["two", "two"], search.Document.Files.Select(static file => file.State!.Text));
        Assert.NotNull(gui.Find("a.txt/header/dirty"));
    }

    [Fact]
    public void TypingAfterGoingToAMatchEditsThatMatch()
    {
        search.Folder.Write("a.txt", "one");
        search.Folder.Write("b.txt", "one");
        search.Find("one");
        Frames(3);
        gui.Click(panel.Render, "a.txt/editor");
        Frames();

        Press(KeyboardKey.F3);
        Frames(2);
        gui.Input.Type("x");
        Frames(2);

        Assert.Equal("one", search.File("a.txt").State!.Text);
        Assert.Equal("x", search.File("b.txt").State!.Text);
    }

    [Fact]
    public void GoingToAMatchScrollsThePageAndDrawsOnlyTheBlocksInView()
    {
        for (var i = 10; i < 60; i++)
        {
            search.Folder.Write($"{i}.txt", "1\n2\none\n4\n5");
        }

        search.Find("one");
        Frames(3);
        Assert.NotNull(gui.Find("10.txt/editor"));
        Assert.Null(gui.Find("59.txt/editor"));

        search.Document.Go(forward: false);
        Frames(3);

        var editor = gui.Find("59.txt/editor")!.Rect;
        Assert.InRange(editor.Y, 0f, 600f - editor.H);
        Assert.Null(gui.Find("10.txt/editor"));
        Assert.NotNull(gui.Find("search:files/page"));
    }

    [Fact]
    public void ArrowsInTheGutterShowMoreLinesAlsoWhenScrolled()
    {
        search.Folder.Write("a.txt", string.Join('\n', Enumerable.Range(0, 60).Select(static i => $"one {i}")));
        search.Folder.Write("b.txt", string.Join('\n', Enumerable.Range(0, 60).Select(static i => i == 30 ? "one" : "-")));
        search.Find("one");
        search.Document.Go(forward: false);
        Frames(4);
        Assert.Equal([new LineExcerpt(28, 32)], search.File("b.txt").Excerpts);

        gui.Click(panel.Render, "b.txt/down28");
        Frames(2);
        gui.Click(panel.Render, "b.txt/up28");
        Frames(2);

        Assert.Equal([new LineExcerpt(18, 42)], search.File("b.txt").Excerpts);
    }

    [Fact]
    public void ABlockFoldsUpAndOpensItsFile()
    {
        var path = search.Folder.Write("a.txt", "1\none");
        search.Find("one");
        Frames(3);

        gui.Click(panel.Render, "a.txt/header/open");
        Frames();
        _ = opener.Received(1).OpenAsync(path, 2, 0, Arg.Any<CancellationToken>());

        gui.Click(panel.Render, "a.txt/header/collapse");
        Frames();
        Assert.True(search.File("a.txt").IsCollapsed);
        Assert.Null(gui.Find("a.txt/editor"));
        gui.Click(panel.Render, "search:files/collapse");
        Frames();
        Assert.NotNull(gui.Find("a.txt/editor"));
    }

    [Fact]
    public void AFileChangedOnDiskOffersToReloadOrOverwriteIt()
    {
        var path = search.Folder.Write("a.txt", "one");
        search.Find("one");
        search.Document.Replacement = "two";
        search.Document.ReplaceAll();
        search.File("a.txt").Source!.ExternalCheckInterval = TimeSpan.Zero;
        File.WriteAllText(path, "changed");
        Frames(2);

        gui.Click(panel.Render, "a.txt/header/overwrite");
        Frames();

        Assert.Equal("two", File.ReadAllText(path));
        Assert.Null(gui.Find("a.txt/header/overwrite"));
    }

    [Fact]
    public void SaysWhyAPatternIsWrong()
    {
        search.Find(new SearchQuery("(", UseRegex: true));
        Frames(2);

        Assert.NotNull(gui.Find("gaya.text.banner/search"));
        search.Find("a");
        Frames(2);
        Assert.Null(gui.Find("gaya.text.banner/search"));
    }

    [Fact]
    public void DrawsNothingOnceTheTabIsClosed()
    {
        Frames();
        search.Document.Dispose();
        Frames();

        Assert.Null(gui.Find("/query/input"));
    }
}
