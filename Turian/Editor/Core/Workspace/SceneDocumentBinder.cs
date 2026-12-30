namespace Turian.Editor.Core;

/// <summary>
/// Keeps the scene tree in step with the open documents: opening an asset loads its scene, saving one
/// writes it back, closing one drops the cached hierarchy. A shell attaches this once instead of
/// re-deriving the wiring.
/// </summary>
public sealed class SceneDocumentBinder(
    AssetManager assets,
    SceneTreeController sceneTree,
    NodeInspectorController inspector) : IDisposable
{
    bool attached;

    /// <summary>Subscribes to the asset manager. Calling it twice does nothing.</summary>
    public void Attach()
    {
        if (attached)
        {
            return;
        }

        assets.AssetOpened += sceneTree.OpenAsset;
        assets.AssetSaved += sceneTree.SaveAsset;
        assets.AssetClosed += OnAssetClosed;
        sceneTree.SceneReloaded += OnSceneReloaded;
        attached = true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (!attached)
        {
            return;
        }

        assets.AssetOpened -= sceneTree.OpenAsset;
        assets.AssetSaved -= sceneTree.SaveAsset;
        assets.AssetClosed -= OnAssetClosed;
        sceneTree.SceneReloaded -= OnSceneReloaded;
        attached = false;
    }

    // The selection held the old hierarchy's nodes; the same ids stay selected where they still exist.
    void OnSceneReloaded(Guid assetId, Node oldRoot, Node newRoot)
    {
        if (sceneTree.CurrentAsset?.Id != assetId)
        {
            return;
        }

        var active = inspector.SelectedNode?.Id;
        var nodes = inspector.SelectedNodes
            .Select(node => SceneTreeController.FindNodeById(newRoot, node.Id))
            .OfType<Node>()
            .ToList();
        var selected = nodes.Find(node => node.Id == active) ?? nodes.FirstOrDefault();
        assets.OpenNode(selected);
        inspector.SelectMany(nodes, selected);
    }

    void OnAssetClosed(Asset asset)
    {
        sceneTree.CloseAsset(asset.Id);

        // The inspector was showing a node from a hierarchy that no longer exists.
        if (sceneTree.CurrentSceneRoot is null)
        {
            inspector.ClearSelection();
        }
    }
}
