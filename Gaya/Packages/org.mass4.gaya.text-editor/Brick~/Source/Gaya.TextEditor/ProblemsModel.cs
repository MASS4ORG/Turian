namespace Gaya.TextEditor;

/// <summary>The diagnostics of one file, most urgent and earliest first.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Label">The path shown, relative to the workspace when the file is inside it.</param>
/// <param name="Problems">The diagnostics, by severity then position.</param>
public sealed record ProblemGroup(string Path, string Label, IReadOnlyList<Problem> Problems)
{
    /// <summary>How many errors, warnings and suggestions the file has.</summary>
    public ProblemCounts Counts => ProblemCounts.Of(Problems);

    // The groups of the files that have problems, by label, each with its most urgent and earliest problem first.
    internal static IReadOnlyList<ProblemGroup> From(
        IEnumerable<KeyValuePair<string, IReadOnlyList<Problem>>> files, string? root) =>
    [
        .. files.Where(static file => file.Value.Count > 0)
            .Select(file => new ProblemGroup(file.Key, SourcePaths.Label(file.Key, root),
                [.. file.Value.OrderByDescending(static problem => problem.Severity)
                    .ThenBy(static problem => problem.Line)
                    .ThenBy(static problem => problem.Column)]))
            .OrderBy(static group => group.Label, StringComparer.OrdinalIgnoreCase),
    ];
}

/// <summary>How many problems of each severity there are.</summary>
/// <param name="Errors">The errors.</param>
/// <param name="Warnings">The warnings.</param>
/// <param name="Suggestions">The suggestions, which are the informational diagnostics.</param>
public readonly record struct ProblemCounts(int Errors, int Warnings, int Suggestions)
{
    /// <summary>All problems.</summary>
    public int Total => Errors + Warnings + Suggestions;

    /// <summary>Counts problems by severity.</summary>
    /// <param name="problems">The problems.</param>
    /// <returns>The counts.</returns>
    public static ProblemCounts Of(IEnumerable<Problem> problems)
    {
        var (errors, warnings, suggestions) = (0, 0, 0);
        foreach (var problem in problems)
        {
            switch (problem.Severity)
            {
                case DiagnosticSeverity.Error:
                    errors++;
                    break;
                case DiagnosticSeverity.Warning:
                    warnings++;
                    break;
                default:
                    suggestions++;
                    break;
            }
        }

        return new ProblemCounts(errors, warnings, suggestions);
    }
}

