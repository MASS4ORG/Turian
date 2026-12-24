namespace Gaya.TextEditor.Tests;

/// <summary>Stand-ins shared by the Problems tests.</summary>
static class ProblemsFixtures
{
    public sealed class Workspace(string? root) : IWorkspaceContext
    {
        public string? RootPath { get; set; } = root;

        public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

        public event Action? Changed
        {
            add { }
            remove { }
        }
    }

    public sealed class Source : IWorkspaceProblemSource
    {
        public TaskCompletionSource<IReadOnlyList<FileProblems>> Result { get; private set; } = new();

        public int Runs { get; private set; }

        public CancellationToken Cancellation { get; private set; }

        public bool CanAnalyze { get; set; } = true;

        public Task<IReadOnlyList<FileProblems>> AnalyzeAsync(IProgress<BackgroundProgress> progress,
            CancellationToken cancellation)
        {
            Runs++;
            Cancellation = cancellation;
            Result = new TaskCompletionSource<IReadOnlyList<FileProblems>>();
            progress.Report(new BackgroundProgress(0.5f, "Checking"));
            return Result.Task;
        }
    }

    /// <summary>Runs the work on the calling thread, so a test controls when it ends.</summary>
    public sealed class Inline : IBackgroundTasks
    {
        public List<string> Labels { get; } = [];

        public Task RunAsync(string label, Func<IProgress<BackgroundProgress>, CancellationToken, Task> work,
            CancellationToken cancellation = default)
        {
            Labels.Add(label);
            return work(new Progress<BackgroundProgress>(), cancellation);
        }
    }

    public sealed class FakeRun(string? directory) : ITaskRun
    {
        public List<string> Lines { get; } = [];

        public List<long> Reads { get; } = [];

        public WorkspaceTask Definition { get; } = new("build", "Build", WorkspaceTaskGroup.Build,
            new ProcessLaunch("dotnet", [], directory, null));

        public IReadOnlyList<string> ReadLines(long from, out long next)
        {
            Reads.Add(from);
            next = Lines.Count;
            return [.. Lines.Skip((int)from)];
        }
    }

    public sealed class FakeRuns(params ITaskRun[] runs) : ITaskRuns
    {
        public IReadOnlyList<ITaskRun> Latest { get; set; } = runs;
    }

    public static Problem Error(string message, int line = 1, string code = "") =>
        new(DiagnosticSeverity.Error, message, line, 1) { Code = code };

    public static Problem Warning(string message, int line = 1, string code = "") =>
        new(DiagnosticSeverity.Warning, message, line, 1) { Code = code };

    public static Problem Suggestion(string message, int line = 1, string code = "") =>
        new(DiagnosticSeverity.Information, message, line, 1) { Code = code };

    public static ProblemGroup Group(string label, params Problem[] problems) => new("/w/" + label, label, problems);
}
