namespace Gaya.Plugin.Turian;

sealed partial class SceneTreePanel
{
    /// <summary>A node row carries its node id, so it can be dropped on a reference field.</summary>
    static object? DragPayload(TreeItem item) =>
        item.Tag is Node node ? new ReferenceDragPayload(node.Id, node.Name) : null;

    bool CanDrop(object payload) => payload is ScriptDragPayload drop
                    && typeof(Component).IsAssignableFrom(drop.ComponentType)
                || payload is ReferenceDragPayload dragged && (sceneTree.FindNodeById(dragged.Id) is not null
                    || MaterialAssignment.FirstMaterial(dragged.Entries, types, GayaPlugin.SceneTreePanelId) is not null || CanDropAssets(dragged));

    void DrawRowDrop(Gui gui, TreeItem item)
    {
        if (!gui.IsDragging || item.Tag is not Node target)
        {
            return;
        }
        var row = gui.CurrentNode;
        var rect = row.Rect;
        if (rect.Height <= 0f)
        {
            return;
        }
        var mouse = row.ScreenToLocal(gui.Input.MousePosition);
        var position = rect.Contains(mouse) ? (mouse.Y - rect.Y) / rect.Height : 0.5f;
        var destination = NodeDropDestination(item, target, position);
        Node? dragged = null;

        // Assign the shared boundary to the next row so only one indicator is visible there.
        var hitArea = new Rect(rect.X, rect.Y, rect.W, MathF.BitDecrement(rect.Y + rect.H) - rect.Y);
        var drop = gui.DropTarget(hitArea, $"scene-tree/drop/{item.Id}",
            canAccept: (object payload) =>
            {
                if (view.IsLocked(target))
                {
                    return false;
                }
                dragged = payload is ReferenceDragPayload reference ? sceneTree.FindNodeById(reference.Id) : null;
                return dragged is null ? CanDrop(payload) : CanDropNode(dragged, target, destination.Parent);
            },
            onDrop: payload => Drop(item, payload, position));
        var style = ExcaliburStyles.DroppableArea(gui);
        if (drop.IsAccepted && dragged is not null && destination.Index.HasValue)
        {
            var inset = ThemeTokens.Current.Spacing;
            var height = ThemeTokens.Current.FocusRingWidth;
            var x = Math.Max(rect.X + inset, row.Children[0].InnerRect.X);
            if (ReferenceEquals(destination.Parent, target))
            {
                x += gui.ResolvePart("tree-row").GetLength("indent") ?? 14f;
            }
            var y = position < 0.25f ? rect.Y : rect.Y + rect.H - height;
            gui.DrawRect(new Rect(x, y, Math.Max(0f, rect.X + rect.W - inset - x), height),
                style.Accepted ?? ThemeTokens.Current.Accent);
        }
        else
        {
            gui.DrawDropIndicator(drop.State, style: style);
        }
    }

    (Node Parent, int? Index) NodeDropDestination(TreeItem item, Node target, float position)
    {
        if (position > 0.75f && item.HasChildren && !ActiveState.IsCollapsed(item.Id, item.Depth))
        {
            return (target, 0);
        }
        return target.Parent is { } parent && position is < 0.25f or > 0.75f
            ? (parent, parent.Children.IndexOf(target) + (position > 0.75f ? 1 : 0)) : (target, null);
    }

    bool CanDropNode(Node dragged, Node target, Node parent)
    {
        if (dragged.Parent is null || view.IsLocked(dragged) || ReferenceEquals(dragged, target))
        {
            return false;
        }
        var moving = inspector.SelectedNodes.Contains(dragged) ? EditableSelection() : [dragged];
        return NodeSelectionOperations.CanReparent(moving, parent);
    }

    void Drop(TreeItem item, object payload, float rowPosition)
    {
        if (DropMaterial(item, payload) || DropAssets(item, payload))
        {
            return;
        }

        if (item.Tag is Node node && !view.IsLocked(node) && payload is ScriptDragPayload drop)
        {
            DropComponent(node, drop.ComponentType);
        }

        DropNode(item, payload, rowPosition);
    }

    /// <summary>A node row dropped at an edge moves beside the target. A center drop makes it a child.</summary>
    void DropNode(TreeItem item, object payload, float rowPosition)
    {
        if (item.Tag is Node target && !view.IsLocked(target) && payload is ReferenceDragPayload dragged
            && sceneTree.FindNodeById(dragged.Id) is { } dropped && !view.IsLocked(dropped))
        {
            var destination = NodeDropDestination(item, target, rowPosition);
            if (CanDropNode(dropped, target, destination.Parent))
            {
                ReparentSelection(dropped, destination.Parent, destination.Index);
            }
        }
    }

    void DropComponent(Node node, Type type)
    {
        if (!inspector.SelectedNodes.Contains(node))
        {
            inspector.Select(node);
        }

        undo.BeginGesture();
        try
        {
            var editable = inspector.SelectedNodes.Where(selected => !view.IsLocked(selected)).ToArray();
            foreach (var selected in editable)
            {
                undo.RecordObject(selected, "Add Component");
            }

            if (inspector.AddComponents(editable, type))
            {
                Invalidate();
            }
        }
        finally { undo.EndGesture(); }
    }
}
