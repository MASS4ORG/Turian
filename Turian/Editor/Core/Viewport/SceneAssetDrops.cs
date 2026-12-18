namespace Turian.Editor.Core;

/// <summary>Asset drops into a scene: nodes named after their assets, and previews that run no scripts.</summary>
/// <param name="types">Holds the drop rules.</param>
/// <param name="panelId">The panel that takes the drops.</param>
/// <param name="database">The database the assets are read from.</param>
/// <param name="sceneTree">Supplies the open scene and its asset loader.</param>
public sealed class SceneAssetDrops(AssetTypeCatalog types, string panelId, AssetDatabase database, SceneTreeController sceneTree)
    : AssetDrops<Node>(types, panelId, () => new(database, sceneTree.AssetLoader, sceneTree.CurrentAsset?.Id))
{
    static readonly Type[] drawnTypes = [typeof(ModelComponent), typeof(MeshComponent), typeof(LightComponent), typeof(DecalComponent)];

    /// <inheritdoc />
    public override Node? Create(DroppableAsset<Node> asset)
    {
        var node = base.Create(asset);
        if (node is not null)
        {
            node.Name = asset.Name;
        }

        return node;
    }

    /// <summary>Creates the node a drag shows: the rule's own preview, else the dropped node with only what draws or lights.</summary>
    /// <param name="asset">An asset from <see cref="AssetDrops{TItem}.In"/>.</param>
    public Node? CreatePreview(DroppableAsset<Node> asset)
    {
        if (asset.Rule.CreatePreview is { } preview)
        {
            return Run(asset, preview);
        }

        var node = Create(asset);
        if (node is not null)
        {
            KeepDrawn(node);
        }

        return node;
    }

    static void KeepDrawn(Node node)
    {
        foreach (var component in node.Components.Where(static item => !drawnTypes.Contains(item.GetType())).ToList())
        {
            node.Components.Remove(component);
        }

        foreach (var child in node.Children)
        {
            KeepDrawn(child);
        }
    }
}
