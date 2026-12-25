namespace Gaya.Host;

/// <summary>Runs background work on the thread pool without listing it; a host with a task list replaces it.</summary>
sealed class ThreadPoolBackgroundTasks : IBackgroundTasks
{
    /// <inheritdoc />
    public Task RunAsync(string label, Func<IProgress<BackgroundProgress>, CancellationToken, Task> work,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        // A Progress without a handler drops every report.
        return Task.Run(() => work(new Progress<BackgroundProgress>(), cancellation), cancellation);
    }
}
