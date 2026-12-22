using System.Globalization;

namespace Gaya.Host;

/// <summary>The branch and stash lists.</summary>
public sealed partial class GitBranchChrome
{
    const int MaxListed = 100;

    /// <summary>How long ago something happened, in the largest unit that fits.</summary>
    /// <param name="date">When it happened.</param>
    /// <param name="now">The time to measure from.</param>
    /// <param name="translate">Translates the phrase.</param>
    /// <returns>A phrase such as <c>3 hours ago</c>.</returns>
    public static string Ago(DateTimeOffset date, DateTimeOffset now, Func<string, string> translate)
    {
        ArgumentNullException.ThrowIfNull(translate);

        var span = now - date;
        var (one, many, count) = span switch
        {
            { TotalMinutes: < 1 } => (L("just now"), L("just now"), 1),
            { TotalHours: < 1 } => (L("1 minute ago"), L("{0} minutes ago"), (int)span.TotalMinutes),
            { TotalDays: < 1 } => (L("1 hour ago"), L("{0} hours ago"), (int)span.TotalHours),
            { TotalDays: < 30 } => (L("1 day ago"), L("{0} days ago"), (int)span.TotalDays),
            { TotalDays: < 365 } => (L("1 month ago"), L("{0} months ago"), (int)(span.TotalDays / 30)),
            _ => (L("1 year ago"), L("{0} years ago"), (int)(span.TotalDays / 365)),
        };
        return count == 1 ? translate(one) : string.Format(CultureInfo.CurrentCulture, translate(many), count);
    }

    string Ago(DateTimeOffset date) => Ago(date, DateTimeOffset.Now, T);

    void BranchMenu(Gui gui, GitBranchesView view, GitStatus status)
    {
        using (gui.Node(-1, -1, NodeId + "/menu").Expand().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Enter())
        {
            if (gui.TabBar(ref tab, [T(L("Branches")), T(L("Stashes"))], id: NodeId + "/tabs").Changed)
            {
                (filter, error) = (string.Empty, null);
            }

            if ((error ?? view.Error) is { } message)
            {
                foreach (var line in message.Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(4))
                {
                    gui.DrawText(line.TrimEnd(), Theme.Text(12), Theme.Error, centerInRect: false);
                }
            }

            if (running is not null)
            {
                gui.DrawText(T(L("Working…")), Theme.Text(12), Theme.InkDim, centerInRect: false);
            }

            if (tab == 0)
            {
                Branches(gui, view, status);
            }
            else
            {
                Stashes(gui, view, status);
            }
        }
    }

    void Run(Func<Task<GitOutcome>> operation)
    {
        if (running is null)
        {
            error = null;
            running = operation();
        }
    }

    void Branches(Gui gui, GitBranchesView view, GitStatus status)
    {
        gui.TextInput(ref filter, T(L("Switch or type to create a branch…")), grabFocus: true,
            id: NodeId + "/filter").Width(Size.Expand());
        var name = filter.Trim();
        var found = view.Branches.Where(branch => branch.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
            .Take(MaxListed).ToList();
        var exists = view.Branches.Any(branch => branch.Name == name);
        if (gui.Pass == Pass.Pass2Render && gui.Input.IsKeyPressed(KeyboardKey.Enter) && name.Length > 0)
        {
            SwitchOrCreate(found.Find(branch => branch.Name == name) ?? found.FirstOrDefault(), name);
        }

        using (gui.Node(-1, -1, NodeId + "/branches").Expand().Direction(Axis.Vertical).Enter())
        {
            gui.ScrollY();
            foreach (var branch in found)
            {
                using (Row(gui, $"{NodeId}/branch/{branch.Name}").Enter())
                {
                    if (TextRow(gui, branch.Name == status.Branch ? Icons.Check : Icons.GitBranch, branch.Name,
                            $"{branch.Author} • {Ago(branch.Date)} • {branch.Subject}", $"{NodeId}/branch/{branch.Name}/switch"))
                    {
                        SwitchOrCreate(branch, branch.Name);
                    }
                }
            }

            if (name.Length > 0 && !exists)
            {
                using (Row(gui, NodeId + "/create").Enter())
                {
                    if (TextRow(gui, Icons.GitAdded, string.Format(CultureInfo.CurrentCulture,
                            T(L("Create branch “{0}”")), name), string.Format(CultureInfo.CurrentCulture,
                            T(L("From {0}, keeping your changes")), status.Branch ?? "HEAD"), NodeId + "/create/run"))
                    {
                        SwitchOrCreate(null, name);
                    }
                }
            }
        }
    }

    void SwitchOrCreate(GitBranch? branch, string name)
    {
        if (branch is { IsCurrent: true })
        {
            close = true;
        }
        else
        {
            Run(() => branch is null ? model.CreateBranchAsync(name) : model.SwitchBranchAsync(branch.Name));
        }
    }

    void Stashes(Gui gui, GitBranchesView view, GitStatus status)
    {
        using (gui.Node(-1, RowHeight, NodeId + "/stashRow").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(Theme.Gap)).AlignContentY(0.5f).Enter())
        {
            gui.TextInput(ref filter, T(L("Message (optional)")), id: NodeId + "/stashMessage").Width(Size.Expand());
            if (gui.Button(T(L("Stash All")), enabled: running is null && status.Changes.Count > 0,
                    id: NodeId + "/stash"))
            {
                Run(() => model.StashAsync(filter));
            }
        }

        using (gui.Node(-1, -1, NodeId + "/stashes").Expand().Direction(Axis.Vertical).Enter())
        {
            gui.ScrollY();
            foreach (var stash in view.Stashes.Take(MaxListed))
            {
                var id = $"{NodeId}/stash/{stash.Hash}";
                using (Row(gui, id).Enter())
                {
                    if (TextRow(gui, Icons.AssetData, stash.Message, Ago(stash.Date), id + "/apply"))
                    {
                        Run(() => model.StashAsync(stash, GitStashAction.Apply));
                    }

                    if (Action(gui, Icons.External, T(L("Apply and remove")), id + "/pop"))
                    {
                        Run(() => model.StashAsync(stash, GitStashAction.Pop));
                    }

                    if (Action(gui, Icons.Close, T(L("Delete…")), id + "/drop"))
                    {
                        (dropping, close) = (stash, true);
                    }
                }
            }
        }
    }

    void DropDialog(Gui gui)
    {
        if (dropping is not { } stash)
        {
            return;
        }

        var open = true;
        gui.Dialog(ref open, T(L("Delete stash")), () => gui.Label(string.Format(CultureInfo.CurrentCulture,
            T(L("Delete “{0}”? Its changes are lost.")), stash.Message)), () =>
        {
            if (gui.Button(T(L("Delete")), classes: ["primary"], id: NodeId + "/dropConfirm"))
            {
                dropping = null;
                Run(() => model.StashAsync(stash, GitStashAction.Drop));
            }

            if (gui.Button(T(L("Cancel")), id: NodeId + "/dropCancel"))
            {
                dropping = null;
            }
        }, id: NodeId + "/dropDialog").Width(Theme.Scale(460f));
        dropping = open ? dropping : null;
    }
}
