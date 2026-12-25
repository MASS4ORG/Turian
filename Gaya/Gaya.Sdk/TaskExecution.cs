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

/// <summary>One run of a task and the text it printed. Safe to read from any thread.</summary>
public interface ITaskRun
{
    /// <summary>The task that runs.</summary>
    WorkspaceTask Definition { get; }

    /// <summary>The lines printed since a place in the output, without terminal escapes.</summary>
    /// <param name="from">How many lines were read before; zero reads from the start.</param>
    /// <param name="next">The value to pass next time; equal to <paramref name="from"/> when nothing is new.</param>
    /// <returns>The lines, oldest first; those the host already dropped are missing.</returns>
    IReadOnlyList<string> ReadLines(long from, out long next);
}

/// <summary>The task runs of the host, so a brick can read what a build reported.</summary>
public interface ITaskRuns
{
    /// <summary>
    /// The newest run of a build, run or test task with the runs of the tasks it needed, or empty when none ran. The
    /// same run is the same instance on every read.
    /// </summary>
    IReadOnlyList<ITaskRun> Latest { get; }
}
