using Guinevere;
using Turian.Editor.Core;

namespace Turian.BuildInsights.Studio;

public sealed partial class BuildInsightsPanel
{
    const int openByDefault = 5;
    const float actionsWidth = 140f;

    void Issues(Gui gui)
    {
        using (gui.Node(-1, -1, "buildInsights/issues").Expand().Direction(Axis.Vertical).Gap(Theme.Scale(8f)).Enter())
        {
            gui.ScrollY();
            if (issues.Count == 0)
            {
                Paragraph(gui, "buildInsights/no-issues", "Nothing to fix in this build.", Theme.InkDim);
                return;
            }

            foreach (var issue in issues)
            {
                Card(gui, issue);
            }
        }
    }

    void Card(Gui gui, BuildIssue issue)
    {
        var id = $"buildInsights/issue/{issue.Kind}";
        using (gui.Node(id: id).ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(4f))
                   .Padding(Theme.Scale(10f), Theme.Scale(8f)).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Chrome, Theme.Radius);
            }

            using (gui.Node(-1, Theme.Scale(lineHeight), $"{id}/title").ExpandWidth().Direction(Axis.Horizontal)
                       .Gap(Theme.Scale(8f)).AlignContentY(0.5f).Enter())
            {
                Severity(gui, id, issue.Severity);
                Text(gui, $"{id}/heading", issue.Title, Theme.Ink, 12f);
                if (issue.SavableBytes > 0)
                {
                    Text(gui, $"{id}/savable", $"saves {Bytes(issue.SavableBytes)}", Theme.InkDim,
                        width: Theme.Scale(110f), right: true);
                }
            }

            Paragraph(gui, $"{id}/explanation", issue.Explanation, Theme.InkDim);
            var open = issue.Items.Count <= openByDefault ^ expanded.Contains(issue.Kind);
            using (gui.Node(-1, Theme.Scale(28f), $"{id}/buttons").ExpandWidth().Direction(Axis.Horizontal)
                       .Gap(Theme.Scale(6f)).AlignContentY(0.5f).Enter())
            {
                CardActions(gui, id, issue);
                using (gui.Node().Expand().Enter()) { }
                if (gui.Button(open ? "Hide list" : $"Show list ({issue.Items.Count})", id: $"{id}/toggle").Clicked)
                {
                    var kind = issue.Kind;
                    pending = () =>
                    {
                        if (!expanded.Remove(kind))
                        {
                            expanded.Add(kind);
                        }
                    };
                }
            }

            if (open)
            {
                Items(gui, id, issue);
            }
        }
    }

    static void Severity(Gui gui, string id, BuildIssueSeverity severity)
    {
        var (mark, color) = severity switch
        {
            BuildIssueSeverity.Error => ("×", Theme.Error),
            BuildIssueSeverity.Warning => ("!", Theme.Warning),
            _ => ("i", Theme.Info),
        };
        var size = Theme.Scale(16f);
        using (gui.Node(size, size, $"{id}/severity").AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(color, size / 2f);
            }

            gui.DrawText(mark, Theme.Text(11f), Theme.Panel);
        }
    }

    void CardActions(Gui gui, string id, BuildIssue issue)
    {
        if (!editable || issue.Kind is not (BuildIssueKind.Unreferenced or BuildIssueKind.SharedDependency))
        {
            return;
        }

        Guid[] open = [.. issue.Items.Select(static i => i.AssetId).Where(a => Resolution(issue.Kind, a) is null)];
        if (open.Length == 0)
        {
            gui.DrawText("Fixed in the next build", Theme.Text(11f), Theme.Success, centerInRect: false);
            return;
        }

        if (issue.Kind == BuildIssueKind.Unreferenced)
        {
            if (gui.Button("Leave all out", id: $"{id}/leave-all").Clicked)
            {
                // An unused asset that a kept one needs has to stay.
                HashSet<Guid> leave = [.. open];
                while (leave.RemoveWhere(key => !CanLeaveOut(key, leave)) > 0) { }

                Guid[] removed = [.. leave];
                pending = () => Edit(removed, "Leave Unused Assets Out", d => d.LeaveOut(removed));
            }

            if (gui.Button("Keep all", id: $"{id}/keep-all").Clicked)
            {
                pending = () => Edit(open, "Keep Unused Assets", d => d.Keep(open));
            }
        }
        else if (DefaultPackage() is { } target
                 && gui.Button($"Move to {target}.oap", id: $"{id}/move").Clicked)
        {
            pending = () => Edit(open, "Move Shared Assets", d => d.Assign(open, target));
        }
    }

    string? DefaultPackage() => delivery?.Packages.Where(static p => p.Role == BuildPackageRole.Base)
        .OrderByDescending(p => p.Id == delivery.DefaultPackage).ThenBy(static p => p.Id, StringComparer.Ordinal)
        .FirstOrDefault()?.Id;

    // What the profile already decided about an item, which the next build follows.
    string? Resolution(BuildIssueKind kind, Guid asset) => (kind, delivery) switch
    {
        (_, null) => null,
        (BuildIssueKind.Unreferenced, var d) when d.Exclude.Contains(asset)
            || !d.LegacyShipUntracked && report!.ReasonOf(asset) == BuildIncludeReason.Untracked => "Left out",
        (BuildIssueKind.Unreferenced, var d) when d.AlwaysInclude.Contains(asset) => "Kept",
        (BuildIssueKind.SharedDependency, var d)
            when d.Packages.Find(p => p.Id == DefaultPackage())?.Roots.Contains(asset) == true => "Moved",
        _ => null,
    };

    void Items(Gui gui, string id, BuildIssue issue)
    {
        foreach (var item in issue.Items.Take(linkLimit))
        {
            Item(gui, $"{id}/item/{item.AssetId:D}", issue.Kind, item);
        }

        if (issue.Items.Count > linkLimit)
        {
            Text(gui, $"{id}/more", $"and {issue.Items.Count - linkLimit} more", Theme.InkDim);
        }
    }

    void Item(Gui gui, string id, BuildIssueKind kind, BuildIssueItem item)
    {
        var key = report!.KeyOf(item.AssetId);
        var asset = item.AssetId == Guid.Empty ? null : report.Find(key);
        using (gui.Node(-1, Theme.Scale(24f), $"{id}/row").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(6f)).AlignContentY(0.5f).Enter())
        {
            if (Row(gui, id, () =>
                {
                    if (kind == BuildIssueKind.Unreferenced && asset is not null)
                    {
                        FileName(gui, $"{id}/name", asset.Name, asset.Folder, Theme.Ink);
                    }
                    else
                    {
                        Text(gui, $"{id}/name", item.Text, Theme.Ink);
                    }

                    if (item.Bytes > 0)
                    {
                        Text(gui, $"{id}/bytes", Bytes(item.Bytes), Theme.InkDim, width: Theme.Scale(64f),
                            right: true);
                    }
                }) && asset is not null)
            {
                pending = () => ShowAsset(key);
            }

            if (kind == BuildIssueKind.MissingReference || kind == BuildIssueKind.Unreferenced && editable)
            {
                // A fixed column, so sizes stay aligned whether a row shows buttons or its outcome.
                using (gui.Node(Theme.Scale(actionsWidth), Theme.Scale(24f), $"{id}/actions")
                           .Direction(Axis.Horizontal).Gap(Theme.Scale(6f)).AlignContentX(1f).AlignContentY(0.5f)
                           .Enter())
                {
                    ItemActions(gui, id, kind, item);
                }
            }
        }
    }

    void ItemActions(Gui gui, string id, BuildIssueKind kind, BuildIssueItem item)
    {
        var asset = item.AssetId;
        if (kind == BuildIssueKind.MissingReference)
        {
            var path = report!.PathOf(report.KeyOf(asset));
            if (project is not null && File.Exists(Path.Combine(project, path))
                && gui.Button("Show in Assets", id: $"{id}/reveal").Clicked)
            {
                pending = () => revealAsset(asset);
            }

            return;
        }

        if (Resolution(kind, asset) is { } done)
        {
            gui.DrawText(done, Theme.Text(11f), Theme.Success, centerInRect: false);
            return;
        }

        if (CanLeaveOut(asset) && gui.Button("Leave out", id: $"{id}/leave").Clicked)
        {
            pending = () => Edit([asset], "Leave Asset Out", d => d.LeaveOut([asset]));
        }

        if (gui.Button("Keep", id: $"{id}/keep").Clicked)
        {
            pending = () => Edit([asset], "Keep Asset", d => d.Keep([asset]));
        }
    }
}
