namespace Gaya.Tests;

/// <summary>Explorer views load lazily, survive failures and never publish stale workspace data.</summary>
[Collection(SerialTests.Name)]
public sealed class WorkspaceExplorerTests
{
    /// <summary>The folder view lists folders before files without descending into their children.</summary>
    [Fact]
    public async Task FoldersAreLazyAndSorted()
    {
        using var folder = new TestFolder();
        Directory.CreateDirectory(Path.Combine(folder.Path, "z-folder"));
        Directory.CreateDirectory(Path.Combine(folder.Path, "A-folder"));
        File.WriteAllText(Path.Combine(folder.Path, "z-file.txt"), "");
        File.WriteAllText(Path.Combine(folder.Path, "a-file.txt"), "");
        File.WriteAllText(Path.Combine(folder.Path, "A-folder", "nested.txt"), "");
        var provider = new FolderTreeProvider();
        var context = Context(folder.Path);

        var cancellation = TestContext.Current.CancellationToken;
        var root = Assert.Single(await provider.GetChildrenAsync(context, null, cancellation));
        var children = await provider.GetChildrenAsync(context, root, cancellation);

        Assert.Equal(new[] { "A-folder", "z-folder", "a-file.txt", "z-file.txt" },
            children.Select(static node => node.Label));
        Assert.All(children.Take(2), static node => Assert.True(node.HasChildren));
        Assert.All(children.Skip(2), static node => Assert.NotNull(node.SourcePath));
        Assert.Equal("nested.txt", Assert.Single(
            await provider.GetChildrenAsync(context, children[0], cancellation)).Label);
    }

    /// <summary>No open folder means no folder view or roots.</summary>
    [Fact]
    public async Task NoWorkspaceHasNoFolders()
    {
        var provider = new FolderTreeProvider();
        var context = Context(null);
        Assert.False(provider.IsAvailable(context));
        Assert.Empty(await provider.GetChildrenAsync(context, null, TestContext.Current.CancellationToken));
    }

    /// <summary>The real folder view becomes selectable when a workspace opens and disappears when it closes.</summary>
    [Fact]
    public async Task FolderViewFollowsWorkspaceLifecycle()
    {
        using var folder = new TestFolder();
        var workspace = new WorkspaceContext();
        var folders = new FolderTreeProvider();
        await using var model = new WorkspaceExplorerModel(workspace, [folders], NullLogger.Instance);
        Assert.Null(model.SelectedView);
        workspace.Set(folder.Path, new Dictionary<string, string>());
        var available = Assert.Single(model.AvailableViews);
        Assert.Equal("gaya.explorer.folders", available.Id);
        Assert.False(string.IsNullOrWhiteSpace(available.DisplayName));
        Assert.True(model.SelectView(available.Id));
        await model.LoadAsync();
        Assert.Equal(folder.Path.TrimEnd(Path.DirectorySeparatorChar),
            Assert.Single(model.GetChildren().Nodes).Id.TrimEnd(Path.DirectorySeparatorChar));
        workspace.Set(null, new Dictionary<string, string>());
        Assert.Null(model.SelectedView);
        Assert.Empty(model.AvailableViews);
        model.Refresh();
        Assert.Empty(model.GetChildren().Nodes);
    }

