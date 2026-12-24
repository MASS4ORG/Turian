namespace Gaya.Tests;

/// <summary>
/// The generic document owner opens files with the contributed kinds, saves them without ever hiding a failure, names
/// the unsaved files, and releases every document exactly once.
/// </summary>
public sealed class WorkspaceDocumentsTests : IDisposable
{
    readonly string root = Path.Combine(Path.GetTempPath(), $"gaya-documents-{Guid.NewGuid():N}");
    readonly DocumentService service = new();
    readonly FakeKind kind = new();
    readonly INotifications notifications = Substitute.For<INotifications>();
    readonly WorkspaceDocuments documents;

    /// <inheritdoc/>
    public WorkspaceDocumentsTests()
    {
        Directory.CreateDirectory(root);
        var provider = new ServiceCollection().AddSingleton<IWorkspaceDocumentKind>(kind)
            .AddSingleton(notifications).BuildServiceProvider();
        documents = new WorkspaceDocuments(provider, service, NullLogger.Instance);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        documents.Dispose();
        TestFiles.Delete(root);
    }

    string Touch(string name)
    {
        var path = Path.Combine(root, name);
        File.WriteAllText(path, "text");
        return path;
    }

    async Task<WorkspaceDocumentTab> Open(string name, int line = 0, int column = 0)
    {
        Assert.True(await documents.OpenAsync(Touch(name), line, column, TestContext.Current.CancellationToken));
        return documents.Active!;
    }

    /// <summary>Only a file some kind claims opens, and a kind that cannot check or read a file opens nothing.</summary>
    [Fact]
    public async Task OnlyClaimedReadableFilesOpen()
    {
        Assert.True(documents.CanOpenInStudio(Touch("a.txt")));
        Assert.False(documents.CanOpenInStudio(Touch("a.bin")));
        Assert.False(await documents.OpenAsync(Touch("b.bin"), cancellation: TestContext.Current.CancellationToken));
        Assert.False(await documents.OpenAsync(Path.Combine(root, "missing.txt"),
            cancellation: TestContext.Current.CancellationToken));

        kind.FailsToOpen = true;
        Assert.False(await documents.OpenAsync(Touch("c.txt"), cancellation: TestContext.Current.CancellationToken));
        kind.FailsToOpen = false;
        kind.FailsToCheck = true;
        Assert.False(documents.CanOpenInStudio(Touch("d.txt")));
        Assert.Empty(documents.Tabs);
    }

    /// <summary>A fallback kind registered first loses to a later kind that claims the file.</summary>
    [Fact]
    public async Task AFallbackKindComesAfterTheOthers()
    {
        var fallback = Substitute.For<IWorkspaceDocumentKind>();
        fallback.IsFallback.Returns(true);
        fallback.CanOpen(Arg.Any<string>()).Returns(true);
        using var owner = new WorkspaceDocuments(new ServiceCollection().AddSingleton(fallback)
            .AddSingleton<IWorkspaceDocumentKind>(kind).BuildServiceProvider(), new DocumentService(),
            NullLogger.Instance);

        Assert.True(await owner.OpenAsync(Touch("a.txt"), cancellation: TestContext.Current.CancellationToken));

        Assert.Single(kind.Opened);
        fallback.DidNotReceive().Open(Arg.Any<DocumentOpenContext>());
    }

