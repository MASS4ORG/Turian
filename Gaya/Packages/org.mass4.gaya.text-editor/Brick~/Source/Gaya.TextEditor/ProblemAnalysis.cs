using Microsoft.Extensions.Logging.Abstractions;

namespace Gaya.TextEditor;

/// <summary>Where an analysis of the workspace stands.</summary>
public enum AnalysisState
{
    /// <summary>Nothing runs and nothing was found yet.</summary>
    Idle,

    /// <summary>An analysis runs.</summary>
    Running,

    /// <summary>The results of the last analysis are there.</summary>
    Done,

    /// <summary>The last analysis failed; earlier results are kept.</summary>
    Failed,
}

/// <summary>
/// Runs the analysis of the whole workspace, one at a time and off the UI thread, and keeps what the last finished run
/// found. A change of the workspace drops the run and the results. Members are for the UI thread.
/// </summary>
/// <param name="source">What analyzes, or null when nothing can.</param>
/// <param name="tasks">Where the host lists background work, or null to run it on the thread pool.</param>
/// <param name="workspace">The workspace that is analyzed.</param>
/// <param name="notifications">Where a failure is told.</param>
/// <param name="logger">Where a failure is logged.</param>
public sealed class ProblemAnalysis(IWorkspaceProblemSource? source = null, IBackgroundTasks? tasks = null,
    IWorkspaceContext? workspace = null, INotifications? notifications = null, ILogger? logger = null)
{
    readonly Dictionary<string, IReadOnlyList<Problem>> results =
        new(StringComparer.FromComparison(SourcePaths.Comparison));

    readonly ILogger log = logger ?? NullLogger.Instance;
    string? root = workspace?.RootPath;
    Run? run;

    sealed class Run : IProgress<BackgroundProgress>
    {
        public CancellationTokenSource Cancellation { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
        public IReadOnlyList<FileProblems>? Files { get; set; }
        public IProgress<BackgroundProgress>? Host { get; set; }
        public volatile string Text = string.Empty;

        public void Report(BackgroundProgress value)
        {
            var percent = value.Fraction is { } fraction ? $"{fraction * 100f:0}%" : string.Empty;
            Text = $"{value.Detail} {percent}".Trim();
            Host?.Report(value);
        }
    }

    /// <summary>Whether the open workspace can be analyzed.</summary>
    public bool CanAnalyze => source?.CanAnalyze == true;

    /// <summary>Where the analysis stands.</summary>
    public AnalysisState State { get; private set; }

    /// <summary>What the running analysis reports, or empty.</summary>
    public string Progress => run?.Text ?? string.Empty;

    /// <summary>Whether a run finished in this workspace.</summary>
    public bool HasResults { get; private set; }

    /// <summary>Whether an analysis was asked for in this workspace.</summary>
    public bool Requested { get; private set; }

    /// <summary>Changes whenever <see cref="Results"/> does.</summary>
    public int Version { get; private set; }

    /// <summary>The problems of each analyzed file that has some, by absolute path.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<Problem>> Results => results;

    /// <summary>Starts an analysis, unless one runs or nothing can be analyzed.</summary>
    public void Start()
    {
        Update();
        if (run is not null || !CanAnalyze)
        {
            return;
        }

        var started = new Run();
        var token = started.Cancellation.Token;
        async Task Work(IProgress<BackgroundProgress> host, CancellationToken cancellation)
        {
            started.Host = host;
            started.Files = await source!.AnalyzeAsync(started, cancellation).ConfigureAwait(false);
        }

        var label = $"Analyze {Path.GetFileName(Path.TrimEndingDirectorySeparator(root ?? string.Empty))}".TrimEnd();
        started.Task = tasks is null
            ? Task.Run(() => Work(new Progress<BackgroundProgress>(), token), token)
            : tasks.RunAsync(label, Work, token);
        _ = started.Task.ContinueWith(_ => started.Cancellation.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        (run, State, Requested) = (started, AnalysisState.Running, true);
    }

    /// <summary>Starts the first analysis of the workspace; does nothing after one was asked for.</summary>
    public void StartOnce()
    {
        Update();
        if (!Requested)
        {
            Start();
        }
    }

    /// <summary>Cancels the running analysis; the results of the last finished one stay.</summary>
    public void Stop()
    {
        if (run is not { } running)
        {
            return;
        }

        run = null;
        State = Settled;
        Cancel(running);
    }

    /// <summary>Takes over a finished run and drops everything when the workspace changed.</summary>
    public void Update()
    {
        if (!string.Equals(root, workspace?.RootPath, SourcePaths.Comparison))
        {
            Stop();
            root = workspace?.RootPath;
            results.Clear();
            (State, HasResults, Requested) = (AnalysisState.Idle, false, false);
            Version++;
        }

        if (run is not { Task.IsCompleted: true } done)
        {
            return;
        }

        run = null;
        if (done.Task.IsFaulted)
        {
            var error = done.Task.Exception.GetBaseException();
            log.LogWarning(error, "Analyzing the workspace failed");
            notifications?.Show($"Analysis failed: {error.Message}", StatusKind.Error);
            State = AnalysisState.Failed;
        }
        else if (done.Task.IsCanceled || done.Files is not { } files)
        {
            State = Settled;
        }
        else
        {
            Apply(files);
        }
    }

    /// <summary>Replaces what the last run found for one file.</summary>
    internal void Replace(string path, IReadOnlyList<Problem> problems)
    {
        var full = Path.GetFullPath(path);
        if (problems.Count > 0)
        {
            results[full] = problems;
        }
        else
        {
            results.Remove(full);
        }

        Version++;
    }

    AnalysisState Settled => HasResults ? AnalysisState.Done : AnalysisState.Idle;

    // The token source is disposed once the task ended, which can be before the workspace changed.
    static void Cancel(Run running)
    {
        if (!running.Task.IsCompleted)
        {
            running.Cancellation.Cancel();
        }
    }

    void Apply(IReadOnlyList<FileProblems> files)
    {
        results.Clear();
        foreach (var file in files)
        {
            var problems = file.Problems.Where(static problem => problem.Severity != DiagnosticSeverity.Hint).ToList();
            if (problems.Count > 0)
            {
                results[Path.GetFullPath(file.Path)] = problems;
            }
        }

        (State, HasResults) = (AnalysisState.Done, true);
        Version++;
    }
}
