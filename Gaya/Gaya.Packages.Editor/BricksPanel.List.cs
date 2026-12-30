namespace Gaya.Packages.Editor;

public sealed partial class BricksPanel
{
    (BrickFilter, string, BrickCategoryFilter) listedView;
    IReadOnlyList<StoredCopy>? cleanup;
    long cleanupBytes;

    void List(Gui gui, Frame now)
    {
        var shown = BrickCatalog.Filter(now.Catalog, filter, Search, Category);
        using (gui.Node(id: "bricks/list").Expand().Direction(Axis.Vertical).Gap(2f).Enter())
        {
            // A shorter list keeps the old scroll offset, which would draw the matches above the visible area.
            var view = (filter, Search.Trim(), Category);
            if (view != listedView)
            {
                listedView = view;
                if (gui.GetScrollState(gui.CurrentNode.Id) is { } scroll)
                {
                    scroll.ScrollOffset = Vector2.Zero;
                }
            }

            gui.ScrollY();
            Group(gui, now, T("In use"), shown.Where(static b => b.State == BrickState.Enabled));
            Group(gui, now, T("Available"), shown.Where(static b => b.State != BrickState.Enabled));
            if (shown.Count == 0)
            {
                Line(gui, T("No bricks match."), Theme.InkDim);
            }
        }
    }

    /// <summary>The staged changes and the buttons that apply or drop them all, while any wait.</summary>
    void PendingBar(Gui gui, Frame now)
    {
        if (now.Pending.Count == 0)
        {
            return;
        }

        using (gui.Node(-1, Theme.RowHeight + Theme.Spacing, "bricks/pending").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            using (gui.Node(-1, Theme.RowHeight, "bricks/pending/text").Expand().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(Summary(now.Pending, controller.Shell), Theme.FontSizeSmall, Theme.Warning, centerInRect: false);
                gui.Tooltip(gui.CurrentNode, string.Join('\n', now.Pending.Select(c => c.Describe(controller.Shell))), maxWidth: 360);
            }

            if (Button(gui, now, T("Apply"), "bricks/pending/apply",
                    T("Apply every waiting change at once: the bricks resolve and the project recompiles once."), accent: true))
            {
                _ = controller.ApplyPendingAsync();
            }

            if (Button(gui, now, T("Discard"), "bricks/pending/discard"))
            {
                controller.DiscardPending();
            }
        }
    }

    /// <summary>What the pending bar says: the one change chosen with the bricks that must follow it, else a count.</summary>
    /// <param name="pending">The staged changes.</param>
    /// <param name="shell">The language to say it in; English when null.</param>
    /// <returns>The text.</returns>
    public static string Summary(IReadOnlyList<BrickChange> pending, IShellLocalization? shell = null)
    {
        shell ??= EnglishShell.Instance;
        var chosen = pending.Where(static c => c.Because is null).ToList();
        if (chosen.Count != 1)
        {
            return shell.T("{0, plural, one {# change waiting} other {# changes waiting}}", pending.Count);
        }

        var description = chosen[0].Describe(shell);
        var followers = pending.Where(static c => c.Because is not null).Select(static c => c.Id).ToList();
        return followers.Count == 0 ? description : shell.T("{0}; also disables {1}", description, string.Join(", ", followers));
    }

    void OpenCleanup()
    {
        cleanup = controller.StaleDownloads();
        cleanupBytes = cleanup.Sum(BricksController.SizeOf);
    }

