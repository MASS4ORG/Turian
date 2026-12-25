namespace Gaya.TextEditor.Dap;

/// <summary>The breakpoints of the workspace, each with a box that turns it on or off and a button that removes it, and the
/// exception filters the adapter offers as boxes. A click on a breakpoint opens its line.</summary>
/// <param name="controller">The debugging whose breakpoints and exception filters are shown.</param>
/// <param name="opener">Opens a file at a line, or null when the host has none.</param>
/// <param name="logger">Where a failed open is reported.</param>
public sealed class BreakpointsPanel(DebugController controller, ISourceOpener? opener, ILogger logger) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = DebugPanelIds.Breakpoints;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState state = new();
    IReadOnlyList<TreeViewColumn>? columns;
    int shownVersion = -1;
    Task<bool>? opening;

    BreakpointStore Store => controller.Breakpoints;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        var theme = ThemeTokens.Current;
        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap / 2f)).Enter())
        {
            Filters(gui);
            if (rows.Count == 0)
            {
                return;
            }

            if (gui.Button("Remove All", id: PanelId + "/clear"))
            {
                Store.Clear();
            }

            gui.TreeView(state, rows, OnClick, columns: columns ??= Columns(), id: PanelId + "/tree");
        }
    }

    /// <summary>The text of a breakpoint's row: where it is and what makes it stop or log.</summary>
    internal static string Label(SourceBreakpoint breakpoint, bool sessionActive)
    {
        var text = $"{Path.GetFileName(breakpoint.Path)}:{breakpoint.Line}";
        if (!string.IsNullOrEmpty(breakpoint.Condition))
        {
            text += $"   when {breakpoint.Condition}";
        }

        if (!string.IsNullOrEmpty(breakpoint.HitCondition))
        {
            text += $"   hit count {breakpoint.HitCondition}";
        }

        if (!string.IsNullOrEmpty(breakpoint.LogMessage))
        {
            text += $"   logs {breakpoint.LogMessage}";
        }

        return sessionActive && breakpoint.Enabled && !breakpoint.Verified
            ? text + "   (not verified" + (breakpoint.Message is { Length: > 0 } why ? $": {why})" : ")")
            : text;
    }

    void Filters(Gui gui)
    {
        var available = controller.ExceptionFilters.Available;
        if (available.Count == 0)
        {
            return;
        }

        gui.Label("Exception breakpoints", id: PanelId + "/filters");
        var selected = controller.ExceptionFilters.Selected;
        foreach (var filter in available)
        {
            var on = selected.Contains(filter.Filter);
            if (gui.Checkbox(ref on, filter.Label, id: $"{PanelId}/filter/{filter.Filter}").Changed)
            {
                controller.ExceptionFilters.Set(filter.Filter, on);
            }
        }
    }

    IReadOnlyList<TreeViewColumn> Columns() =>
    [
        new TreeViewColumn("enabled", Enabled) { Width = 28f, Interactive = true },
        new TreeViewColumn("remove", Remove) { Width = 28f, Interactive = true },
    ];

    void Prepare()
    {
        CompleteOpen();
        if (shownVersion == controller.Version)
        {
            return;
        }

        shownVersion = controller.Version;
        rows.Clear();
        var active = controller.IsActive;
        foreach (var breakpoint in Store.All().OrderBy(static b => b.Path, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(static b => b.Line))
        {
            rows.Add(new TreeItem($"{PanelId}/b{breakpoint.Id}", Label(breakpoint, active), 0, Tag: breakpoint.Id,
                Tint: breakpoint.Enabled ? null : ThemeTokens.Current.InkDim));
        }
    }

    void Enabled(Gui gui, TreeItem item)
    {
        if (item.Tag is int id && Store.Find(id) is { } breakpoint)
        {
            var on = breakpoint.Enabled;
            if (gui.Checkbox(ref on, id: $"{PanelId}/enable/{id}").Changed)
            {
                Store.SetEnabled(id, on);
            }
        }
    }

    void Remove(Gui gui, TreeItem item)
    {
        if (item.Tag is int id && gui.Button("x", id: $"{PanelId}/remove/{id}"))
        {
            Store.Remove(id);
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button != MouseButton.Left || click.Item.Tag is not int id || Store.Find(id) is not { } breakpoint
            || opener is null || opening is { IsCompleted: false })
        {
            return;
        }

        opening = opener.OpenAsync(breakpoint.Path, breakpoint.Line);
    }

    void CompleteOpen()
    {
        if (opening is not { IsCompleted: true } done)
        {
            return;
        }

        opening = null;
        try
        {
            done.GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Opening a breakpoint failed");
        }
    }
}
