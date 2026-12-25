namespace Gaya.Tests;

/// <summary>The runner starts tasks as real child processes and keeps their output, restarts and terminations.</summary>
public sealed class TaskRunnerTests : IDisposable
{
    readonly TaskRunner runner = new(NullLogger.Instance);

    /// <inheritdoc/>
    public void Dispose() => runner.Dispose();

    /// <summary>A task's output lines and exit code are collected, and the run becomes current.</summary>
    [Fact]
    public async Task OutputAndExitCodeAreCollected()
    {
        var run = runner.Start(TaskTestProcesses.Define("echo", TaskTestProcesses.Echo("hello tasks")));
        Assert.Same(run, runner.Current);

        await TaskTestProcesses.Finished(run);

        Assert.False(run.IsRunning);
        Assert.Equal(0, run.ExitCode);
        Assert.False(run.WasTerminated);
        var line = Assert.Single(run.Lines());
        Assert.Equal("hello tasks", line.Text.Trim());
        Assert.False(line.IsError);
    }

    /// <summary>A failing process reports its exit code, and the error stream marks its lines as errors.</summary>
    [Fact]
    public async Task ExitCodeAndErrorStreamAreReported()
    {
        var failing = runner.Start(TaskTestProcesses.Define("fail", TaskTestProcesses.Exit(3)));
        var complaining = runner.Start(TaskTestProcesses.Define("error", TaskTestProcesses.EchoError("oops")));

        await TaskTestProcesses.Finished(failing);
        await TaskTestProcesses.Finished(complaining);

        Assert.Equal(3, failing.ExitCode);
        var line = Assert.Single(complaining.Lines());
        Assert.True(line.IsError);
        Assert.Equal("oops", line.Text.Trim());
    }

    /// <summary>The launch's environment reaches the process.</summary>
    [Fact]
    public async Task TheEnvironmentReachesTheProcess()
    {
        var run = runner.Start(TaskTestProcesses.Define("env", TaskTestProcesses.EchoVariable("GAYA_TASK_TEST", "visible")));

        await TaskTestProcesses.Finished(run);

        Assert.Equal("visible", Assert.Single(run.Lines()).Text.Trim());
    }

    /// <summary>A program that cannot start ends the run with a message instead of throwing.</summary>
    [Fact]
    public async Task AProgramThatCannotStartEndsTheRunWithAMessage()
    {
        var launch = new ProcessLaunch(Path.Combine(Path.GetTempPath(), "gaya-no-such-program"), [], null, null);

        var run = runner.Start(TaskTestProcesses.Define("missing", launch));
        await TaskTestProcesses.Finished(run);

        Assert.False(run.IsRunning);
        Assert.NotEqual(0, run.ExitCode);
        var line = Assert.Single(run.Lines());
        Assert.True(line.IsError);
        Assert.Contains("Could not run", line.Text, StringComparison.Ordinal);
    }

    /// <summary>Terminating stops the process and what it started, and the run says it was terminated.</summary>
    [Fact]
    public async Task TerminateStopsTheWholeProcessTree()
    {
        var run = runner.Start(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()));
        await WaitUntil(() => run.Lines().Count > 0);

        Assert.True(runner.Terminate("sleep"));
        await TaskTestProcesses.Finished(run);

