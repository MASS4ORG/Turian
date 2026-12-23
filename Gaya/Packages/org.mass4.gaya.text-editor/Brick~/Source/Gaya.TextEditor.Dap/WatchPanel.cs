namespace Gaya.TextEditor.Dap;

/// <summary>The watch expressions and what they evaluate to in the selected frame; they are evaluated again at every stop. A field
/// adds one, the buttons of a row edit or remove it, and a value with members opens like a variable.</summary>
/// <param name="controller">The debugging whose frame the watches are evaluated in.</param>
public sealed class WatchPanel(DebugController controller) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = DebugPanelIds.Watch;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState state = new();
    IReadOnlyList<WatchEntry> shown = [];
    int shownVersion = -1;
    string added = string.Empty;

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
            var text = added;
            var field = gui.TextInput(ref text, "Expression to watch, then Enter", id: PanelId + "/add");
            field.Width(Size.Expand());
            added = text;
            if (gui.Pass == Pass.Pass2Render && field.Submitted && added.Trim().Length > 0)
            {
                controller.AddWatch(added);
                added = string.Empty;
            }

            if (rows.Count == 0)
            {
                return;
            }

            gui.TreeView(state, rows, onRename: Rename, columns: Columns, id: PanelId + "/tree");
        }
    }

    /// <summary>The text of a watch's row.</summary>
    internal static string Label(WatchEntry watch) =>
        watch.Error is { } error ? $"{watch.Expression}: {error}"
        : watch.Value is { } value ? $"{watch.Expression} = {value}"
        : watch.Expression;

    IReadOnlyList<TreeViewColumn> Columns =>
    [
        new TreeViewColumn("edit", Edit) { Width = 56f, Interactive = true },
        new TreeViewColumn("remove", Remove) { Width = 28f, Interactive = true },
    ];

    void Prepare()
    {
        if (shownVersion != controller.Version)
        {
            shownVersion = controller.Version;
            shown = controller.Watches;
            rows.Clear();
            for (var index = 0; index < shown.Count; index++)
            {
                var watch = shown[index];
                if (watch.Node is { } node)
                {
                    DebugRows.AddNode(rows, node, 0, Label(watch), watch);
                }
                else
                {
                    rows.Add(new TreeItem($"{PanelId}/w{index}", Label(watch), 0, Tag: watch,
                        Tint: watch.Error is null ? null : ThemeTokens.Current.Error));
                }
            }
        }

        foreach (var watch in shown.Where(static watch => watch.Node is not null))
        {
            DebugRows.LoadOpen(controller, state, watch.Node!, 0);
        }
    }

    void Edit(Gui gui, TreeItem item)
    {
        if (item.Tag is WatchEntry watch && gui.Button("Edit", id: $"{PanelId}/edit/{item.Id}"))
        {
            state.BeginRename(item.Id, watch.Expression);
        }
    }

    void Remove(Gui gui, TreeItem item)
    {
        if (item.Tag is WatchEntry watch && gui.Button("x", id: $"{PanelId}/remove/{item.Id}"))
        {
            controller.RemoveWatch(watch);
        }
    }

    void Rename(TreeItem item, string expression)
    {
        if (item.Tag is WatchEntry watch)
        {
            controller.EditWatch(watch, expression);
        }
    }
}
