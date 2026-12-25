namespace Gaya.TextEditor.Tests;

public sealed class SearchDocumentTests : IDisposable
{
    readonly TestSearch search = new();

    SearchDocument Document => search.Document;

    public void Dispose() => search.Dispose();

    string Write(string name, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(search.Folder.PathOf(name))!);
        return search.Folder.Write(name, text);
    }

    TextDocumentKind Kind() => new(search.Folder.Preferences, search.Registry, []);

    TextWorkspaceDocument OpenTab(string name) => (TextWorkspaceDocument)Kind().Open(
        new DocumentOpenContext(search.Folder.PathOf(name), name, false, new FakeHistory()));

    [Fact]
    public void FindsTextFilesAtAnyDepthAndSkipsBuildFoldersAndBinaries()
    {
        Write("src/b.txt", "x needle x needle");
        Write("a.txt", "needle");
        Write("other.txt", "nothing");
        Write("bin/built.txt", "needle");
        search.Folder.Write("image.dat", [.. "needle\0"u8]);

        search.Find("needle");

        Assert.Equal(["a.txt", Path.Combine("src", "b.txt")], search.Names);
        Assert.Equal(3, Document.Total);
        Assert.Equal("needle", Document.Title);
        Assert.False(Document.IsDirty);
    }

    [Theory]
    [InlineData("*.cs", "", "a.cs", "src/b.cs", "src/deep/c.cs")]
    [InlineData("src/**/*.cs", "", "src/b.cs", "src/deep/c.cs")]
    [InlineData("src", "deep/", "src/b.cs", "src/b.md")]
    [InlineData("", "src/*, *.md", "a.cs")]
    [InlineData("./src/*.{cs,md}", "", "src/b.cs", "src/b.md")]
    public void FiltersKeepTheIncludedFilesWithoutTheExcludedOnes(string include, string exclude, params string[] expected)
    {
        foreach (var name in new[] { "a.cs", "readme.md", "src/b.cs", "src/b.md", "src/deep/c.cs" })
        {
            Write(name, "needle");
        }

        search.Find(new SearchQuery("needle", Include: include, Exclude: exclude));

        Assert.Equal(expected, search.Names.Select(static name => name.Replace('\\', '/')));
    }

    [Fact]
    public void OptionsNarrowTheMatches()
    {
        Write("a.txt", "Cat cat concat");

        search.Find("cat");
        Assert.Equal(3, Document.Total);
        search.Find(new SearchQuery("cat", MatchCase: true));
        Assert.Equal(2, Document.Total);
        search.Find(new SearchQuery("cat", WholeWord: true));
        Assert.Equal(2, Document.Total);
        search.Find(new SearchQuery("^c.t", UseRegex: true));
        Assert.Equal(1, Document.Total);
    }

    [Theory]
    [InlineData("(", "")]
    [InlineData("a", "[z-a]")]
    public void SaysWhyAPatternIsWrongAndDropsTheMessageWithTheNextSearch(string pattern, string include)
    {
        Write("a.txt", "a");

        search.Find(new SearchQuery(pattern, UseRegex: true, Include: include));
        Assert.NotNull(Document.Message);
        Assert.Empty(Document.Files);

        search.Find("a");
        Assert.Null(Document.Message);
        Assert.Single(Document.Files);
    }

    [Fact]
    public void ShowsTheLinesAroundMatchesAndMoreOnRequest()
    {
        Write("a.txt", string.Join('\n', Enumerable.Range(0, 40).Select(static i => i is 10 or 12 or 30 ? "needle" : $"{i}")));

        search.Find("needle");
        var file = search.File("a.txt");
        Assert.Equal([new LineExcerpt(8, 14), new LineExcerpt(28, 32)], file.Excerpts);

        file.Load();
        file.Extend(file.Excerpts[0], 20, 0);
        file.Extend(file.Excerpts[1], 0, 3);
        Assert.Equal([new LineExcerpt(0, 14), new LineExcerpt(28, 35)], file.Excerpts);
    }

    [Fact]
    public void GoesThroughTheMatchesOfAllFilesAndAroundTheEnds()
    {
        Write("a.txt", "one one");
        Write("b.txt", "one");
        search.Find("one");
        search.File("b.txt").IsCollapsed = true;

        var order = new List<int>();
        for (var i = 0; i < 4; i++)
        {
            Document.Go(forward: true);
            order.Add(Document.CurrentIndex());
        }

        Document.Go(forward: false);
        order.Add(Document.CurrentIndex());

        Assert.Equal([1, 2, 3, 1, 3], order);
        Assert.False(search.File("b.txt").IsCollapsed);
        Assert.Equal((search.File("b.txt"), 0), Document.Target);
    }

    [Fact]
    public void ReplacesOneMatchThenGoesToTheNext()
    {
        Write("a.txt", "one one");
        search.Find("one");
        Document.Replacement = "one!";

        Document.ReplaceNext();
        Assert.False(Document.IsDirty);
        Document.ReplaceNext();
        Assert.Equal("one! one", search.File("a.txt").State!.Text);
        Document.ReplaceNext();

        Assert.Equal("one! one!", search.File("a.txt").State!.Text);
    }

    [Fact]
    public void ReplacesInEveryFileAsOneStepAndSavesThemTogether()
    {
        var first = Write("a.txt", "one\r\ntwo one");
        var second = Write(Path.Combine("b", "b.txt"), "one");
        search.Find(new SearchQuery("(o)ne", UseRegex: true));
        Document.Replacement = "$1ther";

        Document.ReplaceAll();

        Assert.Equal(1, search.Folder.History.Groups);
        Assert.Equal([first, second], Document.UnsavedPaths);
        Assert.Equal("one", File.ReadAllText(second));
        Assert.True(Document.Save().Succeeded);
        Assert.False(Document.IsDirty);
        Assert.Equal("other\r\ntwo other", File.ReadAllText(first));
        Assert.Equal("other", File.ReadAllText(second));
    }

    [Fact]
    public void ReplacesOnlyWhatTheListShows()
    {
        var path = Write("a.txt", "one");
        search.Find("one");
        Document.Query = new SearchQuery("two");

        Document.ReplaceAll();
        Document.ReplaceNext();

        Assert.False(Document.IsDirty);
        Assert.Equal("one", File.ReadAllText(path));
    }

    [Fact]
    public void KeepsShowingTheSameTextWhenAReplacementAddsLines()
    {
        Write("a.txt", string.Join('\n', Enumerable.Range(0, 40).Select(static i => i is 10 or 30 ? "needle" : $"{i}")));
        search.Find("needle");
        Document.Replacement = "x\ny";

        Document.ReplaceAll();
        Assert.Equal([new LineExcerpt(8, 13), new LineExcerpt(29, 34)], search.File("a.txt").Excerpts);

        search.Folder.History.Undo();
        Document.Update();
        Assert.Contains(search.File("a.txt").Excerpts, static excerpt => excerpt is { First: <= 28, Last: >= 32 });
    }

    [Fact]
    public void LeavesReadOnlyFilesAloneAndNamesThem()
    {
        var path = Write("a.txt", "one");
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            search.Find("one");
            Document.Replacement = "two";

            Document.ReplaceAll();

            Assert.False(Document.IsDirty);
            Assert.Contains("a.txt", Assert.Single(search.Notifications.Shown));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void OneFileThatCannotBeSavedDoesNotStopTheOthers()
    {
        var changed = Write("a.txt", "one");
        var other = Write("b.txt", "one");
        search.Find("one");
        Document.Replacement = "two";
        Document.ReplaceAll();
        File.WriteAllText(changed, "from elsewhere");
        search.File("a.txt").Source!.ExternalCheckInterval = TimeSpan.Zero;
        Document.Update();

        var result = Document.Save();

        Assert.Contains("a.txt", result.Error);
        Assert.Equal("two", File.ReadAllText(other));
        Assert.Equal("from elsewhere", File.ReadAllText(changed));
        Assert.True(Document.Save(overwrite: true).Succeeded);
        Assert.Equal("two", File.ReadAllText(changed));
    }

    [Fact]
    public void KeepsAFileWithUnsavedEditsInLaterSearches()
    {
        Write("a.txt", "one");
        Write("b.txt", "three");
        search.Find("one");
        Document.Replacement = "two";
        Document.ReplaceAll();

        search.Find("three");
        Assert.Equal(["a.txt", "b.txt"], search.Names);
        Assert.Equal("two", search.File("a.txt").State!.Text);

        Document.Save();
        search.Find("nothing");
        Assert.Empty(search.Names);
        Assert.Empty(search.Registry.All);
    }

    [Fact]
    public void SearchesAndEditsTheTextOfTheFilesOwnTab()
    {
        Write("a.txt", "saved");
        using var tab = OpenTab("a.txt");
        TestFolder.TypeAtEnd(tab, " unsaved");

        search.Find("unsaved");
        Assert.Equal(1, Document.Total);
        Document.Replacement = "edited";
        Document.ReplaceAll();

        Assert.Equal("saved edited", tab.State.Text);
        Assert.True(Document.IsDirty);
    }

    [Fact]
    public void UndoingAReplacementAlsoRevertsAFileThatIsOpenInItsOwnTab()
    {
        Write("a.txt", "one");
        using var tab = OpenTab("a.txt");
        search.Find("one");
        Document.Replacement = "two";
        Document.ReplaceAll();
        Assert.Equal("two", tab.State.Text);

        search.Folder.History.Undo();
        Assert.Equal("one", tab.State.Text);
        search.Folder.History.Redo();
        Assert.Equal("two", tab.State.Text);
        Assert.Empty(search.Notifications.Shown);
    }

    [Fact]
    public void UndoingAReplacementLeavesAFileThatWasEditedSince()
    {
        Write("a.txt", "one");
        using var tab = OpenTab("a.txt");
        search.Find("one");
        Document.Replacement = "two";
        Document.ReplaceAll();
        TestFolder.TypeAtEnd(tab, " more");

        search.Folder.History.Undo();

        Assert.Equal("two more", tab.State.Text);
        Assert.Contains("a.txt", Assert.Single(search.Notifications.Shown));
    }

    [Fact]
    public void HandsItsEditsToATabThatOpensAndGoesOnWithoutItWhenItCloses()
    {
        var path = Write("a.txt", "one");
        search.Find("one");
        Document.Replacement = "two";
        Document.ReplaceAll();

        var tab = OpenTab("a.txt");
        Assert.Equal("two", tab.State.Text);
        Assert.Same(tab, search.File("a.txt").Source);
        tab.Save();
        tab.Dispose();
        Document.Update();

        Assert.Equal("two", File.ReadAllText(path));
        Assert.NotSame(tab, search.File("a.txt").Source);
        Assert.Equal("two", search.File("a.txt").State!.Text);
    }

    [Fact]
    public void FollowsAFileThatChangesOnDisk()
    {
        var path = Write("a.txt", "one");
        search.Find("one");
        var file = search.File("a.txt");
        file.Load();
        file.Source!.ExternalCheckInterval = TimeSpan.Zero;

        File.WriteAllText(path, "0\n1\n2\n3\n4\n5\none");
        Document.Update();

        Assert.Equal([new LineExcerpt(4, 6)], file.Excerpts);
        Assert.Equal(1, Document.Total);
    }

    [Fact]
    public void StopsAtTheMostMatchesItReports()
    {
        foreach (var name in Enumerable.Range(0, 200))
        {
            Write($"{name}.txt", "xx");
        }

        search.Folder.Preferences.SearchMatchLimit = 10;
        search.Find("x");
        Assert.True(Document.IsCut);
        Assert.InRange(Document.Total, 10, 399);

        search.Folder.Preferences.SearchMatchLimit = 1_000;
        search.Find("x");
        Assert.False(Document.IsCut);
        Assert.Equal(400, Document.Total);
    }

    [Fact]
    public async Task TakesTheFilesSourceControlListsAndWalksANestedRepository()
    {
        var listed = Write("a.txt", "one");
        Write("ignored.txt", "one");
        Write("nested/b.txt", "one");
        var files = Substitute.For<IWorkspaceFiles>();
        files.ListAsync(search.Folder.Root, Arg.Any<CancellationToken>()).Returns(
            [listed, search.Folder.PathOf("gone.txt"), search.Folder.PathOf("nested")]);

        var result = await new FileSearch(files).RunAsync(new SearchQuery("one"), search.Folder.Root,
            new Dictionary<string, ITextBuffer>(), 100, TestContext.Current.CancellationToken);

        Assert.Equal(["a.txt", "b.txt"], result.Files.Select(static file => Path.GetFileName(file.Path)));
    }

    [Fact]
    public void ShowsNothingWithoutAQueryOrAnOpenFolder()
    {
        Write("a.txt", "one");
        search.Find("one");
        search.Find("");
        Assert.Empty(Document.Files);
        Assert.Equal("Search", Document.Title);

        search.Root = null;
        search.Find("one");
        Assert.Empty(Document.Files);
    }

    [Fact]
    public void ReloadDropsTheEditsAndClosingReleasesTheFiles()
    {
        Write("a.txt", "one");
        search.Find("one");
        Document.Replacement = "two";
        Document.ReplaceAll();

        Document.Reload();
        search.Wait();
        Assert.False(Document.IsDirty);
        Assert.Equal(1, Document.Total);

        Document.Dispose();
        Assert.Empty(search.Registry.All);
        Assert.Null(search.Registry.FindSearch(Document.Id));
    }
}
