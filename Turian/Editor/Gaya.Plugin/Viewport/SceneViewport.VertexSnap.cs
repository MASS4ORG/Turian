namespace Gaya.Plugin.Turian;

/// <summary>Vertex snapping: with the vertex key held, a Move drag carries a vertex of the selection onto another object's.</summary>
sealed partial class SceneViewport
{
    VertexSnap? vertexSnap;
    SnapVertex? vertexHover;
    SnapVertex? vertexDrag;
    SnapVertex? vertexTarget;
    (Vector2 Pointer, Matrix4x4 View, Matrix4x4 Projection, Transform Active, int Count) hoverKey;

    bool VertexSnapAvailable => vertexKeyHeld && !playMode.IsActive && Gizmo.Mode == TransformGizmoMode.Translate
        && inspector.SelectedNodes.Count > 0;

    VertexSnap Vertices => vertexSnap ??= new VertexSnap(surfaces);

    /// <summary>Highlights the selection's vertex nearest the pointer while the vertex key is held and nothing is dragged.</summary>
    void UpdateVertexHover(Vector2 pointer, bool hovered)
    {
        if (!hovered || Gizmo.IsDragging || !VertexSnapAvailable || service is null)
        {
            vertexHover = null;
            hoverKey = default;
            return;
        }

        var key = HoverKey(pointer, service.Camera);
        if (!key.Equals(hoverKey))
        {
            hoverKey = key;
            vertexHover = NearestSelectedVertex(pointer);
        }
    }

    (Vector2, Matrix4x4, Matrix4x4, Transform, int) HoverKey(Vector2 pointer, ICamera camera) =>
        (pointer, camera.GetViewMatrix(), camera.GetProjectionMatrix(),
            inspector.SelectedNode?.GlobalTransform ?? Transform.Identity, inspector.SelectedNodes.Count);

    SnapVertex? NearestSelectedVertex(Vector2 pointer)
    {
        var roots = SelectionService.TopLevelNodes(inspector.SelectedNodes.Where(node =>
            cameraSettings.View.CanSelect(node) && cameraSettings.View.IsVisible(node)));
        return Vertices.Nearest(roots, includeRoots: true, service!.Camera, ViewportSize, pointer,
            float.PositiveInfinity, cameraSettings.View);
    }

    /// <summary>Starts a vertex drag from the vertex nearest the pointer.</summary>
    /// <returns>False when the vertex key is not usable or the selection has no vertex, so the press goes to the gizmo.</returns>
    bool BeginVertexDrag(Vector2 pointer)
    {
        if (!VertexSnapAvailable || service is null || NearestSelectedVertex(pointer) is not { } source)
        {
            return false;
        }

        vertexDrag = source;
        if (Gizmo.BeginFreeMove(pointer, service.Camera, ViewportSize))
        {
            return true;
        }

        vertexDrag = null;
        return false;
    }

    /// <summary>Lands the dragged vertex on the nearest vertex of another object, if the pointer is close to one.</summary>
    bool MoveByVertex(TransformSelection selection, Vector2 pointer)
    {
        vertexTarget = null;
        if (!vertexKeyHeld || vertexDrag is not { } source || service is null
            || sceneTree.CurrentSceneRoot is not { } root)
        {
            return false;
        }

        vertexTarget = Vertices.Nearest([root], includeRoots: false, service.Camera, ViewportSize, pointer,
            vertexSnapRadius, cameraSettings.View, node => SceneBounds.IsWithin(node, dragNodes));
        if (vertexTarget is not { } target)
        {
            return false;
        }

        selection.Translate(target.World - source.World);
        return true;
    }

    void DrawVertexSnap(Gizmos gizmos)
    {
        var (vertex, color) = Gizmo.IsDragging ? (vertexTarget, Gizmo.DragColor) : (vertexHover, Gizmo.HoverColor);
        if (service is not null && vertex is { } marked)
        {
            TransformGizmo.DrawMarker(gizmos, service.Camera, ViewportSize, marked.World, color);
        }
    }
}
