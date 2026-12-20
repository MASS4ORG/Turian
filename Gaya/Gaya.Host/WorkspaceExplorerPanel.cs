namespace Gaya.Host;

/// <summary>The core folder and file navigator, shared by every Gaya workspace.</summary>
public sealed class WorkspaceExplorerPanel(WorkspaceExplorerModel model, ISourceOpener? opener,
    ILogger logger) : IPanel
{
    /// <summary>The stable id used to reopen the explorer from the View menu.</summary>
    public const string PanelId = "gaya.workspace.explorer";

    readonly List<TreeItem> rows = [];
    readonly HashSet<string> seen = new(StringComparer.Ordinal);
    TreeViewState state = new() { DefaultExpandedDepth = 1 };
    string? currentView;
    string? openingError;
    Task<bool>? opening;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            PrepareRows();
        }

        if (model.SelectedView is null)
        {
            gui.DrawText(L("Open a workspace to browse its files."));
            return;
        }

        if (openingError is { } message)
        {
            gui.DrawText(message);
        }
        gui.TreeView(state, rows, OnClick, id: PanelId + "/tree");
    }

    void PrepareRows()
    {
        if (opening is { IsCompleted: true })
        {
            CompleteOpen();
        }
        if (currentView != model.SelectedView?.Id)
        {
            currentView = model.SelectedView?.Id;
            state = new() { DefaultExpandedDepth = 1 };
        }
        rows.Clear();
        seen.Clear();
        Append(null, 0);
    }

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        foreach (var view in model.AvailableViews)
        {
            if (gui.Button(view.DisplayName, id: PanelId + "/view/" + view.Id))
            {
                model.SelectView(view.Id);
            }
        }
        if (gui.Button(L("Refresh"), id: PanelId + "/refresh"))
        {
            model.Refresh();
        }
    }

    void Append(WorkspaceTreeNode? parent, int depth)
    {
        var branch = model.GetChildren(parent);
        foreach (var node in branch.Nodes)
        {
            if (!seen.Add(node.Id))
            {
                continue;
            }
            AppendNode(node, depth);
        }

        if (branch.IsLoading || branch.Error is not null)
        {
            rows.Add(new(PanelId + "/status/" + (parent?.Id ?? "root"),
                branch.Error ?? L("Loading…"), depth, false));
        }
    }

    void AppendNode(WorkspaceTreeNode node, int depth)
    {
        rows.Add(new(node.Id, node.Label, depth, node.HasChildren, Tag: node));
        if (node.HasChildren && !state.IsCollapsed(node.Id, depth))
        {
            Append(node, depth + 1);
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (!IsOpenClick(click) || opener is null || opening is { IsCompleted: false })
        {
            return;
        }

        openingError = null;
        opening = opener.OpenAsync(((WorkspaceTreeNode)click.Item.Tag!).SourcePath!);
    }

    static bool IsOpenClick(TreeViewEvent click) => click.Button == MouseButton.Left && click.ClickCount >= 2
        && click.Item.Tag is WorkspaceTreeNode { SourcePath: not null };

    void CompleteOpen()
    {
        var completed = opening!;
        opening = null;
        try
        {
            if (!completed.GetAwaiter().GetResult())
            {
                openingError = L("The file could not be opened.");
            }
        }
        catch (Exception error)
        {
            openingError = error.Message;
            logger.LogWarning(error, "Opening a file from the workspace explorer failed");
        }
    }
}
