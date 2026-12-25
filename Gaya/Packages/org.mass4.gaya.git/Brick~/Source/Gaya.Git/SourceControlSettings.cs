namespace Gaya.Git;

/// <summary>What a double click on a changed file opens.</summary>
public enum GitDoubleClick
{
    /// <summary>The comparison with the last version, which stays open.</summary>
    Diff,

    /// <summary>The file itself.</summary>
    File,
}

/// <summary>How the Source Control panel lists the changed files and what it opens.</summary>
[EditorSetting("Source Control", Id = PageId)]
public sealed class SourceControlSettings
{
    /// <summary>The stable id of the page.</summary>
    public const string PageId = "gaya.sourceControl";

    /// <summary>Gets or sets whether files are listed under their folders.</summary>
    [EditorSetting("Tree view", Description = "List changed files under their folders.")]
    public bool TreeView { get; set; } = true;

    /// <summary>Gets or sets how changed files are divided into groups.</summary>
    [EditorSetting("Group by")]
    public GitGrouping GroupBy { get; set; }

    /// <summary>Gets or sets what a double click on a changed file opens.</summary>
    [EditorSetting("Double-click opens", Description = "A deleted file always opens as a diff.")]
    public GitDoubleClick DoubleClick { get; set; }
}