        Assert.True(run.WasTerminated);
        Assert.False(run.IsRunning);
        Assert.False(runner.Terminate("sleep"));
        Assert.False(runner.Terminate("unknown"));
    }

    /// <summary>Terminating a run that has not started its process yet keeps the process from starting.</summary>
    [Fact]
    public async Task TerminatingRightAwayStartsNothing()
    {
        var run = runner.Start(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()));

        run.Terminate();
        await TaskTestProcesses.Finished(run);

        Assert.True(run.WasTerminated);
        Assert.NotNull(run.ExitCode);
    }

    /// <summary>Starting a task that is running restarts it: the old process is stopped and a new run takes its place.</summary>
    [Fact]
    public async Task StartingARunningTaskRestartsIt()
    {
        var first = runner.Start(TaskTestProcesses.Define("app", TaskTestProcesses.Sleep()));
        await WaitUntil(() => first.Lines().Count > 0);

        var second = runner.Start(TaskTestProcesses.Define("app", TaskTestProcesses.Sleep()));
        await TaskTestProcesses.Finished(first);

        Assert.True(first.WasTerminated);
        Assert.NotSame(first, second);
        Assert.Same(second, Assert.Single(runner.Runs));
        Assert.Same(second, runner.Current);
        Assert.True(second.IsRunning);
        Assert.True(runner.HasRunning);

        Assert.Equal(1, runner.TerminateAll());
        await TaskTestProcesses.Finished(second);
        Assert.False(runner.HasRunning);
    }

    /// <summary>Each task keeps its own run, the panel can switch between them, and a run can be repeated.</summary>
    [Fact]
    public async Task RunsAreKeptPerTaskAndCanBeSelectedAndRepeated()
    {
        var build = runner.Start(TaskTestProcesses.Define("build", TaskTestProcesses.Echo("built")));
        var test = runner.Start(TaskTestProcesses.Define("test", TaskTestProcesses.Echo("tested")));
        await TaskTestProcesses.Finished(build);
        await TaskTestProcesses.Finished(test);
        var raised = 0;
        runner.Changed += () => raised++;

        Assert.Equal([build, test], runner.Runs);
        Assert.Same(test, runner.Current);
        Assert.True(runner.Select("build"));
        Assert.Same(build, runner.Current);
        Assert.False(runner.Select("unknown"));

        var again = runner.Rerun();
        Assert.NotNull(again);
        Assert.Equal("build", again.Definition.Id);
        Assert.NotSame(build, again);
        Assert.Equal([again, test], runner.Runs);
        Assert.True(raised >= 2);
        await TaskTestProcesses.Finished(again);
    }

    /// <summary>Running a task to its end reports its exit code, and a failing one is not a success.</summary>
    [Fact]
    public async Task RunAsyncReportsHowTheTaskEnded()
    {
        ITaskExecutor executor = runner;

        var done = await executor.RunAsync(TaskTestProcesses.Define("ok", TaskTestProcesses.Echo("fine")),
            TestContext.Current.CancellationToken);
        var failed = await executor.RunAsync(TaskTestProcesses.Define("bad", TaskTestProcesses.Exit(3)),
            TestContext.Current.CancellationToken);

        Assert.True(done.Succeeded);
        Assert.Equal(0, done.ExitCode);
        Assert.False(failed.Succeeded);
        Assert.Equal(3, failed.ExitCode);
        Assert.False(failed.WasTerminated);
    }

    /// <summary>A request that is already cancelled never starts a child process.</summary>
    [Fact]
    public async Task AlreadyCancelledRunStartsNothing()
    {
        var task = TaskTestProcesses.Define("cancelled", TaskTestProcesses.Echo("must not start"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(task, new CancellationToken(true)));

        Assert.Empty(runner.Runs);
    }

    /// <summary>A disposed runner rejects tasks so a delayed launch cannot escape shutdown.</summary>
    [Fact]
    public void DisposedRunnerRejectsNewTasks()
    {
        runner.Dispose();

        Assert.Throws<ObjectDisposedException>(() => runner.Start(
            TaskTestProcesses.Define("disposed", TaskTestProcesses.Echo("must not start"))));
        Assert.Empty(runner.Runs);
    }

    /// <summary>Cancelling the wait stops the task's process.</summary>
    [Fact]
    public async Task CancellingRunAsyncTerminatesTheTask()
    {
        using var cancel = new CancellationTokenSource();
        var pending = runner.RunAsync(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()), cancel.Token);
        await WaitUntil(() => runner.Current?.Lines().Count > 0);

        await cancel.CancelAsync();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        Assert.True(result.WasTerminated);
        Assert.False(result.Succeeded);
    }

    /// <summary>With nothing run yet there is nothing to repeat.</summary>
    [Fact]
    public void RerunWithoutARunDoesNothing()
    {
        Assert.Null(runner.Rerun());
        Assert.Null(runner.Current);
        Assert.False(runner.HasRunning);
    }

    /// <summary>Disposing the runner stops what still runs.</summary>
    [Fact]
    public async Task DisposeTerminatesRunningTasks()
    {
        var run = runner.Start(TaskTestProcesses.Define("sleep", TaskTestProcesses.Sleep()));
        await WaitUntil(() => run.Lines().Count > 0);

        runner.Dispose();
        await TaskTestProcesses.Finished(run);

        Assert.True(run.WasTerminated);
    }

    /// <summary>The latest runs are those of the newest build, run or test task and its prerequisites.</summary>
    [Fact]
    public async Task LatestHoldsTheNewestTasksRuns()
    {
        Assert.Empty(runner.Latest);
        var build = runner.Start(
            TaskTestProcesses.Define("build", TaskTestProcesses.Exit(0), WorkspaceTaskGroup.Build));
        var other = runner.Start(TaskTestProcesses.Define("other", TaskTestProcesses.Exit(0)));
        Assert.Same(build, Assert.Single(runner.Latest));

        var test = runner.Start(
            TaskTestProcesses.Define("test", TaskTestProcesses.Exit(0), WorkspaceTaskGroup.Test) with
            {
                Prerequisites = [TaskTestProcesses.Define("first", TaskTestProcesses.Exit(0))],
            });
        await TaskTestProcesses.Finished(test);
        await TaskTestProcesses.Finished(other);

        Assert.Equal(["test", "first"], runner.Latest.Cast<TaskRun>().Select(static run => run.Definition.Id));
    }

    /// <summary>Lines are read from a position on, and a cleared position is skipped.</summary>
    [Fact]
    public async Task LinesAreReadFromAPositionOn()
    {
        var run = runner.Start(TaskTestProcesses.Define("echo", TaskTestProcesses.Echo("hello")));
        await TaskTestProcesses.Finished(run);

        Assert.Equal("hello", Assert.Single(run.ReadLines(0, out var next)).Trim());
        Assert.Equal(1, next);
        Assert.Empty(run.ReadLines(next, out _));
        run.Clear();
        Assert.Empty(run.ReadLines(0, out next));
        Assert.Equal(1, next);
    }

    static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(condition());
    }
}
