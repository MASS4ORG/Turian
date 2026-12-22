using System.Globalization;

namespace Gaya.Host;

/// <summary>The rows above and below the list of changes.</summary>
public sealed partial class SourceControlPanel
{
    const int MaxNoticeLines = 4;

    readonly SplitMenu syncMenu = new();
    readonly SplitMenu commitMenu = new();

    // Breaks onto more lines instead of cutting buttons off, because the panel usually sits in a narrow side dock.
    static LayoutNode Strip(Gui gui, string id) => gui.Node(-1, -1, PanelId + id).ExpandWidth()
        .Direction(Axis.Horizontal).Wrap(0).Gap(Theme.Scale(Theme.Gap)).AlignContentY(0.5f);

    void Summary(Gui gui, GitStatus status)
    {
        var files = GitFile.From(status);
        var idle = frame.Read(gui).Activity is null;
        using (Strip(gui, "/summary").Enter())
        {
            if (files.Count > 0)
            {
                gui.DrawText(string.Format(CultureInfo.CurrentCulture, T(L("{0} changed")), files.Count),
                    Theme.Text(12f), Theme.InkDim, centerInRect: false);
            }

            if (status.Lines is { Uncommitted.Count: > 0 } counts)
            {
                GitPanelParts.Lines(gui, counts.Uncommitted.Values.Aggregate(default(GitLines),
                    static (sum, lines) => sum + lines));
            }

            if (GitFile.StagingOf(status.Changes) == GitStaging.All)
            {
                if (gui.Button(T(L("Unstage All")), enabled: idle, id: PanelId + "/unstageAll"))
                {
                    _ = model.UnstageAllAsync();
                }
            }
            else if (gui.Button(T(L("Stage All")), enabled: idle && files.Count > 0, id: PanelId + "/stageAll"))
            {
                _ = model.StageAllAsync();
            }
        }
    }

    static Content Choice(string label, bool chosen) => (chosen ? "✓  " : "     ") + label;

    void BranchRow(Gui gui, GitStatus status)
    {
        var name = status.Branch ?? string.Format(CultureInfo.CurrentCulture, T(L("HEAD detached at {0}")),
            status.Oid is { Length: >= 7 } oid ? oid[..7] : "?");
        var initial = status.Oid is null ? "  " + T(L("(no commits yet)")) : string.Empty;
        var idle = frame.Read(gui).Activity is null;
        var (label, run) = status switch
        {
            { Behind: > 0 } => ($"{T(L("Pull"))} ↓{status.Behind}", (Func<Task>)model.PullAsync),
            { Ahead: > 0 } => ($"{T(L("Push"))} ↑{status.Ahead}", model.PushAsync),
            _ => (T(L("Fetch")), model.FetchAsync),
        };
        using (Strip(gui, "/branch").Enter())
        {
            if (gui.Button(Content.Row(gui.ResolveIcon(Icons.GitBranch), name + initial).Labeled(name), enabled: idle,
                    id: PanelId + "/branches"))
            {
                model.RequestBranchPicker();
            }

            if (GitPanelParts.Split(gui, label, PanelId + "/sync", idle, idle, syncMenu, menu => menu
                    .Item(T(L("Fetch")), () => _ = model.FetchAsync())
                    .Item(T(L("Pull")), () => _ = model.PullAsync())
                    .Item(T(L("Push")), () => _ = model.PushAsync())))
            {
                _ = run();
            }
        }
    }

    void CommitBox(Gui gui)
    {
        var written = model.CommitMessage;
        var message = written;
        gui.TextArea(ref message, T(L("Enter commit message")), id: PanelId + "/message").Width(Size.Expand())
            .Height(Theme.Scale(72f)).AlignContentY(0f);
        if (message != written)
        {
            model.CommitMessage = message;
        }

        var snapshot = frame.Read(gui);
        var amending = snapshot.IsAmending;
        using (Strip(gui, "/commitRow").Enter())
        {
            if (GitPanelParts.Split(gui, amending ? T(L("Amend")) : T(L("Commit")), PanelId + "/commit",
                    snapshot.Activity is null && model.CanCommit(message),
                    snapshot.State.Status?.Oid is not null, commitMenu, menu => menu
                        .Item(Choice(T(L("Commit")), !amending), () => _ = model.SetAmendingAsync(false))
                        .Item(Choice(T(L("Amend")), amending), () => _ = model.SetAmendingAsync(true))))
            {
                _ = model.CommitAsync(message);
            }
        }
    }

    void Notice(Gui gui)
    {
        var snapshot = frame.Read(gui);
        var message = openError is { } error ? new GitOutcome(false, error) : snapshot.Notice;
        if (snapshot.Activity is { } activity)
        {
            using (Strip(gui, "/activity").Enter())
            {
                gui.DrawText(T(activity), Theme.Text(12f), Theme.InkDim, centerInRect: false);
                if (gui.Button(T(L("Stop")), id: PanelId + "/stop"))
                {
                    model.CancelOperation();
                }
            }
        }
        else if (message is not null)
        {
            var color = message.Succeeded ? Theme.Success : Theme.Error;
            foreach (var line in message.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(MaxNoticeLines))
            {
                gui.DrawText(line.TrimEnd(), Theme.Text(12f), color, centerInRect: false);
            }

            if (gui.Button(T(L("Dismiss")), id: PanelId + "/dismiss"))
            {
                openError = null;
                model.ClearNotice();
            }
        }

        if (snapshot.State.Message is { } statusError)
        {
            gui.DrawText(statusError, Theme.Text(12f), Theme.Warning, centerInRect: false);
        }

        if (snapshot.State.Status is { IsTruncated: true })
        {
            gui.DrawText(T(L("The list is incomplete: there are too many changes.")), Theme.Text(12f), Theme.Warning,
                centerInRect: false);
        }
    }

    // A merge, rebase, cherry-pick or revert that stopped is finished or undone here.
    void OperationRow(Gui gui, GitStatus status)
    {
        if (status.Operation == GitOperation.None)
        {
            return;
        }

        var idle = frame.Read(gui).Activity is null;
        using (Strip(gui, "/operation").Enter())
        {
            gui.DrawText(OperationText(status.Operation), Theme.Text(12f), Theme.Warning, centerInRect: false);
            if (gui.Button(T(L("Continue")), enabled: idle && status.In(GitArea.Conflict).Count == 0,
                    id: PanelId + "/continue"))
            {
                _ = model.ContinueAsync();
            }

            if (gui.Button(T(L("Abort…")), enabled: idle, id: PanelId + "/abort"))
            {
                abortOpen = true;
            }
        }
    }

    string OperationText(GitOperation operation) => operation switch
    {
        GitOperation.Rebase => T(L("Rebase in progress")),
        GitOperation.CherryPick => T(L("Cherry-pick in progress")),
        GitOperation.Revert => T(L("Revert in progress")),
        _ => T(L("Merge in progress")),
    };
}