/// <summary>
/// The problems of the workspace, by file: the live diagnostics of the open documents merged over the results of the
/// last analysis. Hints are left out, as they only fade code. Call <see cref="Update"/> on the UI thread each frame;
/// it rebuilds only what changed.
/// </summary>
/// <param name="documents">The open documents.</param>
/// <param name="workspace">The workspace whose root the file labels are relative to, or null for full paths.</param>
/// <param name="analysis">The analysis of the whole workspace, or null when there is none.</param>
/// <param name="active">The text document the user works on, or null.</param>
public sealed class ProblemsModel(OpenTextDocuments documents, IWorkspaceContext? workspace = null,
    ProblemAnalysis? analysis = null, Func<TextWorkspaceDocument?>? active = null)
{
    readonly Dictionary<TextWorkspaceDocument, Cached> cache = [];
    int analysisVersion = -1;
    string? activePath;
    bool rebuild = true;

    sealed class Cached
    {
        public required IReadOnlyList<TextDiagnostic> Source { get; set; }
        public required int Version { get; set; }
        public required int FirstVersion { get; init; }
        public IReadOnlyList<Problem> Problems { get; set; } = [];
        public bool Answered { get; set; }
        public bool Wins { get; set; }
    }

    /// <summary>The analysis whose results the files are merged with.</summary>
    public ProblemAnalysis Analysis { get; } = analysis ?? new ProblemAnalysis(workspace: workspace);

    /// <summary>The files with problems, by label.</summary>
    public IReadOnlyList<ProblemGroup> Groups { get; private set; } = [];

    /// <summary>The problems of the active document's file, or null when it has none.</summary>
    public ProblemGroup? ActiveFile { get; private set; }

    /// <summary>The counts of every file in <see cref="Groups"/>.</summary>
    public ProblemCounts Counts { get; private set; }

    /// <summary>How many documents are open, with or without problems.</summary>
    public int DocumentCount { get; private set; }

    /// <summary>Changes whenever <see cref="Groups"/> or <see cref="ActiveFile"/> does.</summary>
    public int Version { get; private set; }

    /// <summary>Looks at the analysis and the open documents and rebuilds the groups when one of them changed.</summary>
    public void Update()
    {
        Analysis.Update();
        var open = documents.All;
        DocumentCount = open.Count;
        Close(open);
        foreach (var document in open)
        {
            Refresh(document);
        }

        var path = active?.Invoke()?.SourcePath;
        if (!rebuild && analysisVersion == Analysis.Version && path == activePath)
        {
            return;
        }

        (rebuild, analysisVersion, activePath) = (false, Analysis.Version, path);
        Rebuild();
    }

    void Close(IReadOnlyList<TextWorkspaceDocument> open)
    {
        foreach (var (document, entry) in cache.Where(pair => !open.Contains(pair.Key)).ToList())
        {
            cache.Remove(document);
            rebuild = true;
            if (Analysis.HasResults && entry.Wins && !document.IsDirty)
            {
                Analysis.Replace(document.SourcePath, entry.Problems);
            }
        }
    }

    void Refresh(TextWorkspaceDocument document)
    {
        var state = document.State;
        var version = state.Document.Version;
        if (!cache.TryGetValue(document, out var entry))
        {
            cache[document] = entry = new Cached
            {
                Source = state.Diagnostics,
                Version = version,
                FirstVersion = version,
                Problems = ProblemsOf(document),
            };
            rebuild = true;
        }
        else if (!ReferenceEquals(entry.Source, state.Diagnostics) || entry.Version != version)
        {
            (entry.Source, entry.Version, entry.Problems) = (state.Diagnostics, version, ProblemsOf(document));
            rebuild = true;
        }

        entry.Answered |= state.Diagnostics.Count > 0;
        var wins = entry.Answered || version != entry.FirstVersion || document.IsDirty;
        rebuild |= wins != entry.Wins;
        entry.Wins = wins;
    }

    static List<Problem> ProblemsOf(TextWorkspaceDocument document)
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
            var code = diagnostic.Code ?? string.Empty;
            problems.Add(new Problem(diagnostic.Severity, MessageOf(diagnostic.Message, code), line + 1, column + 1)
            {
                Code = code,
                HelpLink = diagnostic.HelpLink,
            });
        }

        return problems;
    }

    static string MessageOf(string message, string code)
    {
        var end = message.IndexOfAny(['\r', '\n']);
        var first = end < 0 ? message : message[..end];
        var suffix = $" ({code})";
        return code.Length > 0 && first.EndsWith(suffix, StringComparison.Ordinal) ? first[..^suffix.Length] : first;
    }

    void Rebuild()
    {
        var comparer = StringComparer.FromComparison(SourcePaths.Comparison);
        var files = new Dictionary<string, IReadOnlyList<Problem>>(Analysis.Results, comparer);
        foreach (var (document, entry) in cache)
        {
            if (entry.Wins)
            {
                files[Path.GetFullPath(document.SourcePath)] = entry.Problems;
            }
        }

        Groups = ProblemGroup.From(files, workspace?.RootPath);
        ActiveFile = activePath is null ? null
            : Groups.FirstOrDefault(group => SourcePaths.Same(group.Path, activePath));
        Counts = ProblemCounts.Of(Groups.SelectMany(static group => group.Problems));
        Version++;
    }
}
