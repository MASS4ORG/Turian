namespace Gaya.Sdk;

/// <summary>Ids of the panels and commands the host contributes for Git.</summary>
public static class GitCommands
{
    /// <summary>Brings the Source Control panel forward.</summary>
    public const string ShowChanges = "gaya.git.showChanges";

    /// <summary>Brings the History tab of the Source Control panel forward.</summary>
    public const string ShowHistory = "gaya.git.showHistory";

    /// <summary>The Source Control panel: the changes with the commit box, and the history.</summary>
    public const string SourceControlPanelId = "gaya.git.changes";

    /// <summary>Reads the repository state again.</summary>
    public const string Refresh = "gaya.git.refresh";

    /// <summary>Stages every unstaged and untracked change.</summary>
    public const string StageAll = "gaya.git.stageAll";

    /// <summary>Commits the staged changes with the message typed in the Source Control panel.</summary>
    public const string Commit = "gaya.git.commit";

    /// <summary>Downloads the remote's new commits without changing the working tree.</summary>
    public const string Fetch = "gaya.git.fetch";

    /// <summary>Fetches and integrates the upstream branch.</summary>
    public const string Pull = "gaya.git.pull";

    /// <summary>Uploads the current branch to its upstream.</summary>
    public const string Push = "gaya.git.push";

    /// <summary>Opens the branch list to switch to or create a branch.</summary>
    public const string Branches = "gaya.git.branches";

    /// <summary>Stops the Git operation that is running.</summary>
    public const string Cancel = "gaya.git.cancel";
}
