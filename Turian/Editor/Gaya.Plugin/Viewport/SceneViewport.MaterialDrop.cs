namespace Gaya.Plugin.Turian;

/// <summary>The Scene viewport's drop of a material asset: a live render-time preview on the hovered submesh, then assignment.</summary>
sealed partial class SceneViewport
{
    const string materialDropId = "scene/materialDrop";

    MaterialAssignment? materialAssignment;
    (ModelComponent Component, int SubMesh, Guid Material, bool All)? materialTarget;

    /// <summary>Handles a drag whose payload carries a material; null when the payload is not a material drop.</summary>
    DropTargetState? OfferMaterialDrop(Gui gui, Rect rect)
    {
        if (!gui.TryPeekPayload<ReferenceDragPayload>(out var payload)
            || MaterialAssignment.FirstMaterial(payload.Entries, types, GayaPlugin.ViewportPanelId) is not { } material)
        {
            ClearMaterialPreview();
            return null;
        }

        DiscardDropPreview();
        var result = gui.DropTarget<ReferenceDragPayload>(materialDropId,
            canAccept: _ => FindMaterialTarget(gui, rect, material), onDrop: _ => AssignDroppedMaterial());
        if (result.IsAccepted && materialTarget is { } target && service is not null)
        {
            service.MaterialOverride = new MaterialOverride(target.Component, target.All ? -1 : target.SubMesh,
                new AssetReference<MaterialAsset>(target.Material));
        }
        else
        {
            ClearMaterialPreview();
        }

        return result.State;
    }

    bool FindMaterialTarget(Gui gui, Rect rect, Guid material)
    {
        materialTarget = null;
        var pointer = gui.Input.MousePosition;
        if (!isActive() || playMode.IsActive || !rect.Contains(pointer)
            || SurfaceUnder(pointer, rect) is not { Component: ModelComponent component } hit
            || !cameraSettings.View.CanSelect(hit.Node))
        {
            return false;
        }

        var all = gui.Input.IsKeyDown(KeyboardKey.LeftAlt) || gui.Input.IsKeyDown(KeyboardKey.RightAlt);
        materialTarget = (component, hit.SubMesh, material, all);
        return true;
    }

    SurfaceHit? SurfaceUnder(Vector2 pointer, Rect rect) =>
        service is not null && sceneTree.CurrentSceneRoot is { } root && DropRay(pointer, rect, service.Camera) is { } ray
            ? surfaces.Pick(root, ray, cameraSettings.View)
            : null;

    /// <summary>Assigns the hovered material as one undo step; the selection is left as it is.</summary>
    void AssignDroppedMaterial()
    {
        if (materialTarget is { } target)
        {
            materialAssignment ??= new MaterialAssignment(sceneTree, undo, surfaces);
            materialAssignment.Assign(target.Component, target.All ? -1 : target.SubMesh, target.Material);
        }

        ClearMaterialPreview();
    }

    void ClearMaterialPreview()
    {
        materialTarget = null;
        if (service is not null)
        {
            service.MaterialOverride = null;
        }
    }
}
