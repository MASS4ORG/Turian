namespace Turian.Editor.Core;

/// <summary>The rules that turn an asset into a scene node.</summary>
public static class SceneDropRules
{
    /// <summary>A model becomes a linked instance of its imported hierarchy.</summary>
    public static AssetDropRule<Node> Model { get; } = new("Place Model", static entry => entry.AssetMetadata is ModelAsset,
        static (asset, context) =>
            ModelPlacement.CreateModelNode(context.Database, asset.Id, asset.DisplayName, context.Loader));

    /// <summary>A prefab becomes a linked instance, unless it is the open scene or contains it.</summary>
    public static AssetDropRule<Node> Prefab { get; } = new("Place Prefab", static entry => entry.AssetMetadata is Prefab,
        static (asset, context) =>
            ModelPlacement.CreatePrefabNode(context.Database, asset.Id, asset.DisplayName, context.Loader))
    {
        Allows = static (asset, context) => context.OpenAsset is not { } open || !PrefabInstances.Contains(asset.Id, open,
            id => PrefabInstances.ReadPrefabJson(context.Database, id)),
    };

    /// <summary>A rule whose node carries one component that references the asset.</summary>
    /// <param name="label">The undo step's name.</param>
    /// <param name="matches">Whether the rule handles an asset.</param>
    /// <param name="component">Creates the component from the asset id.</param>
    public static AssetDropRule<Node> Component(string label, Func<AssetEntry, bool> matches,
        Func<Guid, Component> component) => new(label, matches, (asset, _) =>
        {
            var node = new Node();
            node.AddComponent(component(asset.Id));
            return node;
        });
}
