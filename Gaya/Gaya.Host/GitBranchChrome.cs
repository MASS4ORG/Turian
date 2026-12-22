using System.Numerics;

namespace Gaya.Host;

/// <summary>
/// The worktree and branch selector after the project switcher. The worktree list opens another working copy here or in
/// a new window; the branch list switches to, creates or filters branches, and its second tab holds the stashes.
/// </summary>
/// <param name="model">The Git state and operations of the workspace.</param>
/// <param name="workspace">The open folder, which may be below the repository's root.</param>
/// <param name="opener">Opens a worktree.</param>
/// <param name="localization">Translates the text; null leaves it in English.</param>
public sealed partial class GitBranchChrome(GitModel model, IWorkspaceContext workspace, IWorkspaceOpener opener,
    IShellLocalization? localization = null) : IChromeItem
{
    /// <summary>The chrome id the host registers the selector under.</summary>
    public const string ChromeId = "gaya.git.selector";

    /// <summary>The id of the selector's node and the start of its parts' ids.</summary>
    public const string NodeId = "git/selector";

    readonly GitPanelFrame frame = new(model);
    string? loadedRoot;
    bool worktreesOpen;
    bool branchesOpen;
    bool close;
    Vector2 popupPosition;
    int tab;
    string filter = string.Empty;
    string? error;
    Task<GitOutcome>? running;
    GitStash? dropping;

    static ThemeTokens Theme => ThemeTokens.Current;
    static float RowHeight => Theme.Scale(26);
    static float TallRow => Theme.Scale(40);
    static float MenuWidth => Theme.Scale(400);

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var snapshot = frame.Read(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(gui, snapshot.State);
        }

        if (snapshot.State is not { Phase: GitPhase.Ready, Root: { } root, Status: { } status })
        {
            return;
        }

        var view = snapshot.Branches;
        using (gui.Node(-1, RowHeight, NodeId).Width(Size.FitContent()).Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Enter())
        {
            if (Anchor(gui, Icons.GitWorktree, WorktreeName(view.Worktrees, root), NodeId + "/worktree"))
            {
                worktreesOpen = Toggle(worktreesOpen);
            }

            gui.DrawText("/", Theme.Text(12), Theme.InkDim, centerInRect: false);
            if (Anchor(gui, Icons.GitBranch, status.Branch ?? status.Oid?[..7] ?? "?", NodeId + "/branch"))
            {
                branchesOpen = Toggle(branchesOpen);
            }
        }

        gui.Popup(ref worktreesOpen, () => WorktreeMenu(gui, view), position: popupPosition).Width(MenuWidth)
            .Height(Math.Clamp(view.Worktrees.Count, 1, 10) * TallRow + Theme.Scale(20));
        gui.Popup(ref branchesOpen, () => BranchMenu(gui, view, status), position: popupPosition).Width(MenuWidth)
            .Height(Theme.Scale(420));

        // A popup writes its own state back after its content ran, so an entry can only ask it to close.
        (worktreesOpen, branchesOpen, close) = (worktreesOpen && !close, branchesOpen && !close, false);
        DropDialog(gui);
        if (running is not null || view.IsLoading)
        {
            gui.RequestFrame();
        }
    }

    bool Toggle(bool open)
    {
        (filter, error) = (string.Empty, null);
        if (!open)
        {
            _ = model.LoadBranchesAsync();
        }

        return !open;
    }

    void Prepare(Gui gui, GitState state)
    {
        if (state.Phase != GitPhase.Ready || state.Status is null)
        {
            (worktreesOpen, branchesOpen, loadedRoot) = (false, false, null);
            return;
        }

        if (loadedRoot != state.Root)
        {
            loadedRoot = state.Root;
            _ = model.LoadBranchesAsync();
        }

        if (model.TakeBranchPickerRequest() && !branchesOpen)
        {
            tab = 0;
            popupPosition = new Vector2(Math.Max(0, (gui.ScreenRect.W - MenuWidth) / 2), Theme.Scale(Theme.MenuHeight));
            branchesOpen = Toggle(false);
        }

        if (running is { IsCompleted: true } completed)
        {
            running = null;
            var outcome = completed.GetAwaiter().GetResult();
            error = outcome.Succeeded ? null : outcome.Message;
            branchesOpen &= !outcome.Succeeded;
        }
    }

    // The main worktree usually carries the project's own name, which already stands to the left.
    string WorktreeName(IReadOnlyList<GitWorktree> worktrees, string root) =>
        worktrees.Count == 0 || worktrees[0].IsCurrent ? T(L("main")) : RecentWorkspacesChrome.TitleOf(root);

    bool Anchor(Gui gui, string icon, string label, string id)
    {
        using (gui.Node(-1, RowHeight, id).Width(Size.FitContent()).Direction(Axis.Horizontal).Padding(8, 0).Gap(5)
                   .AlignContentY(0.5f).Enter())
        {
            gui.Icon(gui.ResolveIcon(icon), Theme.Text(12), null, 0.8f);
            gui.DrawText(label, Theme.Text(12), centerInRect: false);
            if (!Activated(gui))
            {
                return false;
            }

            var anchor = gui.CurrentNode.Rect;
            popupPosition = new Vector2(Math.Clamp(anchor.X, 0, Math.Max(0, gui.ScreenRect.W - MenuWidth)),
                anchor.Y + anchor.H);
            return true;
        }
    }

    void WorktreeMenu(Gui gui, GitBranchesView view)
    {
        using (gui.Node(-1, -1, NodeId + "/worktrees").Expand().Direction(Axis.Vertical).Enter())
        {
            gui.ScrollY();
            foreach (var worktree in view.Worktrees)
            {
                using (Row(gui, $"{NodeId}/worktree/{worktree.Path}").Enter())
                {
                    if (TextRow(gui, worktree.IsCurrent ? Icons.Check : Icons.GitWorktree,
                            RecentWorkspacesChrome.TitleOf(worktree.Path),
                            $"{worktree.Branch ?? T(L("detached HEAD"))} • {worktree.Path}", $"{NodeId}/worktree/{worktree.Path}/open"))
                    {
                        close = true;
                        if (!worktree.IsCurrent)
                        {
                            opener.Open(FolderIn(worktree));
                        }
                    }

                    if (!worktree.IsCurrent && Action(gui, Icons.External, T(L("Open in a new window")),
                            $"{NodeId}/worktree/{worktree.Path}/window"))
                    {
                        close = true;
                        opener.OpenInNewWindow(FolderIn(worktree));
                    }
                }
            }
        }
    }

    // A project below the repository's root opens at the same place of the other working copy when it is there.
    string FolderIn(GitWorktree worktree)
    {
        if (workspace.RootPath is not { } open || model.State.Root is not { } root)
        {
            return worktree.Path;
        }

        var below = Path.GetRelativePath(root, open);
        var folder = Path.GetFullPath(Path.Combine(worktree.Path, below));
        return !below.StartsWith("..", StringComparison.Ordinal) && Directory.Exists(folder) ? folder : worktree.Path;
    }

    static LayoutNode Row(Gui gui, string id) =>
        gui.Node(-1, TallRow, id).ExpandWidth().Direction(Axis.Horizontal).AlignContentY(0.5f);

    // An icon, a title and a dim second line; true when it was clicked.
    static bool TextRow(Gui gui, string icon, string title, string detail, string id)
    {
        using (gui.Node(-1, TallRow, id).ExpandWidth().Direction(Axis.Horizontal).Gap(8).Padding(8, 0)
                   .AlignContentY(0.5f).Enter())
        {
            gui.ClipContent();
            gui.Icon(gui.ResolveIcon(icon), Theme.Text(13), null, 0.8f);
            using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(2).Enter())
            {
                gui.DrawText(title, Theme.Text(12), Theme.Ink, centerInRect: false);
                gui.DrawText(detail, Theme.Text(11), Theme.InkDim, centerInRect: false);
            }

            return Activated(gui);
        }
    }

    static bool Activated(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return false;
        }

        var interaction = gui.GetInteractable();
        if (interaction.OnHover())
        {
            gui.DrawBackgroundRect(Theme.Hover, 2);
        }

        return interaction.OnClick();
    }

    static bool Action(Gui gui, string icon, string tooltip, string id)
    {
        using (gui.Node(RowHeight, RowHeight, id).AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            gui.Icon(gui.ResolveIcon(icon), Theme.Text(11), null, 0.7f);
            gui.Tooltip(gui.CurrentNode, tooltip, maxWidth: 400);
            return Activated(gui);
        }
    }
}
