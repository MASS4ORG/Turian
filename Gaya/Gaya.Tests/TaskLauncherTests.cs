namespace Gaya.Tests;

/// <summary>The task commands start a group's default task or list the tasks to choose from.</summary>
public sealed class TaskLauncherTests : IDisposable
{
    readonly TaskCatalog catalog = new(new WorkspaceContext(), NullLogger.Instance);
    readonly TaskRunner runner = new(NullLogger.Instance);
    readonly TaskLauncher launcher;

    /// <summary>Creates a launcher over a catalog and a runner of its own.</summary>
    public TaskLauncherTests() => launcher = new TaskLauncher(catalog, runner, NullLogger.Instance);

    /// <inheritdoc/>
    public void Dispose() => runner.Dispose();

    WorkspaceTask Echo(string id, WorkspaceTaskGroup group, bool isDefault = false) =>
        TaskTestProcesses.Define(id, TaskTestProcesses.Echo(id), group, isDefault);

    /// <summary>Waits for the lookup the way the picker does, one frame at a time.</summary>
    async Task<TaskRun?> Settle()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (launcher.IsLoading && DateTime.UtcNow < deadline)
        {
            if (launcher.Update() is { } run)
            {
                return run;
            }

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        return launcher.Update();
    }

    /// <summary>A group's default task starts at once and no picker opens.</summary>
    [Fact]
    public async Task TheDefaultTaskOfAGroupStartsWithoutAPicker()
    {
        catalog.Register(new Provider(Echo("build", WorkspaceTaskGroup.Build, isDefault: true),
            Echo("other-build", WorkspaceTaskGroup.Build), Echo("test", WorkspaceTaskGroup.Test)));

        launcher.Request(WorkspaceTaskGroup.Build, true);
        var run = await Settle();

        Assert.NotNull(run);
        Assert.Equal("build", run.Definition.Id);
        Assert.False(launcher.IsOpen);
        Assert.Same(run, runner.Current);
        await TaskTestProcesses.Finished(run);
    }

    /// <summary>Without a default the group's tasks are listed with a hint, and choosing one starts it.</summary>
    [Fact]
    public async Task AGroupWithoutADefaultListsItsTasks()
    {
        catalog.Register(new Provider(Echo("test-a", WorkspaceTaskGroup.Test), Echo("test-b", WorkspaceTaskGroup.Test),
            Echo("build", WorkspaceTaskGroup.Build)));

        launcher.Request(WorkspaceTaskGroup.Test, true);
        Assert.Null(await Settle());

        Assert.True(launcher.IsOpen);
        Assert.Equal(["test-a", "test-b"], launcher.Items.Select(static task => task.Id));
        Assert.NotEmpty(launcher.Status);
        var run = launcher.Choose(launcher.Items[1]);
        Assert.Equal("test-b", run.Definition.Id);
        Assert.False(launcher.IsOpen);
        await TaskTestProcesses.Finished(run);
    }

    /// <summary>A group with no task at all lists every task and says so.</summary>
    [Fact]
    public async Task AGroupWithNoTaskListsEveryTask()
    {
        catalog.Register(new Provider(Echo("build", WorkspaceTaskGroup.Build), Echo("app", WorkspaceTaskGroup.Run)));

        launcher.Request(WorkspaceTaskGroup.Test, true);
        await Settle();

        Assert.True(launcher.IsOpen);
        Assert.Equal(2, launcher.Items.Count);
        Assert.NotEmpty(launcher.Status);
    }

    /// <summary>Run Task opens the picker with every task, and the query narrows it by label.</summary>
    [Fact]
    public async Task RunTaskListsEveryTaskAndFiltersByQuery()
    {
        catalog.Register(new Provider(Echo("Build all", WorkspaceTaskGroup.Build), Echo("Run app", WorkspaceTaskGroup.Run),
            Echo("Run tests", WorkspaceTaskGroup.Test)));

        launcher.Request(null, false);
        Assert.True(launcher.IsOpen);
        await Settle();

        Assert.Equal(3, launcher.Items.Count);
        launcher.Query = " RUN ";
        Assert.Equal(["Run app", "Run tests"], launcher.Items.Select(static task => task.Id));
        launcher.Query = "zzz";
        Assert.Empty(launcher.Items);
        launcher.Close();
        Assert.False(launcher.IsOpen);
    }

    /// <summary>A workspace without tasks says so instead of showing an empty box.</summary>
    [Fact]
    public async Task NoTasksSaysSo()
    {
        launcher.Request(null, false);
        await Settle();

        Assert.True(launcher.IsOpen);
        Assert.Empty(launcher.Items);
        Assert.NotEmpty(launcher.Status);

        launcher.Request(WorkspaceTaskGroup.Run, true);
        Assert.Null(await Settle());
        Assert.True(launcher.IsOpen);
        Assert.NotEmpty(launcher.Status);
    }

    /// <summary>A lookup that fails is logged and leaves the box saying nothing is available.</summary>
    [Fact]
    public async Task AFailingLookupLeavesAnEmptyList()
    {
        var failing = Substitute.For<ITaskCatalog>();
        failing.GetTasksAsync(Arg.Any<CancellationToken>()).Returns(Task.FromException<IReadOnlyList<WorkspaceTask>>(
            new InvalidOperationException("broken")));
        var own = new TaskLauncher(failing, runner, NullLogger.Instance);

        own.Request(null, false);
        while (own.IsLoading)
        {
            Assert.Null(own.Update());
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(own.IsOpen);
        Assert.Empty(own.Items);
        Assert.NotEmpty(own.Status);
    }

    /// <summary>Closing the box drops a lookup that is still going, so its answer opens nothing.</summary>
    [Fact]
    public void ClosingDropsThePendingLookup()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<WorkspaceTask>>();
        var slow = Substitute.For<ITaskCatalog>();
        slow.GetTasksAsync(Arg.Any<CancellationToken>()).Returns(pending.Task);
        var own = new TaskLauncher(slow, runner, NullLogger.Instance);

        own.Request(null, false);
        Assert.True(own.IsLoading);
        own.Close();
        pending.SetResult([Echo("late", WorkspaceTaskGroup.Run)]);

        Assert.False(own.IsLoading);
        Assert.Null(own.Update());
        Assert.False(own.IsOpen);
    }

    sealed class Provider(params WorkspaceTask[] tasks) : ITaskProvider
    {
        public string Id => "test";

        public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation) =>
            Task.FromResult<IReadOnlyList<WorkspaceTask>>(tasks);
    }
}
