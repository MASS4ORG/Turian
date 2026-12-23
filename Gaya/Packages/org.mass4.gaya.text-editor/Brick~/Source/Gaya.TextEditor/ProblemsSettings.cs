namespace Gaya.TextEditor;

/// <summary>Which problems the Problems panel lists and how.</summary>
[EditorSetting("Problems", Id = PageId)]
public sealed class ProblemsSettings
{
    /// <summary>The stable id of the page.</summary>
    public const string PageId = "gaya.problems";

    /// <summary>Gets or sets whether the solution is analyzed as soon as its folder opens.</summary>
    [EditorSetting("Analyze on open", Description = "Analyze the whole solution when a folder opens. It takes time and memory in a large one.")]
    public bool AnalyzeOnOpen { get; set; }

    /// <summary>Gets or sets what problems are listed under.</summary>
    [EditorSetting("Group by")]
    public ProblemGrouping GroupBy { get; set; }

    /// <summary>Gets or sets whether files are listed under their folders.</summary>
    [EditorSetting("Tree view", Description = "List files under their folders.")]
    public bool TreeView { get; set; }

    /// <summary>Gets or sets whether rules are listed under their severity.</summary>
    [EditorSetting("Group by severity", Description = "Applies when grouping by problem.")]
    public bool BySeverity { get; set; }

    /// <summary>Gets or sets whether the pane with the selected problem's code is shown.</summary>
    [EditorSetting("Details", Description = "Show the code of the selected problem beside the list.")]
    public bool Details { get; set; }

    /// <summary>Gets or sets whether errors are listed.</summary>
    [EditorSetting("Errors")]
    public bool ShowErrors { get; set; } = true;

    /// <summary>Gets or sets whether warnings are listed.</summary>
    [EditorSetting("Warnings")]
    public bool ShowWarnings { get; set; } = true;

    /// <summary>Gets or sets whether suggestions are listed.</summary>
    [EditorSetting("Suggestions")]
    public bool ShowSuggestions { get; set; } = true;

    internal ProblemsViewOptions Options =>
        new(ShowErrors, ShowWarnings, ShowSuggestions, GroupBy, TreeView, BySeverity);
}
