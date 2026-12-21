namespace Gaya.Host;

/// <summary>The core folder and file navigator, shared by every Gaya workspace.</summary>
/// <param name="model">The cached tree of the selected view.</param>
/// <param name="opener">Opens a file on a double click; <c>null</c> leaves rows inert.</param>
/// <param name="logger">Receives failed opens.</param>
/// <param name="icons">Chooses each row's icon; <c>null</c> draws rows without icons.</param>
public sealed class WorkspaceExplorerPanel(WorkspaceExplorerModel model, ISourceOpener? opener,
    ILogger logger, IFileIcons? icons = null) : IPanel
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
        var expanded = node.HasChildren && !state.IsCollapsed(node.Id, depth);
        rows.Add(new(node.Id, node.Label, depth, node.HasChildren, IconOf(node, depth, expanded), node));
        if (expanded)
        {
            Append(node, depth + 1);
        }
    }

    /// <summary>A node with a source file is a file; every other node stands for a folder.</summary>
    Action<Gui>? IconOf(WorkspaceTreeNode node, int depth, bool expanded)
    {
        if (icons is null)
        {
            return null;
        }

        var isFile = node.SourcePath is not null;
        var id = isFile
            ? icons.ForFile(Path.GetFileName(node.SourcePath!))
            : icons.ForFolder(node.Label, expanded, depth == 0);
        var fallback = isFile ? FileIconIds.File : FileIconIds.Folder;
        return gui => gui.Icon(gui.ResolveIcon(id) ?? gui.ResolveIcon(fallback));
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
