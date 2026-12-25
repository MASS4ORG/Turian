namespace Gaya.TextEditor.Dap;

/// <summary>The variables of the selected frame as a tree of scopes; each node's children are read from the adapter when the user
/// opens it.</summary>
/// <param name="controller">The debugging whose frame is shown.</param>
public sealed class VariablesPanel(DebugController controller) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = DebugPanelIds.Variables;

    readonly List<TreeItem> rows = [];
    readonly TreeViewState state = new();
    int shownVersion = -1;
    IReadOnlyList<VariableNode> scopes = [];
    VariableNode? openedFor;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (rows.Count == 0)
            {
                return;
            }

            gui.TreeView(state, rows, id: PanelId + "/tree");
        }
    }

    void Prepare()
    {
        if (shownVersion != controller.Version)
        {
            shownVersion = controller.Version;
            scopes = controller.Scopes;
            rows.Clear();
            DebugRows.Add(rows, scopes, 0);
            if (scopes.FirstOrDefault() is { } first && !ReferenceEquals(first, openedFor))
            {
                openedFor = first;
                foreach (var scope in scopes.Where(static scope => !scope.IsExpensive))
                {
                    state.SetExpanded(scope.Id, true);
                }
            }
        }

        DebugRows.LoadOpen(controller, state, scopes, 0);
    }
}