    /// <summary>Ctrl+Tab and Ctrl+Shift+Tab walk the tabs in order, going around, and need two of them.</summary>
    [Fact]
    public void TabCommandsGoAroundTheTabs()
    {
        using var app = PluginHost.Load([typeof(GayaShellPlugin).Assembly], NullLogger.Instance);
        var next = app.Commands.Find(ShellCommands.NextDocument)!;
        var previous = app.Commands.Find(ShellCommands.PreviousDocument)!;
        var owner = app.Services.GetRequiredService<WorkspaceDocuments>();
        Assert.False(next.CanExecute!(app.Services));
        foreach (var name in new[] { "a", "b", "c" })
        {
            var document = new FakeDocument(name, Path.Combine(root, name));
            Assert.True(owner.OpenTab(name, _ => document));
        }

        Assert.True(next.CanExecute(app.Services));
        next.Execute(app.Services);
        Assert.Equal("a", owner.Active!.Id);
        previous.Execute(app.Services);
        Assert.Equal("c", owner.Active!.Id);
        previous.Execute(app.Services);
        Assert.Equal("b", owner.Active!.Id);
        Assert.Equal("Ctrl+Tab", app.Shortcuts.DisplayFor(ShellCommands.NextDocument));
        Assert.Equal("Ctrl+Shift+Tab", app.Shortcuts.DisplayFor(ShellCommands.PreviousDocument));
    }

    /// <summary>The neighbour arithmetic wraps, needs two tabs and starts at an end without an active one.</summary>
    [Theory]
    [InlineData(0, 1, 1)]
    [InlineData(2, 1, 0)]
    [InlineData(0, -1, 2)]
    [InlineData(1, -5, 2)]
    [InlineData(-1, 1, 0)]
    [InlineData(-1, -1, 2)]
    public void NeighbourGoesAround(int active, int step, int expected)
    {
        string[] tabs = ["a", "b", "c"];

        Assert.Equal(tabs[expected], DocumentTabs.Neighbour(tabs, active < 0 ? null : tabs[active], step));
        Assert.Null(DocumentTabs.Neighbour(tabs[..1], tabs[0], step));
    }

    /// <summary>Opening a file again, under another spelling of its path, activates the open tab instead of adding one.</summary>
    [Fact]
    public async Task OneTabPerFile()
    {
        var first = await Open("a.txt");
        await Open("b.txt");
        var again = Path.Combine(root, ".", "a.txt");

        Assert.True(await documents.OpenAsync(again, cancellation: TestContext.Current.CancellationToken));

        Assert.Equal(2, documents.Tabs.Count);
        Assert.Single(kind.Opened, static document => document.Title == "a.txt");
        Assert.Same(first, documents.Active);
        Assert.Equal(WorkspaceDocuments.IdFor(first.Document.SourcePath!), first.Id);
    }

    /// <summary>A position reaches a document that can show it, and none is sent without a line.</summary>
    [Fact]
    public async Task OpenRevealsTheRequestedPosition()
    {
        await Open("a.txt");
        Assert.Null(kind.Opened[0].Revealed);

        await documents.OpenAsync(Path.Combine(root, "a.txt"), 7, 0, TestContext.Current.CancellationToken);

        Assert.Equal((7, 1), kind.Opened[0].Revealed);
    }

    /// <summary>A file the system marks read-only opens read-only.</summary>
    [Fact]
    public async Task ReadOnlyFilesOpenReadOnly()
    {
        var path = Touch("locked.txt");
        File.SetAttributes(path, FileAttributes.ReadOnly);

        await documents.OpenAsync(path, cancellation: TestContext.Current.CancellationToken);

        Assert.True(documents.Active!.Document.IsReadOnly);
    }

    /// <summary>The service names exactly the files whose editors hold unsaved edits, for version control to warn on.</summary>
    [Fact]
    public async Task UnsavedPathsNameTheDirtyFiles()
    {
        var clean = await Open("clean.txt");
        var dirty = await Open("dirty.txt");
        ((FakeDocument)dirty.Document).Edit();

        IUnsavedDocuments unsaved = documents;

        Assert.Equal([dirty.Document.SourcePath!], unsaved.UnsavedPaths);
        Assert.Equal([dirty], documents.Dirty);
        Assert.DoesNotContain(clean.Document.SourcePath!, unsaved.UnsavedPaths);
        Assert.True(documents.Save(dirty).Succeeded);
        Assert.Empty(unsaved.UnsavedPaths);
    }

