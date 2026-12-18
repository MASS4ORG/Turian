namespace Gaya.Plugin.Turian;

/// <summary>
/// Moves that follow the geometry under the pointer: Ctrl+Shift dragging the Move centre handle lays the selection on
/// the surface, and holding V snaps a vertex of the selection onto another object's. Both ride the gizmo's own drag, so
/// the undo step is the gizmo's.
/// </summary>
sealed partial class SceneViewport
{
    /// <summary>How close, in pixels, the pointer must be to a vertex for the dragged vertex to snap onto it.</summary>
    const float vertexSnapRadius = 16f;

    SurfaceMove? surfaceMove;
    IReadOnlyList<Node> dragNodes = [];

    /// <summary>Takes over the Move centre handle's drag while Ctrl+Shift or the vertex key is held.</summary>
    bool OnFreeMove(TransformSelection selection, Vector2 pointer)
    {
        if (vertexDrag is not null)
        {
            return MoveByVertex(selection, pointer);
        }

        return ctrlHeld && shiftHeld && MoveOnSurface(selection, pointer);
    }

    /// <summary>Remembers what the drag moves and, for a surface drag, the frame and bounds it rests on.</summary>
    void BeginSnapDrag()
    {
        surfaceMove = null;
        dragNodes = [];
        if (Gizmo.DragSelection is not { } selection || Gizmo.Axis != TransformGizmoAxis.Center
            || Gizmo.HandleMode != TransformGizmoMode.Translate)
        {
            return;
        }

        dragNodes = selection.Nodes;
        var pose = new Transform
        {
            Position = selection.Pivot,
            Orientation = Gizmo.SelectedNode?.GlobalTransform.Orientation ?? Quaternion.Identity,
        };
        var toFrame = SurfaceMove.WorldToFrame(pose);
        var bounds = dragNodes.Aggregate(Bounds.Empty,
            (union, node) => union.Encapsulate(SceneBounds.Of(node, surfaces, toFrame)));
        surfaceMove = new SurfaceMove(pose, bounds);
    }

    void EndSnapDrag()
    {
        surfaceMove = null;
        dragNodes = [];
        vertexDrag = null;
        vertexTarget = null;
    }

    bool MoveOnSurface(TransformSelection selection, Vector2 pointer)
    {
        if (surfaceMove is null || service is null || sceneTree.CurrentSceneRoot is not { } root
            || CameraMath.ScreenPointToRay(service.Camera, pointer, ViewportSize) is not { } ray)
        {
            return false;
        }

        var hit = surfaces.Pick(root, ray, cameraSettings.View, node => SceneBounds.IsWithin(node, dragNodes));
        var (_, point, normal) = ModelPlacement.Resolve(hit, ray, service.Camera.FarPlane);
        selection.MoveFrame(surfaceMove.Start, surfaceMove.Place(point, normal, cameraSettings.Tools.AlignToSurface));
        return true;
    }
}
