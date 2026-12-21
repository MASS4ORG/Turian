namespace Gaya.Sdk;

/// <summary>How a task that was run to its end finished.</summary>
/// <param name="ExitCode">The process's exit code, or null when it never started.</param>
/// <param name="WasTerminated">Whether the run was stopped before the process ended by itself.</param>
public sealed record TaskResult(int? ExitCode, bool WasTerminated)
{
    /// <summary>Whether the process ended by itself with exit code zero.</summary>
    public bool Succeeded => !WasTerminated && ExitCode == 0;
}

/// <summary>
/// Runs a task and reports how it ended, so a brick can build before it launches something. The host shows the run in
/// its task output like any other run.
/// </summary>
public interface ITaskExecutor
{
    /// <summary>Starts a task, restarting it when it still runs, and waits for the process to end.</summary>
    /// <param name="task">The task to run.</param>
    /// <param name="cancellation">Stops the task's process and everything it started, then ends the wait.</param>
    /// <returns>How the run ended.</returns>
    Task<TaskResult> RunAsync(WorkspaceTask task, CancellationToken cancellation = default);
}