    /// <summary>
    /// A plugin's own tab opens once per id, names every file it edits, and opens nothing when it cannot be created.
    /// </summary>
    [Fact]
    public void ATabOfAPluginOpensOnce()
    {
        IDocumentTabs tabs = documents;
        var search = Substitute.For<IWorkspaceDocument>();
        search.Id.Returns("search:a");
        search.Kind.Returns(FakeKind.KindId);
        search.IsDirty.Returns(true);
        search.UnsavedPaths.Returns(["b.txt", "c.txt"]);

        Assert.False(tabs.OpenTab("broken", static _ => throw new IOException("no")));
        Assert.True(tabs.OpenTab("search:a", _ => search));
        Assert.True(tabs.OpenTab("search:a", static _ => throw new InvalidOperationException()));

        Assert.Same(search, Assert.Single(documents.Tabs).Document);
        Assert.Same(search, documents.Active!.Document);
        Assert.Equal(["b.txt", "c.txt"], documents.UnsavedPaths);
    }

    /// <summary>Saving writes a dirty document, and does nothing for a clean one.</summary>
    [Fact]
    public async Task SaveWritesDirtyDocumentsOnly()
    {
        var tab = await Open("a.txt");
        var document = (FakeDocument)tab.Document;

        Assert.True(documents.Save(tab).Succeeded);
        Assert.Equal(0, document.Saves);

        document.Edit();
        Assert.True(documents.Save(tab).Succeeded);
        Assert.Equal(1, document.Saves);
        Assert.False(document.IsDirty);
    }

    /// <summary>A kind that reports success but stays dirty, or that throws, fails the save and keeps its edits.</summary>
    [Fact]
    public async Task SaveFailsWhenTheKindMisbehaves()
    {
        var tab = await Open("a.txt");
        var document = (FakeDocument)tab.Document;
        document.Edit();
        document.StaysDirtyAfterSave = true;

        var stayed = documents.Save(tab);

        Assert.False(stayed.Succeeded);
        Assert.Contains("still has unsaved changes", stayed.Error, StringComparison.Ordinal);

        document.OnSave = static () => throw new InvalidCastException("kind bug");
        var threw = documents.Save(tab);

        Assert.False(threw.Succeeded);
        Assert.Equal("kind bug", threw.Error);
        Assert.True(document.IsDirty);

        document.OnSave = static () => DocumentSaveResult.Failed("disk full");
        Assert.Equal("disk full", documents.Save(tab).Error);
        notifications.Received(1).Show("disk full", StatusKind.Error);
    }

    /// <summary>A read-only document refuses to save, and a conflicting one only when it is told to overwrite.</summary>
    [Fact]
    public async Task ReadOnlyAndConflictingDocumentsNeedPermission()
    {
        var tab = await Open("a.txt");
        var document = (FakeDocument)tab.Document;
        document.Edit();
        document.IsReadOnly = true;

        Assert.False(documents.Save(tab).Succeeded);
        Assert.Equal(0, document.Saves);

        document.IsReadOnly = false;
        document.Conflict = "changed on disk";
        Assert.Equal("changed on disk", documents.Save(tab).Error);
        Assert.Equal(0, document.Saves);

        Assert.True(documents.Save(tab, overwrite: true).Succeeded);
        Assert.Equal(1, document.Saves);
    }

    /// <summary>Save all keeps saving after a failure and reports that something stayed unsaved.</summary>
    [Fact]
    public async Task SaveAllReportsAFailureAfterSavingTheRest()
    {
        var failing = await Open("a.txt");
        var passing = await Open("b.txt");
        ((FakeDocument)failing.Document).Edit();
        ((FakeDocument)failing.Document).OnSave = static () => DocumentSaveResult.Failed("no");
        ((FakeDocument)passing.Document).Edit();

        Assert.False(documents.SaveAll());

        Assert.False(passing.Document.IsDirty);
        Assert.Equal([failing], documents.Dirty);
    }

