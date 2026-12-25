namespace Gaya.Sdk;

/// <summary>How far a background task is.</summary>
/// <param name="Fraction">Completion in 0..1, or null when it is not known.</param>
/// <param name="Detail">What it does now, on one line; may be empty.</param>
public readonly record struct BackgroundProgress(float? Fraction, string Detail);

/// <summary>Runs long work off the UI thread, where the host can list it and let the user cancel it.</summary>
public interface IBackgroundTasks
{
    /// <summary>Runs work in the background; an exception or a cancellation of the work ends the returned task the same way.</summary>
    /// <param name="label">What the user reads while it runs.</param>
    /// <param name="work">The work, given where to report progress and a token that is cancelled by the user or by <paramref name="cancellation"/>.</param>
    /// <param name="cancellation">Cancels the work.</param>
    /// <returns>Completes when the work ended.</returns>
    Task RunAsync(string label, Func<IProgress<BackgroundProgress>, CancellationToken, Task> work,
        CancellationToken cancellation = default);
}