    /// <summary>Refresh chooses an available replacement when the selected view stops supporting the workspace.</summary>
    [Fact]
    public async Task RefreshReplacesUnavailableView()
    {
        var first = new DeferredView("first");
        var second = new DeferredView("second");
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(), [first, second], NullLogger.Instance);
        first.Available = false;
        model.Refresh();
        Assert.Same(second, model.SelectedView);
        second.Available = false;
        model.Refresh();
        Assert.Null(model.SelectedView);
        Assert.False(model.SelectView("first"));
    }

    /// <summary>The explorer draws empty, loading, failed and populated branches through both GUI passes.</summary>
    [Fact]
    public async Task PanelRendersWorkspaceLifecycle()
    {
        using var frame = new WorkbenchFrame();
        var workspace = new WorkspaceContext();
        var view = new DeferredView { Available = false };
        await using var model = new WorkspaceExplorerModel(workspace, [view], NullLogger.Instance);
        var panel = new WorkspaceExplorerPanel(model, null, NullLogger.Instance);
        using var surface = SKSurface.Create(new SKImageInfo(800, 600));
        var font = Font.FromFamilyName("sans-serif", 14);
        void Draw() => WorkbenchFrame.Render(frame.Gui, surface, font, panel.Render);

        Draw();
        view.Available = true;
        model.Refresh();
        Draw();
        Assert.True(model.GetChildren().IsLoading);
        var failed = model.LoadAsync();
        view.Answer.SetException(new IOException("Cannot read"));
        await failed;
        Draw();
        Assert.Equal("Cannot read", model.GetChildren().Error);
        view.Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        model.Refresh();
        var loaded = model.LoadAsync();
        view.Answer.SetResult([new("file", "File", false, "file"), new("file", "Duplicate", false)]);
        await loaded;
        Draw();
        Assert.Equal(2, model.GetChildren().Nodes.Count);
    }

    /// <summary>A provider cannot be tricked into listing a sibling outside its workspace.</summary>
    [Fact]
    public async Task FoldersOutsideTheWorkspaceAreRejected()
    {
        using var folder = new TestFolder();
        var provider = new FolderTreeProvider();
        await Assert.ThrowsAsync<ArgumentException>(() => provider.GetChildrenAsync(Context(folder.Path),
            new(folder.Path + "-sibling", "Outside", true), TestContext.Current.CancellationToken));
    }

    /// <summary>A cancelled folder read performs no work.</summary>
    [Fact]
    public async Task FolderReadHonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new FolderTreeProvider().GetChildrenAsync(Context(null), null, cancellation.Token));
    }

    /// <summary>Repeated reads share one pending request and retain its cached answer.</summary>
    [Fact]
    public async Task RequestsAreSharedAndCached()
    {
        var view = new DeferredView();
        await using var model = Model(view);
        var first = model.LoadAsync();
        Assert.Same(first, model.LoadAsync());
        Assert.True(model.GetChildren().IsLoading);
        view.Answer.SetResult([new("file", "File", false)]);
        await first;

        Assert.Equal("file", Assert.Single(model.GetChildren().Nodes).Id);
        Assert.False(model.GetChildren().IsLoading);
        Assert.Equal(1, view.Calls);
    }

    /// <summary>A refresh invalidates an in-flight answer even when the provider ignores cancellation.</summary>
    [Fact]
    public async Task StaleAnswersCannotReplaceRefreshedResults()
    {
        var view = new DeferredView();
        await using var model = Model(view);
        var old = model.LoadAsync();
        var oldAnswer = view.Answer;
        model.Refresh();
        view.Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var fresh = model.LoadAsync();
        view.Answer.SetResult([new("fresh", "Fresh", false)]);
        await fresh;
        oldAnswer.SetResult([new("stale", "Stale", false)]);
        await old;

        Assert.Equal("fresh", Assert.Single(model.GetChildren().Nodes).Id);
        Assert.True(view.Tokens[0].IsCancellationRequested);
    }

    /// <summary>Workspace changes cancel old reads and give new requests an immutable property snapshot.</summary>
    [Fact]
    public async Task WorkspaceChangesInvalidateTheView()
    {
        var workspace = new WorkspaceContext();
        workspace.Set("first", new Dictionary<string, string> { ["project"] = "old" });
        var view = new DeferredView();
        await using var model = new WorkspaceExplorerModel(workspace, [view], NullLogger.Instance);
        var first = model.LoadAsync();
        view.Answer.SetResult([]);
        await first;
        workspace.Set("second", new Dictionary<string, string> { ["project"] = "new" });
        view.Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = model.LoadAsync();
        view.Answer.SetResult([]);
        await second;

        Assert.Equal("first", view.Contexts[0].RootPath);
        Assert.Equal("old", view.Contexts[0].Properties["project"]);
        Assert.Equal("second", view.Contexts[1].RootPath);
        Assert.Equal("new", view.Contexts[1].Properties["project"]);
    }

    /// <summary>A provider exception is shown as a recoverable branch error and retried on refresh.</summary>
    [Fact]
    public async Task ProviderFailuresAreRecoverable()
    {
        var view = new DeferredView();
        await using var model = Model(view);
        var failure = model.LoadAsync();
        view.Answer.SetException(new IOException("Access failed"));
        await failure;
        Assert.Equal("Access failed", model.GetChildren().Error);
        Assert.False(model.GetChildren().IsLoading);

        view.Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        model.Refresh();
        var retry = model.LoadAsync();
        view.Answer.SetResult([]);
        await retry;
        Assert.Null(model.GetChildren().Error);
    }

    /// <summary>Contributed virtual views can be selected and unavailable ones cannot.</summary>
    [Fact]
    public async Task ViewsAreReplaceableWithoutChangingThePanel()
    {
        var first = new DeferredView("folders");
        var second = new DeferredView("solution");
        var unavailable = new DeferredView("other") { Available = false };
        await using var model = new WorkspaceExplorerModel(new WorkspaceContext(),
            [first, second, unavailable], NullLogger.Instance);
        Assert.Equal(2, model.AvailableViews.Count);
        Assert.Same(first, model.SelectedView);
        Assert.False(model.SelectView("other"));
        Assert.False(model.SelectView("missing"));
        Assert.True(model.SelectView("solution"));
        Assert.Same(second, model.SelectedView);
        var request = model.LoadAsync();
        second.Answer.SetResult([new("virtual", "Virtual", true)]);
        await request;
        Assert.Equal("virtual", Assert.Single(model.GetChildren().Nodes).Id);
    }

    /// <summary>Leaves never request children and an empty provider set remains usable.</summary>
    [Fact]
    public async Task LeavesAndEmptyWorkspacesDoNotStartRequests()
    {
        var view = new DeferredView();
        await using var model = Model(view);
        await model.LoadAsync(new("leaf", "Leaf", false));
        Assert.Equal(0, view.Calls);
        await using var empty = new WorkspaceExplorerModel(new WorkspaceContext(), [], NullLogger.Instance);
        Assert.Empty(empty.GetChildren().Nodes);
        Assert.Null(empty.SelectedView);
    }

    /// <summary>Disposal cancels providers, drains their work and prevents further reads.</summary>
    [Fact]
    public async Task DisposalCancelsAndDrainsRequests()
    {
        var view = new DeferredView();
        var model = Model(view);
        var request = model.LoadAsync();
        var disposal = model.DisposeAsync().AsTask();
        Assert.True(view.Tokens[0].IsCancellationRequested);
        Assert.False(disposal.IsCompleted);
        view.Answer.SetCanceled(view.Tokens[0]);
        await disposal;
        await request;
        await model.LoadAsync();
        Assert.Equal(1, view.Calls);
        await model.DisposeAsync();
    }

    /// <summary>The host contributes its folder view and a global Files panel by default.</summary>
    [Fact]
    public void HostRegistersTheCoreExplorer()
    {
        using var app = PluginHost.Load([], NullLogger.Instance);
        Assert.Contains(app.Services.GetServices<IWorkspaceTreeProvider>(),
            static view => view is FolderTreeProvider);
        Assert.Contains(app.Panels.All, static panel => panel.Id == WorkspaceExplorerPanel.PanelId);
    }

    static WorkspaceTreeContext Context(string? root) => new(root, new Dictionary<string, string>());

    static WorkspaceExplorerModel Model(DeferredView view) =>
        new(new WorkspaceContext(), [view], NullLogger.Instance);

    sealed class DeferredView(string id = "deferred") : IWorkspaceTreeProvider
    {
        public string Id => id;
        public string DisplayName => id;
        public bool Available { get; set; } = true;
        public int Calls { get; private set; }
        public List<CancellationToken> Tokens { get; } = [];
        public List<WorkspaceTreeContext> Contexts { get; } = [];
        public TaskCompletionSource<IReadOnlyList<WorkspaceTreeNode>> Answer { get; set; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsAvailable(WorkspaceTreeContext context) => Available;

        public Task<IReadOnlyList<WorkspaceTreeNode>> GetChildrenAsync(WorkspaceTreeContext context,
            WorkspaceTreeNode? parent, CancellationToken cancellation)
        {
            Calls++;
            Tokens.Add(cancellation);
            Contexts.Add(context);
            return Answer.Task;
        }
    }

    sealed class TestFolder : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("gaya-explorer-").FullName;

        public void Dispose() => Directory.Delete(Path, true);
    }
}
