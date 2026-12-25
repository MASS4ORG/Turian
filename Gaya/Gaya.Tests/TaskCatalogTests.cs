namespace Gaya.Tests;

/// <summary>The task catalog aggregates the providers' tasks for the open workspace and picks each group's default.</summary>
public sealed class TaskCatalogTests
{
    static readonly ProcessLaunch Launch = new("tool", [], null, null);

    readonly WorkspaceContext workspace = new();
    readonly TaskCatalog catalog;

    /// <summary>Creates the catalog over an empty workspace.</summary>
    public TaskCatalogTests() => catalog = new TaskCatalog(workspace, NullLogger.Instance);

    static WorkspaceTask Define(string id, WorkspaceTaskGroup group = WorkspaceTaskGroup.Other, bool isDefault = false) =>
        new(id, id.ToUpperInvariant(), group, Launch, isDefault);

    /// <summary>Every provider's tasks are listed in provider order, and a repeated task id keeps the first.</summary>
    [Fact]
    public async Task TasksOfAllProvidersAreAggregatedInOrder()
    {
        catalog.Register(new StubProvider("first", Define("a"), Define("b")));
        catalog.Register(new StubProvider("second", Define("c"), new WorkspaceTask("a", "Duplicate", WorkspaceTaskGroup.Test, Launch)));

        var tasks = await catalog.GetTasksAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b", "c"], tasks.Select(static task => task.Id));
        Assert.Equal("A", tasks[0].Label);
    }

    /// <summary>Providers are asked about the open workspace, so their answer follows it.</summary>
    [Fact]
    public async Task ProvidersSeeTheOpenWorkspace()
    {
        catalog.Register(new RootProvider());

        Assert.Empty(await catalog.GetTasksAsync(TestContext.Current.CancellationToken));

        workspace.Set("/work/project", new Dictionary<string, string>());
        var task = Assert.Single(await catalog.GetTasksAsync(TestContext.Current.CancellationToken));
        Assert.Equal("/work/project", task.Id);
    }

    /// <summary>A provider that throws is reported and skipped; the others still answer.</summary>
    [Fact]
    public async Task AFailingProviderIsSkipped()
    {
        catalog.Register(new StubProvider("broken", failure: new InvalidOperationException("no")));
        catalog.Register(new StubProvider("fine", Define("ok")));

        var task = Assert.Single(await catalog.GetTasksAsync(TestContext.Current.CancellationToken));

        Assert.Equal("ok", task.Id);
    }

    /// <summary>A cancelled lookup is cancelled, not swallowed as a provider failure.</summary>
    [Fact]
    public async Task ACancelledLookupIsCancelled()
    {
        catalog.Register(new StubProvider("fine", Define("ok")));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.GetTasksAsync(cancelled.Token));
    }

    /// <summary>A group's default is the task marked default, else its only task, else nothing.</summary>
    [Fact]
    public async Task TheDefaultOfAGroupIsMarkedOrSole()
    {
        var token = TestContext.Current.CancellationToken;
        catalog.Register(new StubProvider("tasks",
            Define("build-a", WorkspaceTaskGroup.Build), Define("build-b", WorkspaceTaskGroup.Build, isDefault: true),
            Define("run-a", WorkspaceTaskGroup.Run, isDefault: true), Define("run-b", WorkspaceTaskGroup.Run),
            Define("test", WorkspaceTaskGroup.Test),
            Define("other-a"), Define("other-b")));

        Assert.Equal("build-b", (await catalog.GetDefaultAsync(WorkspaceTaskGroup.Build, token))!.Id);
        Assert.Equal("run-a", (await catalog.GetDefaultAsync(WorkspaceTaskGroup.Run, token))!.Id);
        Assert.Equal("test", (await catalog.GetDefaultAsync(WorkspaceTaskGroup.Test, token))!.Id);
        Assert.Null(await catalog.GetDefaultAsync(WorkspaceTaskGroup.Other, token));
        Assert.Null(TaskCatalog.DefaultOf([], WorkspaceTaskGroup.Build));
    }

    /// <summary>A provider id registered again replaces the provider, and every change raises the event.</summary>
    [Fact]
    public async Task ReregisteringReplacesAndRaisesChanged()
    {
        var raised = 0;
        catalog.Changed += () => raised++;
        var original = catalog.Register(new StubProvider("one", Define("old")));
        catalog.Register(new StubProvider("one", Define("new")));

        original.Dispose();

        Assert.Equal("new", Assert.Single(await catalog.GetTasksAsync(TestContext.Current.CancellationToken)).Id);
        Assert.Equal(2, raised);
        Assert.Throws<ArgumentException>(() => catalog.Register(new StubProvider("", Define("x"))));
    }

    /// <summary>The host offers the catalog as a replaceable default service.</summary>
    [Fact]
    public void TheHostRegistersTheCatalogAsADefault()
    {
        using var application = PluginHost.Load([], NullLogger.Instance);

        Assert.IsType<TaskCatalog>(application.Services.GetRequiredService<ITaskCatalog>());
        Assert.Same(application.Services.GetRequiredService<ITaskCatalog>(), application.Services.GetRequiredService<ITaskCatalog>());
    }

    sealed class StubProvider(string id, params WorkspaceTask[] tasks) : ITaskProvider
    {
        public StubProvider(string id, Exception failure) : this(id) => Failure = failure;

        Exception? Failure { get; }

        public string Id => id;

        public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation) =>
            Failure is { } failure ? throw failure : Task.FromResult<IReadOnlyList<WorkspaceTask>>(tasks);
    }

    sealed class RootProvider : ITaskProvider
    {
        public string Id => "root";

        public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<WorkspaceTask>>(workspace.RootPath is { } root
                ? [new WorkspaceTask(root, "Root", WorkspaceTaskGroup.Other, Launch)]
                : []);
    }
}
