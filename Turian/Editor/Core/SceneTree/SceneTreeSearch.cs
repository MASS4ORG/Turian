namespace Turian.Editor.Core;

/// <summary>Projects matching scene nodes and their ancestor paths without changing the hierarchy.</summary>
public static class SceneTreeSearch
{
    /// <summary>Finds matching nodes and their ancestors using a name or component type substring.</summary>
    public static (HashSet<Node> Included, HashSet<Node> Matches) Find(Node root, string query)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(query);
        var included = new HashSet<Node>();
        var matches = new HashSet<Node>();
        var text = query.Trim();
        var type = text.StartsWith("t:", StringComparison.OrdinalIgnoreCase);
        if (type) { text = text[2..].Trim(); }
        if (text.Length == 0) { return (included, matches); }
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.TryPop(out var node))
        {
            var match = type
                ? node.Components.Any(component => component.GetType().Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                : node.Name.Contains(text, StringComparison.OrdinalIgnoreCase);
            if (match) { matches.Add(node); }
            foreach (var child in node.Children) { stack.Push(child); }
        }
        foreach (var match in matches)
        {
            for (var node = match; node is not null && included.Add(node); node = node.Parent) { }
        }
        return (included, matches);
    }
}
