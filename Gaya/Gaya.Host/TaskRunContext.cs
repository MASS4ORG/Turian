namespace Gaya.Host;

/// <summary>
/// The prerequisite runs of one top-level task run, by task id. A task that several prerequisites share, such as the
/// build both of two test tasks need, starts once for the whole run and every dependent waits for that same run.
/// </summary>
sealed class TaskRunContext
{
    readonly Lock gate = new();
    readonly Dictionary<string, TaskRun> runs = new(StringComparer.Ordinal);

    /// <summary>The run of a prerequisite, started by <paramref name="start"/> the first time it is asked for.</summary>
    /// <param name="task">The prerequisite.</param>
    /// <param name="start">Starts its run.</param>
    /// <returns>The run every dependent of the task waits for.</returns>
    public TaskRun GetOrStart(WorkspaceTask task, Func<TaskRun> start)
    {
        lock (gate)
        {
            if (!runs.TryGetValue(task.Id, out var run))
            {
                runs[task.Id] = run = start();
            }

            return run;
        }
    }
}
