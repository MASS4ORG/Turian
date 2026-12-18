namespace Gaya.Plugin.Turian;

/// <summary>Dropping a material asset on a Scene Tree row assigns it to the model components of that node.</summary>
sealed partial class SceneTreePanel
{
    readonly AssetDatabase materialDatabase;

    /// <summary>Assigns a dropped material to every slot of the row's own models; false when the payload is no material.</summary>
    bool DropMaterial(TreeItem item, object payload)
    {
        if (payload is not ReferenceDragPayload dragged
            || MaterialAssignment.FirstMaterial(dragged.Entries, types, GayaPlugin.SceneTreePanelId) is not { } id)
        {
            return false;
        }

        if (item.Tag is Node node && !view.IsLocked(node) && !sceneTree.IsShowingRuntimeScene)
        {
            new MaterialAssignment(sceneTree, undo, new SceneSurfacePicker(model =>
                new ModelAsset { Id = model }.ReadGeometry(materialDatabase))).Assign(node, id);
        }

        return true;
    }
}
