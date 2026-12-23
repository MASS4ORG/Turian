namespace Turian.Tests;

/// <summary>Work of the shell and its bricks is listed as a studio background task and ends as that task does.</summary>
public sealed class StudioBackgroundTasksTests
{
    readonly BackgroundTaskManager tasks = new();

    StudioBackgroundTasks Background => new(new BackgroundTaskRunner(tasks, NullLogger.Instance));

    /// <summary>Progress reaches the task, and an unknown fraction keeps the bar where it was.</summary>
    [Fact]
    public async Task AnUnknownFractionKeepsTheBar()
    {
        float during = 0;
        await Background.RunAsync("Analyze", (progress, _) =>
        {
            progress.Report(new BackgroundProgress(0.5f, "Loading"));
            progress.Report(new BackgroundProgress(null, "Analyzing"));
            var task = Assert.Single(tasks.Snapshot());
            during = task.Progress;
            Assert.Equal("Analyzing", task.Note);
            Assert.Equal(EditorLocks.None, tasks.ActiveLocks);
            Assert.False(tasks.IsUiBlocked);
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken);

        Assert.Equal(0.5f, during, 0.001f);
    }

    /// <summary>The returned task ends with the work's exception.</summary>
    [Fact]
    public async Task AFailureReachesTheCaller() =>
        await Assert.ThrowsAsync<IOException>(() => Background.RunAsync("Analyze",
            (_, _) => Task.FromException(new IOException("gone")), TestContext.Current.CancellationToken));

    /// <summary>Cancelling in the task list and cancelling by the caller both cancel the work.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellingEndsTheReturnedTask(bool byUser)
    {
        using var caller = new CancellationTokenSource();
        var run = Background.RunAsync("Analyze", async (_, cancellation) =>
        {
            if (byUser)
            {
                tasks.RequestCancel(Assert.Single(tasks.Snapshot()).Id);
            }
            else
            {
                await caller.CancelAsync();
            }

            await Task.Delay(Timeout.Infinite, cancellation);
        }, caller.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }
}
