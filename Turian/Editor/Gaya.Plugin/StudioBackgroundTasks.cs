namespace Gaya.Plugin.Turian;

/// <summary>Lists background work of the shell and its bricks in the studio's Background Tasks panel and status bar,
/// where the user can cancel it; it holds no editor lock and blocks no input.</summary>
sealed class StudioBackgroundTasks(BackgroundTaskRunner runner) : IBackgroundTasks
{
    /// <inheritdoc />
    public Task RunAsync(string label, Func<IProgress<BackgroundProgress>, CancellationToken, Task> work,
        CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        runner.Run(new BackgroundTaskSpec { Label = label }, async (sink, userCancel) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(userCancel, cancellation);
            try
            {
                await work(new SinkProgress(sink), linked.Token).ConfigureAwait(false);
                done.SetResult();
            }
            catch (OperationCanceledException)
            {
                done.SetCanceled(linked.Token);
                throw;
            }
            catch (Exception error)
            {
                done.SetException(error);
                throw;
            }
        });
        return done.Task;
    }

    // Progress<T> would post its reports, so they could arrive out of order.
    sealed class SinkProgress(IProgressSink sink) : IProgress<BackgroundProgress>
    {
        float fraction;

        public void Report(BackgroundProgress value)
        {
            // An unknown fraction keeps the bar where it was.
            fraction = value.Fraction ?? fraction;
            sink.Report(fraction, value.Detail);
        }
    }
}
