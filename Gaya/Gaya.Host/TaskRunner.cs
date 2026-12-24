namespace Gaya.Host;

/// <summary>
/// Starts tasks as child processes and keeps their runs for the Tasks panel: one run per task id, the newest of it, and
/// the one the panel shows. Starting a task that is still running restarts it without asking.
/// </summary>
/// <param name="logger">Where a run that cannot start is reported.</param>
public sealed class TaskRunner(ILogger logger) : ITaskExecutor, ITaskRuns, IDisposable
{
    readonly Lock gate = new();
    readonly List<TaskRun> runs = [];
    TaskRun? current;
    TaskRunContext? newest;
    bool disposed;

    /// <summary>The newest run of every task, in the order the tasks were first started.</summary>
    public IReadOnlyList<TaskRun> Runs
    {
        get
        {
            lock (gate)
            {
                return [.. runs];
            }
        }
    }

    /// <summary>The run the Tasks panel shows: the last one started, or the one selected since.</summary>
    public TaskRun? Current
    {
        get
        {
            lock (gate)
            {
                return current;
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<ITaskRun> Latest
    {
        get
        {
            lock (gate)
            {
                return newest is null ? [] : [.. runs.Where(run => ReferenceEquals(run.Context, newest))];
            }
        }
    }

    /// <summary>Whether any run is still going.</summary>
    public bool HasRunning => Runs.Any(static run => run.IsRunning);

    /// <summary>Raised after a run started, was selected, or any run changed.</summary>
    public event Action? Changed;

    /// <summary>Starts a task, restarting it when its previous run is still going.</summary>
    /// <param name="task">The task to run.</param>
    /// <returns>The new run, which is already current.</returns>
    public TaskRun Start(WorkspaceTask task) => Start(task, true, null, null);

    TaskRun Start(WorkspaceTask task, bool makeCurrent, TaskRunContext? context, IReadOnlyList<string>? ancestry)
    {
        ArgumentNullException.ThrowIfNull(task);

        var run = new TaskRun(task, logger, context, ancestry);
        TaskRun? previous;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var index = runs.FindIndex(existing => existing.Definition.Id == task.Id);
            previous = index >= 0 ? runs[index] : null;
            if (index >= 0)
            {
                runs[index] = run;
            }
            else
            {
                runs.Add(run);
            }

            if (task.Group != WorkspaceTaskGroup.Other)
            {
                newest = run.Context;
            }

            if (makeCurrent)
            {
                current = run;
            }
        }

        run.Changed += OnRunChanged;
        _ = run.ExecuteAsync(previous is { IsRunning: true } ? previous : null, StartPrerequisite);
        Changed?.Invoke();
        return run;
    }

    /// <inheritdoc />
    public async Task<TaskResult> RunAsync(WorkspaceTask task, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var run = Start(task);
        using (cancellation.Register(run.Terminate))
        {
            await run.Completion.ConfigureAwait(false);
        }

        return new TaskResult(run.ExitCode, run.WasTerminated);
    }

    /// <summary>Runs the current task again.</summary>
    /// <returns>The new run, or null when nothing has run yet.</returns>
    public TaskRun? Rerun() => Current is { } run ? Start(run.Definition) : null;

    /// <summary>Makes the newest run of a task the one the panel shows.</summary>
    /// <param name="taskId">The task's id.</param>
    /// <returns>Whether the task has a run.</returns>
    public bool Select(string taskId)
    {
        lock (gate)
        {
            var run = runs.Find(existing => existing.Definition.Id == taskId);
            if (run is null)
            {
                return false;
            }

            current = run;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets a finished run and its output; the last remaining one becomes current if it was.</summary>
    /// <param name="taskId">The task's id.</param>
    /// <returns>Whether a finished run was removed.</returns>
    public bool Remove(string taskId)
    {
        lock (gate)
        {
            var run = runs.Find(existing => existing.Definition.Id == taskId);
            if (run is null || run.IsRunning)
            {
                return false;
            }

            run.Changed -= OnRunChanged;
            runs.Remove(run);
            if (ReferenceEquals(current, run))
            {
                current = runs.LastOrDefault();
            }
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Stops a task's running process and everything it started.</summary>
    /// <param name="taskId">The task's id.</param>
    /// <returns>Whether a running process was told to stop.</returns>
    public bool Terminate(string taskId)
    {
        TaskRun? run;
        lock (gate)
        {
            run = runs.Find(existing => existing.Definition.Id == taskId);
        }

        if (run is not { IsRunning: true })
        {
            return false;
        }

        run.Terminate();
        return true;
    }

    /// <summary>Stops every running task and everything it started.</summary>
    /// <returns>How many runs were told to stop.</returns>
    public int TerminateAll()
    {
        var running = Runs.Where(static run => run.IsRunning).ToList();
        running.ForEach(static run => run.Terminate());
        return running.Count;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
        }

        TerminateAll();
    }

    // A prerequisite keeps its own run and output, which the panel's run buttons show, without taking the panel from its task.
    TaskRun StartPrerequisite(WorkspaceTask task, TaskRunContext context, IReadOnlyList<string> ancestry) =>
        Start(task, false, context, ancestry);

    void OnRunChanged() => Changed?.Invoke();
}
