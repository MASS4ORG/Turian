namespace Gaya.TextEditor;

/// <summary>One diagnostic of a file, placed in its text.</summary>
/// <param name="Severity">How serious it is: an error, a warning or information, which is shown as a suggestion.</param>
/// <param name="Message">What is wrong, on one line, without the code.</param>
/// <param name="Line">The 1-based line.</param>
/// <param name="Column">The 1-based column.</param>
public sealed record Problem(DiagnosticSeverity Severity, string Message, int Line, int Column)
{
    /// <summary>The code of the rule, such as <c>CS0168</c>, or empty when the source gives none.</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>Where the rule is documented, or null.</summary>
    public string? HelpLink { get; init; }
}

/// <summary>The diagnostics one file has.</summary>
/// <param name="Path">The absolute path of the file.</param>
/// <param name="Problems">The diagnostics, in no particular order.</param>
public sealed record FileProblems(string Path, IReadOnlyList<Problem> Problems);

/// <summary>Finds the problems of every file of the workspace, open or not; the language server client supplies it.</summary>
public interface IWorkspaceProblemSource
{
    /// <summary>Whether a language of the open workspace can be analyzed.</summary>
    bool CanAnalyze { get; }

    /// <summary>Analyzes the files as they are on disk. Runs on any thread.</summary>
    /// <param name="progress">Where to report how far it is.</param>
    /// <param name="cancellation">Stops the analysis.</param>
    /// <returns>The files that have problems; fails with an exception whose message the user can read.</returns>
    Task<IReadOnlyList<FileProblems>> AnalyzeAsync(IProgress<BackgroundProgress> progress,
        CancellationToken cancellation);
}
