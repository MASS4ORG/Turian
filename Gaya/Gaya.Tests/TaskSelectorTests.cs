using System.Text.Json;

namespace Gaya.Tests;

/// <summary>
/// The task selector lists tasks without running anything, keeps its selection through reloads that still offer the task,
/// and refuses to run a selection the workspace or the task file has moved past.
/// </summary>
public sealed class TaskSelectorTests : IDisposable
{
    readonly TaskWorkspaceFolder first = new();
    readonly TaskWorkspaceFolder second = new();
    readonly WorkspaceContext workspace = new();
    readonly TaskCatalog catalog;
    readonly WorkspaceTaskFiles files;
    readonly TaskRunner runner = new(NullLogger.Instance);
    readonly ISourceOpener opener = Substitute.For<ISourceOpener>();
    readonly TaskSelector selector;
    volatile bool fileReadPending;

    /// <summary>Creates a selector over the workspace's own task file provider.</summary>
    public TaskSelectorTests()
    {
        workspace.Changed += () => fileReadPending = true;
        catalog = new TaskCatalog(workspace, NullLogger.Instance);
        files = new WorkspaceTaskFiles(workspace, NullLogger.Instance);
        catalog.Register(new WorkspaceTaskFileProvider(files));
        opener.OpenAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(true));
        selector = new TaskSelector(catalog, runner, workspace, NullLogger.Instance, files, opener);
        files.Changed += () => fileReadPending = false;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        selector.Dispose();
        files.Dispose();
        runner.Dispose();
        first.Dispose();
        second.Dispose();
    }

    static string NoteTask(string label) =>
        "{ \"label\": \"" + label + "\", \"command\": \"" + (OperatingSystem.IsWindows() ? "cmd.exe" : "sh")
        + "\", \"args\": " + (OperatingSystem.IsWindows() ? $"[\"/c\", \"echo {label}>>order.txt\"]"
            : $"[\"-c\", \"echo {label} >> order.txt\"]") + " }";

    void Open(TaskWorkspaceFolder folder, params string[] labels)
    {
        folder.Write(".gaya/tasks.json", "{ \"tasks\": [ " + string.Join(", ", labels.Select(NoteTask))
                                         + " ] }");
        workspace.Set(folder.Root, new Dictionary<string, string>());
    }

    async Task Settle()
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        bool pending;
        do
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            // Read before the update: the background read after a switch asks for one more lookup, which must be taken in.
            pending = fileReadPending;
            selector.Update();
        }
        while ((pending || selector.IsLoading) && DateTime.UtcNow < deadline);

        Assert.False(pending || selector.IsLoading);
    }

    /// <summary>Opening a workspace lists its file tasks and starts none of them, with nothing selected.</summary>
    [Fact]
    public async Task OpeningAWorkspaceListsTasksAndRunsNone()
    {
        Open(first, "build", "test");

        await Settle();

        Assert.Equal(["build", "test"], selector.Tasks.Select(static task => task.Label));
        Assert.Null(selector.Selected);
        Assert.Empty(runner.Runs);
        Assert.Empty(TaskTestProcesses.Notes(first.Root));
        Assert.Null(selector.RunSelected());
        Assert.Empty(runner.Runs);
    }

    /// <summary>Selecting a task does not run it; running the selection does, and an unknown id selects nothing.</summary>
    [Fact]
    public async Task SelectingNeverRunsAndRunningStartsTheSelection()
    {
        Open(first, "build", "test");
        await Settle();

        Assert.False(selector.Select("workspace-file:missing"));
        Assert.True(selector.Select("workspace-file:test"));
        Assert.Equal("test", selector.Selected!.Label);
        Assert.Empty(runner.Runs);

        var run = selector.RunSelected();

        Assert.NotNull(run);
        await TaskTestProcesses.Finished(run);
        Assert.Equal(["test"], TaskTestProcesses.Notes(first.Root));
        Assert.Equal(0, run.ExitCode);
    }

    /// <summary>Stop terminates the selected task's run, and the selector reports it running until then.</summary>
    [Fact]
    public async Task StopTerminatesTheSelectedTask()
    {
        first.Write(".gaya/tasks.json", $$"""
            { "tasks": [ { "label": "sleep", "command": "{{TaskTestProcesses.Sleep().FileName}}",
                           "args": {{JsonSerializer.Serialize(TaskTestProcesses.Sleep().Arguments)}} } ] }
            """);
        workspace.Set(first.Root, new Dictionary<string, string>());
        await Settle();
        selector.Select("workspace-file:sleep");

        var run = selector.RunSelected()!;
        Assert.True(selector.IsSelectedRunning);
        Assert.True(selector.StopSelected());
        await TaskTestProcesses.Finished(run);

        Assert.True(run.WasTerminated);
        Assert.False(selector.IsSelectedRunning);
        Assert.False(selector.StopSelected());
    }

    /// <summary>A stopped task ends even when a process the tree kill cannot reach keeps its output open.</summary>
    [Fact]
    public async Task StopEndsTheRunWhenAnEscapedProcessHoldsTheOutput()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses sh to start a process outside the tree.");
        // The subshell exits at once, so the first sleep is no longer a descendant when the task is stopped.
        first.Write(".gaya/tasks.json", """
            { "tasks": [ { "label": "escape", "command": "sh",
                           "args": ["-c", "(sleep 30 &); echo started; sleep 60"] } ] }
            """);
        workspace.Set(first.Root, new Dictionary<string, string>());
        await Settle();
        selector.Select("workspace-file:escape");
        var run = selector.RunSelected()!;
        await TaskTestProcesses.Until(() => run.Lines().Any(line => line.Text == "started"));

        Assert.True(selector.StopSelected());
        await run.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.True(run.WasTerminated);
    }

    /// <summary>A reload that still offers the selected task keeps the selection.</summary>
    [Fact]
    public async Task TheSelectionSurvivesAReloadThatKeepsTheTask()
    {
        Open(first, "build", "test");
        await Settle();
        selector.Select("workspace-file:test");

        Open(first, "build", "test", "lint");
        catalog.Register(new Provider("poke"));
        await Settle();

        Assert.Equal(["build", "test", "lint"], selector.Tasks.Select(static task => task.Label));
        Assert.Equal("test", selector.Selected!.Label);
    }

    /// <summary>A reload that no longer offers the selected task drops the stale selection.</summary>
    [Fact]
    public async Task TheSelectionIsDroppedWhenTheTaskDisappears()
    {
        Open(first, "build", "test");
        await Settle();
        selector.Select("workspace-file:test");

        Open(first, "build");
        catalog.Register(new Provider("poke"));
        await Settle();

        Assert.Null(selector.Selected);
        Assert.Null(selector.RunSelected());
        Assert.Empty(runner.Runs);
    }

    /// <summary>Switching workspace resets the selection even when the new workspace has a task with the same label.</summary>
    [Fact]
    public async Task SwitchingWorkspaceResetsTheSelection()
    {
        Open(first, "build");
        await Settle();
        selector.Select("workspace-file:build");

        Open(second, "build", "other");

        // Before the selector took the switch in, nothing of the old workspace may run.
        Assert.Null(selector.RunSelected());
        await Settle();

        Assert.Null(selector.Selected);
        Assert.Equal(["build", "other"], selector.Tasks.Select(static task => task.Label));
        Assert.Null(selector.RunSelected());
        Assert.Empty(runner.Runs);
    }

    /// <summary>Closing the folder leaves nothing to select or run.</summary>
    [Fact]
    public async Task ClosingTheFolderLeavesNothing()
    {
        Open(first, "build");
        await Settle();
        selector.Select("workspace-file:build");

        workspace.Set(null, new Dictionary<string, string>());
        await Settle();

        Assert.Empty(selector.Tasks);
        Assert.Null(selector.Selected);
        Assert.False(selector.CanEdit);
    }

    /// <summary>Between a change and its lookup finishing, the old definition is not run.</summary>
    [Fact]
    public async Task APendingReloadRefusesToRunTheOldDefinition()
    {
        Open(first, "build");
        await Settle();
        selector.Select("workspace-file:build");
        var gate = new TaskCompletionSource<IReadOnlyList<WorkspaceTask>>();

        // A changed file is only noted; the lookup starts at the next update and ends when the gated provider answers.
        catalog.Register(new Provider("gated", gate.Task));
        Assert.Null(selector.RunSelected());
        selector.Update();
        Assert.True(selector.IsLoading);
        Assert.Null(selector.RunSelected());
        Assert.False(selector.Select("workspace-file:build"));
        Assert.Empty(runner.Runs);

        gate.SetResult([]);
        await Settle();

        Assert.Equal("build", selector.Selected!.Label);
        var run = selector.RunSelected();
        Assert.NotNull(run);
        await TaskTestProcesses.Finished(run);
    }

    /// <summary>A lookup that finishes after the workspace switched is discarded, not shown for the new folder.</summary>
    [Fact]
    public async Task ALookupFromTheFolderThatWasLeftIsDiscarded()
    {
        var gate = new TaskCompletionSource<IReadOnlyList<WorkspaceTask>>();
        catalog.Register(new Provider("gated", gate.Task));
        Open(first, "build");
        selector.Update();
        Assert.True(selector.IsLoading);

        Open(second, "other");
        gate.SetResult([new WorkspaceTask("late", "Late", WorkspaceTaskGroup.Other, TaskTestProcesses.Echo("late"))]);
        await Settle();

        Assert.Equal(["other", "Late"], selector.Tasks.Select(static task => task.Label));
        Assert.Equal(second.Root, workspace.RootPath);
    }

    /// <summary>A broken task file and a failing provider are both reported, and neither hides the other tasks.</summary>
    [Fact]
    public async Task ProblemsOfTheFileAndOfProvidersAreReported()
    {
        first.Write(".gaya/tasks.json", """
            { "tasks": [ { "label": "bad", "command": "x", "problemMatcher": "y" }, { "label": "good", "command": "x" } ] }
            """);
        workspace.Set(first.Root, new Dictionary<string, string>());
        catalog.Register(new Provider("failing", new InvalidOperationException("boom")));
        catalog.Register(new Provider("other", new WorkspaceTask("p", "Provided", WorkspaceTaskGroup.Other,
            TaskTestProcesses.Echo("p"))));

        await Settle();

        Assert.Equal(["good", "Provided"], selector.Tasks.Select(static task => task.Label));
        Assert.Contains(selector.Problems, static problem => problem.StartsWith(".gaya/tasks.json: bad:", StringComparison.Ordinal)
            && problem.Contains("problemMatcher", StringComparison.Ordinal));
        Assert.Contains(selector.Problems, static problem => problem.Contains("failing", StringComparison.Ordinal)
            && problem.Contains("boom", StringComparison.Ordinal));
    }

    /// <summary>Edit Tasks creates the native template when there is no file and opens it; it never runs anything.</summary>
    [Fact]
    public async Task EditCreatesTheTemplateAndOpensIt()
    {
        workspace.Set(first.Root, new Dictionary<string, string>());
        var path = Path.Combine(first.Root, ".gaya", "tasks.json");
        Assert.False(File.Exists(path));
        Assert.True(selector.CanEdit);

        Assert.True(await selector.EditAsync(TestContext.Current.CancellationToken));

        Assert.Equal(WorkspaceTaskFile.Template, await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        await opener.Received(1).OpenAsync(path, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        Assert.Empty(runner.Runs);
    }

    /// <summary>Edit Tasks opens the file that applies, even a malformed one, and leaves it as it was.</summary>
    [Fact]
    public async Task EditOpensTheApplicableFileUntouched()
    {
        var path = first.Write(".vscode/tasks.json", "{ broken");
        workspace.Set(first.Root, new Dictionary<string, string>());

        Assert.True(await selector.EditAsync(TestContext.Current.CancellationToken));

        await opener.Received(1).OpenAsync(path, Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
        Assert.Equal("{ broken", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(Path.Combine(first.Root, ".gaya")));
    }

    /// <summary>Without an opener or a folder there is nothing to edit.</summary>
    [Fact]
    public async Task EditNeedsAnOpenerAndAFolder()
    {
        using var bare = new TaskSelector(catalog, runner, workspace, NullLogger.Instance, files);
        workspace.Set(first.Root, new Dictionary<string, string>());

        Assert.False(bare.CanEdit);
        Assert.False(await bare.EditAsync(TestContext.Current.CancellationToken));

        workspace.Set(null, new Dictionary<string, string>());
        Assert.False(selector.CanEdit);
        Assert.False(await selector.EditAsync(TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(first.Root, ".gaya", "tasks.json")));
    }

    sealed class Provider : ITaskProvider
    {
        readonly Task<IReadOnlyList<WorkspaceTask>> answer;

        public Provider(string id, params WorkspaceTask[] tasks)
        {
            Id = id;
            answer = Task.FromResult<IReadOnlyList<WorkspaceTask>>(tasks);
        }

        public Provider(string id, Task<IReadOnlyList<WorkspaceTask>> pending)
        {
            Id = id;
            answer = pending;
        }

        public Provider(string id, Exception failure)
        {
            Id = id;
            answer = Task.FromException<IReadOnlyList<WorkspaceTask>>(failure);
        }

        public string Id { get; }

        public Task<IReadOnlyList<WorkspaceTask>> GetTasksAsync(IWorkspaceContext workspace, CancellationToken cancellation) =>
            answer;
    }
}