    /// <summary>Asks before deleting old downloads from the shared store, saying how many and how much space.</summary>
    void CleanupRow(Gui gui, Frame now)
    {
        if (cleanup is not { } copies)
        {
            return;
        }

        using (gui.Node(-1, Theme.RowHeight + Theme.Spacing, "bricks/cleanup").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).AlignContentY(0.5f).Enter())
        {
            using (gui.Node(-1, Theme.RowHeight, "bricks/cleanup/text").Expand().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(copies.Count == 0
                    ? T("No old downloads to remove.")
                    : T("Remove {0, plural, one {# old download} other {# old downloads}} ({1})?", copies.Count,
                        BricksController.FormatSize(cleanupBytes)),
                    Theme.FontSizeSmall, Theme.Ink, centerInRect: false);
                gui.Tooltip(gui.CurrentNode,
                    T("Keeps the newest version of each brick and every version this project or Studio uses. Another project that pinned a removed version downloads it again."),
                    maxWidth: 360);
            }

            if (copies.Count > 0 && Button(gui, now, T("Remove"), "bricks/cleanup/remove"))
            {
                _ = controller.CleanUpDownloadsAsync();
                cleanup = null;
            }

            if (Button(gui, now, copies.Count == 0 ? T("Close") : T("Cancel"), "bricks/cleanup/cancel"))
            {
                cleanup = null;
            }
        }
    }

    void Group(Gui gui, Frame now, string title, IEnumerable<CatalogBrick> bricks)
    {
        var rows = bricks.ToList();
        if (rows.Count == 0)
        {
            return;
        }

        Line(gui, T("{0} ({1})", title, rows.Count), Theme.Ink);
        foreach (var brick in rows)
        {
            Row(gui, now, brick);
        }
    }

    void Row(Gui gui, Frame now, CatalogBrick brick)
    {
        var id = $"bricks/row/{brick.Id}";
        var height = Theme.RowHeight * 2f;
        var pending = now.Pending.LastOrDefault(c => c.Id == brick.Id);

        using (gui.Node(-1, height, id).ExpandWidth().Direction(Axis.Horizontal).Gap(8f).Padding(6f, 0f)
                   .AlignContentY(0.5f).Enter())
        {
            Selectable(gui, controller.Selected == brick.Id, () => controller.Selected = brick.Id);

            var enabled = brick.State == BrickState.Enabled;
            var shown = pending?.Kind switch
            {
                BrickChangeKind.Enable => true,
                BrickChangeKind.Disable => false,
                _ => enabled,
            };
            using (gui.Node(Theme.RowHeight, height, $"{id}/enabled").AlignContentY(0.5f).Enter())
            {
                if (gui.Checkbox(ref shown, enabled: !now.Busy).Changed)
                {
                    controller.Toggle(brick);
                }
            }

            using (gui.Node(-1, height, $"{id}/name").Expand().Direction(Axis.Vertical).Gap(2f).AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(brick.DisplayName is { Length: > 0 } name ? name : brick.Id,
                    color: enabled ? Theme.Ink : Theme.InkDim, centerInRect: false);
                gui.DrawText(brick.Id, Theme.FontSizeTiny, Theme.InkDim, centerInRect: false);
            }

            var editorOnly = brick.Manifest is { } manifest && (manifest.EditorOnly
                || manifest.EffectiveScopes.Contains(PackageScope.Studio)
                && !manifest.EffectiveScopes.Contains(PackageScope.Project));
            if ((now.Workspace is { } workspace && !brick.Accepts(workspace)) || editorOnly)
            {
                var label = editorOnly ? T("Editor only") : T("Project");
                Cell(gui, $"{id}/scope", label, editorOnly ? Theme.LabelWidth : Theme.RowHeight * 3f, height);
            }

            var (text, color) = VersionCell(brick, pending);
            Cell(gui, $"{id}/version", text, brick.HasUpdate || pending is not null ? Theme.LabelWidth : Theme.RowHeight * 3f, height, color);
        }
    }

    (string Text, Color Color) VersionCell(CatalogBrick brick, BrickChange? pending)
    {
        var version = brick.InstalledVersion ?? brick.LatestVersion ?? "";
        return pending is not null
            ? (pending.TransitionIn(controller.Shell), Theme.Warning)
            : (brick.HasUpdate ? $"{version} → {brick.LatestVersion}" : version, Theme.InkDim);
    }
}
