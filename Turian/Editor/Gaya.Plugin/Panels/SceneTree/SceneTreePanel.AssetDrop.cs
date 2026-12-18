namespace Gaya.Plugin.Turian;

/// <summary>Assets that become nodes, dropped on a row, become that node's last children.</summary>
sealed partial class SceneTreePanel
{
    readonly AssetTypeCatalog types;
    readonly SceneAssetDrops drops;
    IReadOnlyList<AssetEntry>? offeredEntries;

    bool CanDropAssets(ReferenceDragPayload payload) =>
        !sceneTree.IsShowingRuntimeScene && OfferedAssets(payload).Count > 0;

    // The tree asks every frame of a drag, so an asset is only checked again for another drag.
    IReadOnlyList<DroppableAsset<Node>> OfferedAssets(ReferenceDragPayload payload)
    {
        if (!ReferenceEquals(offeredEntries, payload.Entries))
        {
            drops.Forget();
            offeredEntries = payload.Entries;
        }

        return drops.In(payload.Entries);
    }

    bool DropAssets(TreeItem item, object payload)
    {
        if (payload is not ReferenceDragPayload dragged || !CanDropAssets(dragged))
        {
            return false;
        }

        if (item.Tag is Node target && !view.IsLocked(target))
        {
            var assets = OfferedAssets(dragged);
            var nodes = assets.Select(drops.Create).OfType<Node>().ToArray();
            if (nodes.Length > 0)
            {
                AttachPasted(nodes, target, asChild: true, SceneAssetDrops.Label(assets));
            }
        }

        return true;
    }
}
