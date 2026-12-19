namespace Turian.Editor.Core;

/// <summary>Drops nodes straight down until the lowest point of what they draw rests on the first surface below.</summary>
/// <param name="surfaces">The geometry the nodes can land on.</param>
public sealed class FloorSnap(SceneSurfacePicker surfaces)
{
    static readonly Vector3 down = -Vector3.UnitY;

    /// <summary>Moves the unlocked, visible top-level nodes of a selection, never the scene root, keeping rotation and scale.</summary>
    /// <param name="root">The scene root whose models are the floors.</param>
    /// <param name="selection">The selected nodes. The selected subtrees are never floors for one another.</param>
    /// <param name="view">The Scene view locks, visibility and layers.</param>
    /// <param name="before">Called with each node just before it moves, so its change can be recorded.</param>
    /// <returns>The nodes that were moved.</returns>
    public IReadOnlyList<Node> Apply(Node root, IEnumerable<Node> selection, SceneViewSettings view,
        Action<Node>? before = null)
    {
        var nodes = SelectionService.TopLevelNodes(selection.Where(node =>
            !ReferenceEquals(node, root) && view.CanSelect(node) && view.IsVisible(node)));
        // Every landing is worked out before anything moves, so one node's new place is nobody else's floor.
        var landings = nodes.Select(node => (Node: node, Drop: DropOf(root, node, nodes, view))).ToArray();
        foreach (var (node, drop) in landings)
        {
            before?.Invoke(node);
            node.GlobalTransform = node.GlobalTransform with { Position = node.GlobalTransform.Position + (Vector3.UnitY * drop) };
        }

        return [.. landings.Select(static landing => landing.Node)];
    }

    /// <summary>The signed height a node must move by to rest on the first surface below it, else on Y = 0.</summary>
    float DropOf(Node root, Node node, IReadOnlyList<Node> selected, SceneViewSettings view)
    {
        var position = node.GlobalTransform.Position;
        var box = SceneBounds.Of(node, surfaces);
        if (box.IsEmpty)
        {
            box = new Bounds(position, position);
        }

        // One ray per corner of the footprint and one through its middle, so a tilted floor is met by whichever side
        // reaches it first. Starting at half height lifts a node that sinks into the floor, yet never onto something
        // beside its upper half, as a chair pushed under a table would be.
        var floor = float.NegativeInfinity;
        foreach (var (x, z) in Columns(box))
        {
            var hit = surfaces.Pick(root, new Ray(new Vector3(x, box.Center.Y, z), down), view,
                hitNode => SceneBounds.IsWithin(hitNode, selected));
            floor = hit is { } surface ? MathF.Max(floor, surface.Point.Y) : floor;
        }

        return (float.IsNegativeInfinity(floor) ? 0f : floor) - box.Min.Y;
    }

    static IEnumerable<(float X, float Z)> Columns(Bounds box)
    {
        yield return (box.Center.X, box.Center.Z);
        yield return (box.Min.X, box.Min.Z);
        yield return (box.Max.X, box.Min.Z);
        yield return (box.Min.X, box.Max.Z);
        yield return (box.Max.X, box.Max.Z);
    }
}
