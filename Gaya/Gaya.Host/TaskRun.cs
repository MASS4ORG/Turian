namespace Gaya.Host;

/// <summary>
/// One run of a task: a child process whose output lines are collected as they arrive. Safe to read from the UI thread
/// while the process writes; <see cref="Version"/> changes whenever there is something new to draw.
/// </summary>
public sealed class TaskRun : ITaskRun
{
    /// <summary>The most lines a run keeps; older lines are dropped first.</summary>
    public const int MaxLines = 20_000;

    static readonly TimeSpan DrainGrace = TimeSpan.FromSeconds(1);

    readonly Lock gate = new();
    readonly List<TaskOutputLine> lines = [];
    readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly List<TaskRun> prerequisiteRuns = [];
    readonly ILogger logger;
    // One per stream: each keeps the colors its program left switched on, and each is read by one thread.
    readonly AnsiParser outputParser = new();
    readonly AnsiParser errorParser = new();
    Process? process;
    TaskOutputLine[]? snapshot;
    long dropped;
    int version;
    int exitCode;
    bool running = true;
    bool terminated;

    internal TaskRun(WorkspaceTask task, ILogger logger, TaskRunContext? context = null,
        IReadOnlyList<string>? ancestry = null)
    {
        Definition = task;
        this.logger = logger;
        Context = context ?? new TaskRunContext();
        Ancestry = ancestry ?? [];
        Started = DateTimeOffset.Now;
    }

    /// <summary>Starts the run of a prerequisite inside the context and ancestry of the run that needs it.</summary>
    internal delegate TaskRun PrerequisiteStarter(WorkspaceTask task, TaskRunContext context, IReadOnlyList<string> ancestry);

    // Shared by this run and every prerequisite run below the top-level one.
    internal TaskRunContext Context { get; }

    // The ids of the runs this one is a prerequisite of, outermost first; a prerequisite among them would be a cycle.
    IReadOnlyList<string> Ancestry { get; }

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
    public IReadOnlyList<TaskOutputLine> Lines() => Lines(out _);

