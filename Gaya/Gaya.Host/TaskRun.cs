namespace Gaya.Host;

/// <summary>
/// One run of a task: a child process whose output lines are collected as they arrive. Safe to read from the UI thread
/// while the process writes; <see cref="Version"/> changes whenever there is something new to draw.
/// </summary>
public sealed class TaskRun
{
    /// <summary>The most lines a run keeps; older lines are dropped first.</summary>
    public const int MaxLines = 20_000;

    readonly Lock gate = new();
    readonly List<TaskOutputLine> lines = [];
    readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly ILogger logger;
    Process? process;
    TaskOutputLine[]? snapshot;
    int version;
    int exitCode;
    bool running = true;
    bool terminated;

    internal TaskRun(WorkspaceTask task, ILogger logger)
    {
        Definition = task;
        this.logger = logger;
        Started = DateTimeOffset.Now;
    }

    /// <summary>The task this run started.</summary>
    public WorkspaceTask Definition { get; }

    /// <summary>When the run was asked for.</summary>
    public DateTimeOffset Started { get; }

    /// <summary>Whether the process has not finished yet, including the moment before it starts.</summary>
    public bool IsRunning
    {
        get
        {
            lock (gate)
            {
                return running;
            }
        }
    }

    /// <summary>The process's exit code once it finished; null while it runs.</summary>
    public int? ExitCode
    {
        get
        {
            lock (gate)
            {
                return running ? null : exitCode;
            }
        }
    }

    /// <summary>Whether the run ended because it was terminated, not because the process finished by itself.</summary>
    public bool WasTerminated
    {
        get
        {
            lock (gate)
            {
                return terminated;
            }
        }
    }

    /// <summary>A number that changes whenever a line was added or the run finished.</summary>
    public int Version
    {
        get
        {
            lock (gate)
            {
                return version;
            }
        }
    }

    /// <summary>Completes when the process finished and every output line was collected.</summary>
    public Task Completion => completion.Task;

    /// <summary>Raised from the thread that made the change whenever <see cref="Version"/> changes.</summary>
    public event Action? Changed;

    /// <summary>The output so far; a new array only when it changed since the last call.</summary>
    /// <returns>The lines, oldest first.</returns>
    public IReadOnlyList<TaskOutputLine> Lines()
    {
        lock (gate)
        {
            return snapshot ??= [.. lines];
        }
    }

    /// <summary>Stops the process and everything it started. Does nothing once the run finished.</summary>
    public void Terminate()
    {
        Process? target;
        lock (gate)
        {
            if (!running)
            {
                return;
            }

            terminated = true;
            target = process;
        }

        Kill(target);
    }

    internal async Task ExecuteAsync(TaskRun? previous)
    {
        try
        {
            await WaitForAsync(previous).ConfigureAwait(false);
            if (!WasTerminated)
            {
                await RunProcessAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Task {Task} failed to run", Definition.Id);
            Add($"Could not run {Definition.Launch.FileName}: {exception.Message}", true);
        }
        finally
        {
            Finish(-1);
        }
    }

    static async Task WaitForAsync(TaskRun? previous)
    {
        if (previous is null)
        {
            return;
        }

        previous.Terminate();
        try
        {
            await previous.Completion.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // The old process holds on; the new one starts anyway.
        }
    }

    async Task RunProcessAsync()
    {
        var launch = Definition.Launch;
        var start = new ProcessStartInfo(launch.FileName)
        {
            WorkingDirectory = launch.WorkingDirectory ?? string.Empty,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in launch.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        foreach (var (name, value) in launch.Environment ?? new Dictionary<string, string>())
        {
            start.Environment[name] = value;
        }

        using var child = new Process { StartInfo = start };
        child.OutputDataReceived += (_, data) => AddRaw(data.Data, false);
        child.ErrorDataReceived += (_, data) => AddRaw(data.Data, true);

        lock (gate)
        {
            if (terminated)
            {
                return;
            }

            child.Start();
            process = child;
        }

        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        child.StandardInput.Close();
        if (WasTerminated)
        {
            Kill(child);
        }

        await child.WaitForExitAsync().ConfigureAwait(false);
        Finish(child.ExitCode);
    }

    void AddRaw(string? raw, bool isError)
    {
        if (raw is not null)
        {
            Add(TaskOutputText.Clean(raw), isError);
        }
    }

    void Add(string text, bool isError)
    {
        var links = TaskOutputText.Links(text, Definition.Launch.WorkingDirectory);
        lock (gate)
        {
            lines.Add(new TaskOutputLine(text, isError, links));
            if (lines.Count > MaxLines)
            {
                lines.RemoveRange(0, lines.Count - MaxLines);
            }

            snapshot = null;
            version++;
        }

        Changed?.Invoke();
    }

    void Finish(int code)
    {
        lock (gate)
        {
            if (!running)
            {
                return;
            }

            running = false;
            exitCode = code;
            snapshot = null;
            version++;
        }

        Changed?.Invoke();
        completion.TrySetResult();
    }

    static void Kill(Process? target)
    {
        try
        {
            target?.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // The process ended between the check and the kill.
        }
    }
}
