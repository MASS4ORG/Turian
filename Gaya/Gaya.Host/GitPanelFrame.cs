namespace Gaya.Host;

/// <summary>The Git data used by both passes of one panel frame.</summary>
sealed record GitPanelSnapshot(GitState State, GitHistoryView History, GitBranchesView Branches, string? Activity,
    GitOutcome? Notice, bool IsAmending, int Version);

/// <summary>Keeps background Git results from changing the panel layout between build and render passes.</summary>
sealed class GitPanelFrame(GitModel model)
{
    Gui? owner;
    long number = -1;
    GitPanelSnapshot? current;

    /// <summary>Reads once per GUI frame, including when the header is drawn before the body.</summary>
    public GitPanelSnapshot Read(Gui gui)
    {
        if (!ReferenceEquals(owner, gui) || number != gui.FrameNumber || current is null)
        {
            owner = gui;
            number = gui.FrameNumber;
            current = model.CapturePanel();
        }
        return current;
    }
}

public sealed partial class GitModel
{
    /// <summary>Captures the panel's related views under their shared lock.</summary>
    internal GitPanelSnapshot CapturePanel()
    {
        lock (gate)
        {
            return new GitPanelSnapshot(state, History, Branches, operation, notice, amending, version);
        }
    }
}
