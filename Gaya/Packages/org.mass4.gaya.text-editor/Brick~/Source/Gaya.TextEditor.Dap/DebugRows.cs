namespace Gaya.TextEditor.Dap;

/// <summary>Turns the lazily read trees of the debugger into the rows of a tree control and asks for the children of the rows the
/// user opened.</summary>
static class DebugRows
{
    /// <summary>Adds the rows of nodes and, under each, the children read so far.</summary>
    /// <param name="rows">The rows being built.</param>
    /// <param name="nodes">The nodes at this level.</param>
    /// <param name="depth">The nesting level of the nodes.</param>
    internal static void Add(List<TreeItem> rows, IEnumerable<VariableNode> nodes, int depth)
    {
        foreach (var node in nodes)
        {
            AddNode(rows, node, depth, Label(node), node);
        }
    }

    /// <summary>Adds a node under a label of the caller's, and the children read so far.</summary>
    internal static void AddNode(List<TreeItem> rows, VariableNode node, int depth, string label, object? tag)
    {
        rows.Add(new TreeItem(node.Id, label, depth, node.HasChildren, Tag: tag));
        if (node.Children is { } children)
        {
            Add(rows, children, depth + 1);
        }
        else if (node.IsLoading)
        {
            rows.Add(new TreeItem(node.Id + "/loading", "Loading...", depth + 1, Tint: ThemeTokens.Current.InkDim));
        }

        if (node.Error is { } error)
        {
            rows.Add(new TreeItem(node.Id + "/error", error, depth + 1, Tint: ThemeTokens.Current.Error));
        }
    }

    /// <summary>The row's text: the name, the value and, dimmed down in the text, the type.</summary>
    internal static string Label(VariableNode node)
    {
        var text = node.Label;
        return string.IsNullOrEmpty(node.Type) || node.Value.Length == 0 ? text : $"{text}   [{node.Type}]";
    }

    /// <summary>Asks for the children of every node the tree has open and has not read yet.</summary>
    internal static void LoadOpen(
        DebugController controller, TreeViewState state, IEnumerable<VariableNode> nodes, int depth)
    {
        foreach (var node in nodes)
        {
            LoadOpen(controller, state, node, depth);
        }
    }

    /// <summary>Asks for the children of a node and of the open nodes below it when the node is open.</summary>
    internal static void LoadOpen(DebugController controller, TreeViewState state, VariableNode node, int depth)
    {
        if (!node.HasChildren || state.IsCollapsed(node.Id, depth))
        {
            return;
        }

        if (node.Children is null)
        {
            controller.LoadChildren(node);
        }
        else
        {
            LoadOpen(controller, state, node.Children, depth + 1);
        }
    }
}
