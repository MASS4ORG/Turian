namespace Turian.Editor.Core;

/// <summary>What a drop rule may use while it builds an item.</summary>
/// <param name="Database">The database the assets are read from.</param>
/// <param name="Loader">Resolves data assets the item references, or null to leave them pending.</param>
/// <param name="OpenAsset">The id of the document the asset is dropped into, or null when there is none.</param>
public sealed record AssetDropContext(AssetDatabase Database, IAssetLoader? Loader, Guid? OpenAsset);

/// <summary>
/// What one kind of asset becomes when it is dragged into a document made of <typeparamref name="TItem"/>, such as a
/// <see cref="Node"/> for a scene. A brick adds its own pairs of asset and document through <see cref="AssetTypeCatalog.Add{TItem}"/>.
/// </summary>
/// <typeparam name="TItem">What the target document is made of; every panel that edits such a document shares its rules.</typeparam>
/// <param name="Label">The undo step's name, such as <c>Place Model</c>.</param>
/// <param name="Matches">Whether the rule handles an asset; it runs on every frame of a drag, so it reads no files.</param>
/// <param name="Create">Builds the item, not yet part of the document, or returns null when it cannot.</param>
public sealed record AssetDropRule<TItem>(string Label, Func<AssetEntry, bool> Matches,
    Func<Asset, AssetDropContext, TItem?> Create) where TItem : class
{
    /// <summary>The only panel the rule applies in, where it wins over general ones; null applies it in every panel.</summary>
    public string? PanelId { get; init; }

    /// <summary>Refuses a matching asset that must not go into the open document; null allows all. Its answer is kept for one drag.</summary>
    public Func<Asset, AssetDropContext, bool>? Allows { get; init; }

    /// <summary>Builds what a drag shows before the drop; null leaves the choice to the panel.</summary>
    public Func<Asset, AssetDropContext, TItem?>? CreatePreview { get; init; }
}
