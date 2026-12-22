using System.Globalization;

namespace Gaya.Host;

/// <summary>The context menu of a row and the confirmations of what cannot be undone.</summary>
public sealed partial class SourceControlPanel
{
    const int MaxListedPaths = 12;

    GitChangeRow? menuRow;
    bool menuOpen;
    GitSelection? pending;
    GitConflictSide? pendingSide;
    bool abortOpen;

    void Menus(Gui gui)
    {
        if (menuRow is { } row)
        {
            var idle = frame.Read(gui).Activity is null;
            gui.ContextMenu(ref menuOpen, menu => RowMenu(gui, menu, row, idle), id: PanelId + "/menu");
        }
    }

    void RowMenu(Gui gui, ContextMenuBuilder menu, GitChangeRow row, bool idle)
    {
        if (row.Changes.Any(static change => change.Area == GitArea.Conflict))
        {
            menu.Item(T(L("Mark Resolved")), () => ToggleStaged(row), idle)
                .Item(T(L("Use Current…")), () => AskSide(row, GitConflictSide.Current), idle)
                .Item(T(L("Use Incoming…")), () => AskSide(row, GitConflictSide.Incoming), idle);
        }
        else
        {
            menu.Item(row.Staging == GitStaging.All ? T(L("Unstage")) : T(L("Stage")), () => ToggleStaged(row), idle)
                .Item(T(L("Discard Changes…")), () => AskDiscard(row), idle);
        }

        if (row.Path is not { } path)
        {
            return;
        }

        var untracked = row.Changes.All(static change => change.Area == GitArea.Untracked);
        var exists = model.AbsolutePath(path) is { } full && File.Exists(full);
        menu.Separator()
            .Item(T(L("Unstaged Changes")), () => OpenDiff(row, keep: true, GitDiffSource.Unstaged),
                row.Changes.Any(static change => change.Area is GitArea.Unstaged or GitArea.Untracked))
            .Item(T(L("Staged Changes")), () => OpenDiff(row, keep: true, GitDiffSource.Staged),
                row.Changes.Any(static change => change.Area == GitArea.Staged))
            .Separator()
            .Item(T(L("Copy Path")), () => gui.Input.SetClipboardText(model.AbsolutePath(path) ?? path))
            .Item(T(L("Copy Relative Path")), () => gui.Input.SetClipboardText(path))
            .Separator()
            .Item(T(L("Add to .gitignore")), () => Ignore(row, GitIgnoreFile.Shared), idle && untracked)
            .Item(T(L("Add to .git/info/exclude")), () => Ignore(row, GitIgnoreFile.Local), idle && untracked)
            .Separator()
            .Item(T(L("Open Diff")), () => OpenDiff(row, keep: true))
            .Item(T(L("View File")), () => Open(path), exists && opener is not null)
            .Item(T(L("View File History")), () =>
            {
                _ = model.ShowHistoryOfAsync(path);
                tab = GitTab.History;
            }, !untracked);
    }

    void Ignore(GitChangeRow row, GitIgnoreFile file)
    {
        if (model.State.Root is { } root)
        {
            _ = model.IgnoreAsync(new GitSelection(root, row.Changes), file);
        }
    }

    static bool CanDiscard(GitChange change) => change.Area != GitArea.Conflict;

    void AskDiscard(GitChangeRow row)
    {
        if (model.State.Root is { } root)
        {
            (pending, pendingSide) = (new GitSelection(root, row.Changes), null);
        }
    }

    void AskSide(GitChangeRow row, GitConflictSide side)
    {
        if (model.State.Root is { } root)
        {
            (pending, pendingSide) = (new GitSelection(root,
                [.. row.Changes.Where(static change => change.Area == GitArea.Conflict)]), side);
        }
    }

    void Dialogs(Gui gui, GitState state)
    {
        if (pending is not null)
        {
            var open = true;
            gui.Dialog(ref open, pendingSide is null ? T(L("Discard changes")) : T(L("Resolve conflicts")),
                () => PendingBody(gui), () => PendingFooter(gui), id: PanelId + "/discardDialog").Width(Theme.Scale(520f));
            if (!open || !string.Equals(pending?.Root, state.Root, StringComparison.Ordinal))
            {
                pending = null;
            }
        }

        if (abortOpen)
        {
            var open = true;
            gui.Dialog(ref open, T(L("Abort")), () => gui.Label(
                    T(L("Return to the state before it started? Conflicts resolved so far are lost."))),
                () => AbortFooter(gui), id: PanelId + "/abortDialog").Width(Theme.Scale(520f));
            abortOpen &= open && state.Status is { Operation: not GitOperation.None };
        }
    }

    void AbortFooter(Gui gui)
    {
        if (gui.Button(T(L("Abort")), classes: ["primary"], id: PanelId + "/abortConfirm"))
        {
            abortOpen = false;
            _ = model.AbortAsync();
        }

        if (gui.Button(T(L("Cancel")), id: PanelId + "/abortCancel"))
        {
            abortOpen = false;
        }
    }

    // What happens to each path, in the words of the confirmation.
    List<(string Action, string Path)> PendingPaths(GitSelection selection)
    {
        if (pendingSide is not null)
        {
            return [.. selection.Changes.Select(change => (T(L("Replace")), change.Path))];
        }

        var plan = GitDiscardPlan.For(selection.Changes);
        return [.. plan.Restore.Select(path => (T(L("Revert")), path)),
            .. plan.Delete.Select(path => (T(L("Delete")), path))];
    }

    string PendingQuestion() => pendingSide switch
    {
        GitConflictSide.Current => T(L("Use the current version of {0} file(s)? Merging done in them is lost.")),
        GitConflictSide.Incoming => T(L("Use the incoming version of {0} file(s)? Merging done in them is lost.")),
        _ => T(L("Discard the changes of {0} file(s)? This cannot be undone.")),
    };

    void PendingBody(Gui gui)
    {
        if (pending is not { } selection)
        {
            return;
        }

        var paths = PendingPaths(selection);
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Enter())
        {
            gui.Label(string.Format(CultureInfo.CurrentCulture, PendingQuestion(), paths.Count));
            foreach (var (action, path) in paths.Take(MaxListedPaths))
            {
                gui.Label($"{action}  {path}");
            }

            if (paths.Count > MaxListedPaths)
            {
                gui.Label(string.Format(CultureInfo.CurrentCulture, T(L("… and {0} more")), paths.Count - MaxListedPaths));
            }
        }
    }

    void PendingFooter(Gui gui)
    {
        var confirm = pendingSide is null ? T(L("Discard")) : T(L("Replace"));
        if (gui.Button(confirm, classes: ["primary"], id: PanelId + "/discardConfirm") && pending is { } selection)
        {
            pending = null;
            _ = pendingSide is { } side ? model.ResolveAsync(selection, side) : model.DiscardAsync(selection);
        }

        if (gui.Button(T(L("Cancel")), id: PanelId + "/discardCancel"))
        {
            pending = null;
        }
    }
}
