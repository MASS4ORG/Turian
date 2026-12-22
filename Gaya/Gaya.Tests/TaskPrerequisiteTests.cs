namespace Gaya.Tests;

/// <summary>Prerequisites run to a zero exit first, share one run per top-level run and stop with their task.</summary>
public sealed class TaskPrerequisiteTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory("gaya-task-prerequisites-").FullName;
    readonly TaskRunner runner = new(NullLogger.Instance);

    /// <inheritdoc/>
    public void Dispose()
    {
        runner.Dispose();
        TestFiles.Delete(folder);
    }

    WorkspaceTask Note(string name, params WorkspaceTask[] prerequisites) => Note(name, false, prerequisites);

    WorkspaceTask Note(string name, bool parallel, params WorkspaceTask[] prerequisites) =>
        TaskTestProcesses.Define(name, TaskTestProcesses.Note(folder, name)) with
        {
            Prerequisites = prerequisites.Length == 0 ? null : prerequisites,
            PrerequisitesInParallel = parallel,
        };

    /// <summary>Prerequisites run one after the other, each to its end, before the task starts.</summary>
    [Fact]
    public async Task SequentialPrerequisitesRunInOrderBeforeTheTask()
    {
        var run = runner.Start(Note("main", Note("first"), Note("second")));

        await TaskTestProcesses.Finished(run);

        Assert.Equal(["first", "second", "main"], TaskTestProcesses.Notes(folder));
        Assert.Equal(0, run.ExitCode);
        Assert.Same(run, runner.Current);
        Assert.Equal(3, runner.Runs.Count);
    }

    /// <summary>A prerequisite that fails keeps the task from starting and says why in the task's output.</summary>
    [Fact]
    public async Task AFailingPrerequisiteStopsTheTask()
    {
        var failing = TaskTestProcesses.Define("failing", TaskTestProcesses.Exit(3));
        var run = runner.Start(Note("main", failing, Note("never")));

        await TaskTestProcesses.Finished(run);

        Assert.Empty(TaskTestProcesses.Notes(folder));
        Assert.False(run.WasTerminated);
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(run.Lines(), static line => line.IsError
            && line.Text.Contains("\"failing\" failed with exit code 3", StringComparison.Ordinal));
    }

    /// <summary>Stopping a task stops the prerequisites it waits for, started together or one by one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoppingATaskStopsItsPrerequisites(bool parallel)
    {
        var sleeping = TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep());
        var run = runner.Start(Note("main", parallel, sleeping));
        await TaskTestProcesses.Until(() => runner.Runs.Any(static other => other.Definition.Id == "sleep"));
        var prerequisite = runner.Runs.Single(static other => other.Definition.Id == "sleep");

        Assert.True(prerequisite.IsRunning);
        Assert.True(runner.Terminate("main"));
        await TaskTestProcesses.Finished(run);
        await TaskTestProcesses.Finished(prerequisite);

        Assert.True(run.WasTerminated);
        Assert.True(prerequisite.WasTerminated);
        Assert.Empty(TaskTestProcesses.Notes(folder));
    }

    /// <summary>The executor's cancellation token reaches the prerequisites through the same run.</summary>
    [Fact]
    public async Task CancellingTheExecutorStopsThePrerequisites()
    {
        using var cancellation = new CancellationTokenSource();
        var sleeping = TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep());
        var execution = runner.RunAsync(Note("main", sleeping), cancellation.Token);
        await TaskTestProcesses.Until(() => runner.Runs.Any(static other => other.Definition.Id == "sleep"));

        await cancellation.CancelAsync();
        var result = await execution.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.True(result.WasTerminated);
        Assert.False(result.Succeeded);
        Assert.False(runner.HasRunning);
        Assert.Empty(TaskTestProcesses.Notes(folder));
    }

    /// <summary>Two prerequisites that share a prerequisite start it once, however they are ordered.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADiamondRunsItsSharedPrerequisiteOnce(bool parallel)
    {
        var shared = Note("d");
        var run = runner.Start(Note("a", parallel, Note("b", parallel, shared), Note("c", parallel, shared)));

        await TaskTestProcesses.Finished(run);

        var notes = TaskTestProcesses.Notes(folder);
        Assert.Equal(1, notes.Count(static note => note == "d"));
        Assert.Equal("d", notes[0]);
        Assert.Equal("a", notes[^1]);
        Assert.Equal(["a", "b", "c", "d"], notes.Order(StringComparer.Ordinal));
        Assert.Equal(0, run.ExitCode);
    }

    /// <summary>A shared prerequisite that fails fails every task that needs it, and runs once.</summary>
    [Fact]
    public async Task AFailedSharedPrerequisiteFailsEveryDependent()
    {
        var shared = TaskTestProcesses.Define("d", TaskTestProcesses.Exit(1));
        var run = runner.Start(Note("a", true, Note("b", shared), Note("c", shared)));

        await TaskTestProcesses.Finished(run);

        Assert.Empty(TaskTestProcesses.Notes(folder));
        Assert.NotEqual(0, run.ExitCode);
    }

    /// <summary>A cycle built in code ends the run with a message instead of waiting on itself forever.</summary>
    [Fact]
    public async Task AProgrammaticCycleFailsInsteadOfHanging()
    {
        List<WorkspaceTask> prerequisites = [];
        var first = TaskTestProcesses.Define("a", TaskTestProcesses.Note(folder, "a")) with { Prerequisites = prerequisites };
        var second = TaskTestProcesses.Define("b", TaskTestProcesses.Note(folder, "b")) with { Prerequisites = [first] };
        prerequisites.Add(second);

        var run = runner.Start(first);
        await TaskTestProcesses.Finished(run);

        Assert.Empty(TaskTestProcesses.Notes(folder));
        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(runner.Runs.SelectMany(static other => other.Lines()),
            static line => line.Text.Contains("in turn", StringComparison.Ordinal));
    }

    /// <summary>A task is its own prerequisite only through a mistake, which is reported the same way.</summary>
    [Fact]
    public async Task ATaskThatNeedsItselfFails()
    {
        List<WorkspaceTask> prerequisites = [];
        var task = TaskTestProcesses.Define("self", TaskTestProcesses.Note(folder, "self")) with { Prerequisites = prerequisites };
        prerequisites.Add(task);

        var run = runner.Start(task);
        await TaskTestProcesses.Finished(run);

        Assert.Empty(TaskTestProcesses.Notes(folder));
        Assert.NotEqual(0, run.ExitCode);
    }
}