    /// <summary>The output so far, with its place in the run's whole output.</summary>
    /// <param name="firstLineNumber">How many lines were dropped or cleared before the first one returned.</param>
    /// <returns>The lines, oldest first.</returns>
    public IReadOnlyList<TaskOutputLine> Lines(out long firstLineNumber)
    {
        lock (gate)
        {
            firstLineNumber = dropped;
            return snapshot ??= [.. lines];
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<string> ReadLines(long from, out long next)
    {
        lock (gate)
        {
            next = dropped + lines.Count;
            var skip = (int)Math.Clamp(from - dropped, 0, lines.Count);
            return skip == lines.Count ? [] : [.. lines.Skip(skip).Select(static line => line.Text)];
        }
    }

    /// <summary>Forgets the output collected so far; a running process keeps adding to it.</summary>
    public void Clear()
    {
        lock (gate)
        {
            dropped += lines.Count;
            lines.Clear();
            snapshot = null;
            version++;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Stops the process and everything it started, and the prerequisites it is waiting for. Does nothing once the run
    /// finished.
    /// </summary>
    public void Terminate()
    {
        Process? target;
        TaskRun[] waitingFor;
        lock (gate)
        {
            if (!running)
            {
                return;
            }

            terminated = true;
            target = process;
            waitingFor = [.. prerequisiteRuns];
        }

        Kill(target);
        Array.ForEach(waitingFor, static run => run.Terminate());
    }

    internal async Task ExecuteAsync(TaskRun? previous, PrerequisiteStarter? startPrerequisite = null)
    {
        try
        {
            await WaitForAsync(previous).ConfigureAwait(false);
            if (!WasTerminated && await RunPrerequisitesAsync(startPrerequisite).ConfigureAwait(false) && !WasTerminated)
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

    // Runs the task's prerequisites to their end; false when one failed or was stopped, so the task must not start.
    async Task<bool> RunPrerequisitesAsync(PrerequisiteStarter? start)
    {
        if (Definition.Prerequisites is not { Count: > 0 } prerequisites || start is null)
        {
            return true;
        }

        if (Definition.PrerequisitesInParallel)
        {
            var runs = prerequisites.Select(prerequisite => StartPrerequisite(prerequisite, start)).OfType<TaskRun>().ToList();
            await Task.WhenAll(runs.Select(static run => run.Completion)).ConfigureAwait(false);
            var succeeded = runs.Select(Succeeded).ToList();
            return succeeded.All(static ok => ok) && runs.Count == prerequisites.Count;
        }

        foreach (var prerequisite in prerequisites)
        {
            if (StartPrerequisite(prerequisite, start) is not { } run)
            {
                return false;
            }

            await run.Completion.ConfigureAwait(false);
            if (!Succeeded(run))
            {
                return false;
            }
        }

        return true;
    }

    TaskRun? StartPrerequisite(WorkspaceTask prerequisite, PrerequisiteStarter start)
    {
        if (WasTerminated)
        {
            return null;
        }

        if (prerequisite.Id == Definition.Id || Ancestry.Contains(prerequisite.Id))
        {
            Add($"Prerequisite \"{prerequisite.Label}\" depends on \"{Definition.Label}\" in turn; "
                + $"\"{Definition.Label}\" did not start.", true);
            return null;
        }

        Add($"Running prerequisite \"{prerequisite.Label}\"…", false);
        var ancestry = new List<string>(Ancestry) { Definition.Id };
        var run = Context.GetOrStart(prerequisite, () => start(prerequisite, Context, ancestry));
        bool stop;
        lock (gate)
        {
            prerequisiteRuns.Add(run);
            stop = terminated;
        }

        if (stop)
        {
            run.Terminate();
        }

        return run;
    }

    bool Succeeded(TaskRun run)
    {
        if (run.ExitCode == 0 && !run.WasTerminated)
        {
            return true;
        }

        if (!WasTerminated)
        {
            var how = run.WasTerminated ? "was stopped" : $"failed with exit code {run.ExitCode}";
            Add($"Prerequisite \"{run.Definition.Label}\" {how}; \"{Definition.Label}\" did not start.", true);
        }

        return false;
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

        ForceColors(start, launch.Environment);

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

        // A stop can miss a process forked while it ran, which then holds the output open: a stopped run whose own
        // process has exited waits only one more round for it.
        var drained = child.WaitForExitAsync();
        var exitedAfterStop = false;
        while (await Task.WhenAny(drained, Task.Delay(DrainGrace)).ConfigureAwait(false) != drained)
        {
            if (exitedAfterStop)
            {
                break;
            }

            exitedAfterStop = WasTerminated && child.HasExited;
        }

        Finish(child.ExitCode);
    }

    // A redirected program writes no colors unless asked; what the user or the task already set wins.
    static void ForceColors(ProcessStartInfo start, IReadOnlyDictionary<string, string>? own)
    {
        if (start.Environment.ContainsKey("NO_COLOR"))
        {
            return;
        }

        start.Environment.TryAdd("DOTNET_SYSTEM_CONSOLE_ALLOW_ANSI_COLOR_REDIRECTION", "1");
        start.Environment.TryAdd("FORCE_COLOR", "1");
        start.Environment.TryAdd("CLICOLOR_FORCE", "1");
        if (own?.ContainsKey("TERM") != true
            && (!start.Environment.TryGetValue("TERM", out var terminal) || terminal is null or "" or "dumb"))
        {
            start.Environment["TERM"] = "xterm-256color";
        }
    }

    void AddRaw(string? raw, bool isError)
    {
        if (raw is not null)
        {
            var (text, spans) = (isError ? errorParser : outputParser).Parse(raw);
            Add(text, spans, isError);
        }
    }

    void Add(string text, bool isError) => Add(text, [], isError);

    void Add(string text, IReadOnlyList<ConsoleSpan> spans, bool isError)
    {
        var links = ConsoleLinks.Find(text, Definition.Launch.WorkingDirectory);
        var line = TaskOutputLine.From(new ConsoleLine(text, spans, links), isError);
        lock (gate)
        {
            lines.Add(line);
            if (lines.Count > MaxLines)
            {
                dropped += lines.Count - MaxLines;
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
