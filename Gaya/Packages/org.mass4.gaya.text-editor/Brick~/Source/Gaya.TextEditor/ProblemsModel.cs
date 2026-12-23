namespace Gaya.TextEditor;

/// <summary>One diagnostic of a file, placed in its text.</summary>
/// <param name="Severity">How serious it is: an error, a warning or information.</param>
/// <param name="Message">What is wrong, on one line.</param>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column.</param>
public sealed record Problem(DiagnosticSeverity Severity, string Message, int Line, int Column);

/// <summary>The diagnostics of one open file, most urgent and earliest first.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Label">The path shown, relative to the workspace when the file is inside it.</param>
/// <param name="Problems">The diagnostics, by severity then position.</param>
public sealed record ProblemGroup(string Path, string Label, IReadOnlyList<Problem> Problems)
{
    /// <summary>How many errors the file has.</summary>
    public int Errors => Problems.Count(static problem => problem.Severity == DiagnosticSeverity.Error);

    /// <summary>How many warnings the file has.</summary>
    public int Warnings => Problems.Count(static problem => problem.Severity == DiagnosticSeverity.Warning);
}

/// <summary>
/// The diagnostics of every open text document, grouped by file: whatever feeds an editor's diagnostics, a language
/// server's pushed or pulled ones and the local JSON and XML checks alike, shows up here. Hints are left out, as they
/// only fade code. Call <see cref="Update"/> on the UI thread each frame; it rebuilds only what changed.
/// </summary>
/// <param name="documents">The open documents.</param>
/// <param name="workspace">The workspace whose root the file labels are relative to, or null for full paths.</param>
public sealed class ProblemsModel(OpenTextDocuments documents, IWorkspaceContext? workspace = null)
{
    readonly Dictionary<TextWorkspaceDocument, Cached> cache = [];
    IReadOnlyList<ProblemGroup> groups = [];
    bool rebuild = true;

    sealed record Cached(IReadOnlyList<TextDiagnostic> Source, int Version, ProblemGroup? Group);

    /// <summary>The files with problems, by label.</summary>
    public IReadOnlyList<ProblemGroup> Groups => groups;

    /// <summary>How many errors the open documents have.</summary>
    public int Errors { get; private set; }

    /// <summary>How many warnings the open documents have.</summary>
    public int Warnings { get; private set; }

    /// <summary>How many informational diagnostics the open documents have.</summary>
    public int Infos { get; private set; }

    /// <summary>How many documents are open, with or without problems.</summary>
    public int DocumentCount { get; private set; }

    /// <summary>Looks at the open documents and rebuilds the groups when a document's diagnostics, text, or the set of
    /// documents changed.</summary>
    public void Update()
    {
        var open = documents.All;
        DocumentCount = open.Count;
        foreach (var stale in cache.Keys.Where(document => !open.Contains(document)).ToList())
        {
            cache.Remove(stale);
            rebuild = true;
        }

        foreach (var document in open)
        {
            var state = document.State;
            if (cache.TryGetValue(document, out var known) && ReferenceEquals(known.Source, state.Diagnostics)
                && known.Version == state.Document.Version)
            {
                continue;
            }

            cache[document] = new Cached(state.Diagnostics, state.Document.Version, GroupOf(document));
            rebuild = true;
        }

        if (rebuild)
        {
            rebuild = false;
            Rebuild();
        }
    }

    ProblemGroup? GroupOf(TextWorkspaceDocument document)
    {
        var buffer = document.State.Document.Buffer;
        var problems = new List<Problem>();
        foreach (var diagnostic in document.State.Diagnostics)
        {
            if (diagnostic.Severity == DiagnosticSeverity.Hint || diagnostic.Start < 0
                || diagnostic.Start > buffer.Length)
            {
                continue;
            }

            var line = buffer.LineOf(diagnostic.Start);
            var column = diagnostic.Start - buffer.LineStart(line);
            problems.Add(new Problem(diagnostic.Severity, FirstLine(diagnostic.Message), line + 1, column + 1));
        }

        if (problems.Count == 0)
        {
            return null;
        }

        problems = [.. problems.OrderByDescending(static problem => problem.Severity)
            .ThenBy(static problem => problem.Line)
            .ThenBy(static problem => problem.Column)];
        return new ProblemGroup(document.SourcePath, SourcePaths.Label(document.SourcePath, workspace?.RootPath),
            problems);
    }

    void Rebuild()
    {
        groups = [.. cache.Values.Select(static item => item.Group).OfType<ProblemGroup>()
            .OrderBy(static group => group.Label, StringComparer.OrdinalIgnoreCase)];
        Errors = groups.Sum(static group => group.Errors);
        Warnings = groups.Sum(static group => group.Warnings);
        Infos = groups.Sum(static group => group.Problems.Count) - Errors - Warnings;
    }

    static string FirstLine(string message)
    {
        var end = message.IndexOfAny(['\r', '\n']);
        return end < 0 ? message : message[..end];
    }
}
