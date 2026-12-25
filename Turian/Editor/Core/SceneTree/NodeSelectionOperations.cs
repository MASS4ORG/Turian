namespace Turian.Editor.Core;

/// <summary>Applies hierarchy operations to selected roots as one undoable gesture.</summary>
public sealed class NodeSelectionOperations(SceneTreeController sceneTree, NodeInspectorController inspector,
    UndoService undo)
{
    /// <summary>Deletes selected subtrees once, excluding the scene root.</summary>
    public void Delete(IEnumerable<Node> selection)
    {
        var nodes = SelectionService.TopLevelNodes(selection).Where(node => node.Parent is not null).ToArray();
        Run("Delete", nodes.Select(node => node.Parent!), () =>
        {
            foreach (var node in nodes)
            {
                sceneTree.DetachNode(node);
            }
        });
        if (nodes.Length > 0)
        {
            inspector.ClearSelection();
        }
    }

    /// <summary>Duplicates selected subtrees beside their originals with available sibling names.</summary>
    public IReadOnlyList<Node> Duplicate(IEnumerable<Node> selection)
    {
        var nodes = SelectionService.TopLevelNodes(selection).Where(node => node.Parent is not null).ToArray();
        var clones = sceneTree.DuplicateNodes(nodes);
        Run("Duplicate", nodes.Select(node => node.Parent!), () =>
        {
            for (var i = 0; i < nodes.Length; i++)
            {
                var node = nodes[i];
                var parent = node.Parent!;
                var name = NodeNaming.GetNextAvailable(node.Name, parent.Children.Select(child => child.Name));
                var clone = clones[i];
                clone.Name = name;
                sceneTree.AttachNode(clone, parent, parent.Children.IndexOf(node) + 1);
                clone.Awake(parent);
            }
        });
        return clones;
    }

    /// <summary>
    /// Attaches freshly copied subtrees to <paramref name="target"/>: beneath it when <paramref name="asChild"/> is
    /// set, otherwise beside it. Each copy keeps a name unique among its new siblings.
    /// </summary>
    /// <param name="nodes">The detached subtrees to attach.</param>
    /// <param name="target">The node to attach beneath or beside.</param>
    /// <param name="asChild">Whether the copies become children of <paramref name="target"/>.</param>
    /// <param name="label">The undo step's name.</param>
    public IReadOnlyList<Node> Paste(IReadOnlyList<Node> nodes, Node target, bool asChild, string label = "Paste")
    {
        ArgumentNullException.ThrowIfNull(target);
        if (nodes.Count == 0)
        {
            return [];
        }

        var parent = asChild ? target : target.Parent ?? target;
        Run(label, [parent], () =>
        {
            foreach (var node in nodes)
            {
                node.Name = NodeNaming.GetNextAvailable(node.Name, parent.Children.Select(child => child.Name));
                sceneTree.AttachNode(node, parent, parent.Children.Count);
                node.Awake(parent);
            }
        });
        return nodes;
    }

    /// <summary>Moves selected roots beneath a target, refusing cycles and preserving their world transforms.</summary>
    public void Reparent(IEnumerable<Node> selection, Node target) => Reparent(selection, target, null);

    /// <summary>Moves selected roots to a child insertion index measured before any removal. Null appends.</summary>
    public void Reparent(IEnumerable<Node> selection, Node target, int? index)
    {
        ArgumentNullException.ThrowIfNull(target);
        var nodes = SelectionService.TopLevelNodes(selection).Where(node => node.Parent is not null).ToArray();
        if (!CanReparent(nodes, target))
        {
            return;
        }

        Run("Reparent", nodes.Select(node => node.Parent!).Append(target).Concat(nodes), () =>
        {
            var insertion = Math.Clamp(index ?? target.Children.Count, 0, target.Children.Count);
            insertion -= nodes.Count(node => ReferenceEquals(node.Parent, target)
                && target.Children.IndexOf(node) < insertion);
            var transforms = nodes.Select(node => node.GlobalTransform).ToArray();
            foreach (var node in nodes)
            {
                sceneTree.DetachNode(node);
            }
            for (var i = 0; i < nodes.Length; i++)
            {
                sceneTree.AttachNode(nodes[i], target, insertion++);
                nodes[i].GlobalTransform = transforms[i];
            }
        });
    }

    /// <summary>Checks that moving these roots beneath the target will not create a cycle.</summary>
    public static bool CanReparent(IReadOnlyList<Node> nodes, Node target) =>
        nodes.Count > 0 && !nodes.Any(node => IsAncestor(node, target));

    void Run(string label, IEnumerable<Node> owners, Action change)
    {
        var targets = owners.Distinct().ToArray();
        if (targets.Length == 0)
        {
            return;
        }

        undo.BeginGesture();
        try
        {
            foreach (var owner in targets)
            {
                undo.RecordObject(owner, label);
            }

            change();
            sceneTree.MarkAssetModified();
        }
        finally { undo.EndGesture(); }
    }

    static bool IsAncestor(Node ancestor, Node node)
    {
        for (var current = node; current is not null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }
        }

        return false;
    }
}