    /// <summary>Closing releases the document once, whichever way it was closed and however often the host is disposed.</summary>
    [Fact]
    public async Task EveryDocumentIsReleasedOnce()
    {
        var closed = await Open("a.txt");
        var viaService = await Open("b.txt");
        var left = await Open("c.txt");

        documents.Close(closed);
        documents.Close(closed);
        service.Close(viaService.Id);
        documents.Dispose();
        documents.Dispose();

        Assert.All(kind.Opened.Take(2), static document => Assert.Equal(1, document.Disposals));
        Assert.Equal(1, ((FakeDocument)left.Document).Disposals);
    }

    /// <summary>A document's own edits and closing raise the change event the window listens to.</summary>
    [Fact]
    public async Task ChangesRaiseTheEvent()
    {
        var raised = 0;
        documents.Changed += () => raised++;

        var tab = await Open("a.txt");
        var afterOpen = raised;
        ((FakeDocument)tab.Document).Edit();
        var afterEdit = raised;
        documents.Close(tab);

        Assert.True(afterOpen > 0);
        Assert.True(afterEdit > afterOpen);
        Assert.True(raised > afterEdit);
    }

    static IFileComparison Comparison(string name)
    {
        var comparison = Substitute.For<IFileComparison>();
        comparison.Id.Returns(name);
        comparison.Path.Returns(name);
        return comparison;
    }

    /// <summary>A diff opened in passing gives its tab to the next one, and one that is kept stays open.</summary>
    [Fact]
    public void PassingDiffsShareOneTab()
    {
        string[] Titles() => [.. documents.Tabs.Select(static tab => tab.Title)];

        Assert.True(documents.OpenDiff(Comparison("a"), keep: false));
        Assert.True(documents.OpenDiff(Comparison("b"), keep: false));
        Assert.Equal(["b"], Titles());
        Assert.Equal(1, kind.Opened[0].Disposals);

        Assert.True(documents.OpenDiff(Comparison("b"), keep: true));
        Assert.True(documents.OpenDiff(Comparison("c"), keep: false));
        Assert.True(documents.OpenDiff(Comparison("d"), keep: true));
        Assert.True(documents.OpenDiff(Comparison("e"), keep: false));
        Assert.Equal(["b", "d", "e"], Titles());
        Assert.Equal(DiffDocuments.IdPrefix + "e", documents.Active!.Id);
    }

    /// <summary>A diff opened in passing that was edited keeps its tab when the next one opens.</summary>
    [Fact]
    public void AnEditedPassingDiffStaysOpen()
    {
        Assert.True(documents.OpenDiff(Comparison("a"), keep: false));
        kind.Opened[0].Edit();

        Assert.True(documents.OpenDiff(Comparison("b"), keep: false));

        Assert.Equal(["a", "b"], documents.Tabs.Select(static tab => tab.Title));
        Assert.Equal(0, kind.Opened[0].Disposals);
    }

    /// <summary>Without a kind that shows diffs, or when it fails, nothing opens and the caller learns it.</summary>
    [Fact]
    public void DiffsNeedAKindThatShowsThem()
    {
        kind.FailsToOpen = true;
        Assert.False(documents.OpenDiff(Comparison("a")));

        using var plain = new WorkspaceDocuments(new ServiceCollection().BuildServiceProvider(), new DocumentService(),
            NullLogger.Instance);
        Assert.False(plain.OpenDiff(Comparison("a")));
        Assert.Empty(documents.Tabs);
    }

    /// <summary>A failing history step is reported, not thrown, and the steps still move.</summary>
    [Fact]
    public async Task UndoAndRedoReachTheActiveHistory()
    {
        var tab = await Open("a.txt");
        var value = 0;
        tab.History.Record("Set", () => value = 0, () => value = 1);
        value = 1;

        documents.Undo();
        Assert.Equal(0, value);

        documents.Redo();
        Assert.Equal(1, value);

        tab.History.Record("Boom", static () => throw new InvalidOperationException("bad step"), static () => { });
        documents.Undo();

        Assert.True(tab.History.CanRedo);
        Assert.True(tab.History.CanUndo);
    }
}
