namespace Turian.Editor.Core;

/// <summary>A dragged asset that a panel can take, with the rule that turns it into an item.</summary>
/// <typeparam name="TItem">What the target document is made of.</typeparam>
/// <param name="Asset">The dragged asset.</param>
/// <param name="Name">The file name without its extension.</param>
/// <param name="Rule">What turns the asset into an item.</param>
public readonly record struct DroppableAsset<TItem>(Asset Asset, string Name, AssetDropRule<TItem> Rule) where TItem : class;

/// <summary>
/// A panel's side of asset drops: which assets of a drag it can take and the items they become. The panel decides only where
/// an item goes.
/// </summary>
/// <typeparam name="TItem">What the panel's document is made of.</typeparam>
/// <param name="types">Holds the drop rules.</param>
/// <param name="panelId">The panel that takes the drops.</param>
/// <param name="context">Supplies the open document's context.</param>
public class AssetDrops<TItem>(AssetTypeCatalog types, string panelId, Func<AssetDropContext> context) where TItem : class
{
    // A drag asks about the same few assets every frame, so each is read once until the drag ends.
    readonly Dictionary<Guid, bool> allowed = [];

    /// <summary>The assets the panel can take, in order, without those their rule refuses for the open document.</summary>
    /// <param name="entries">The dragged Asset Browser entries.</param>
    public IReadOnlyList<DroppableAsset<TItem>> In(IReadOnlyList<AssetEntry>? entries) =>
        [.. (entries ?? []).Select(AsDroppable).OfType<DroppableAsset<TItem>>().Where(IsAllowed)];

    /// <summary>Forgets what was learned about the assets, once the drag is over.</summary>
    public void Forget() => allowed.Clear();

    /// <summary>Creates the item an asset becomes, or null when its rule cannot.</summary>
    /// <param name="asset">An asset from <see cref="In"/>.</param>
    public virtual TItem? Create(DroppableAsset<TItem> asset) => Run(asset, asset.Rule.Create);

    /// <summary>The undo step's name for dropping these assets together.</summary>
    /// <param name="assets">Assets from <see cref="In"/>.</param>
    public static string Label(IReadOnlyList<DroppableAsset<TItem>> assets)
    {
        var labels = assets.Select(static asset => asset.Rule.Label).Distinct().ToArray();
        return labels.Length == 1 ? labels[0] : "Place Assets";
    }

    /// <summary>Runs one of a rule's factories in the open document's context, or returns null when it throws.</summary>
    protected TItem? Run(DroppableAsset<TItem> asset, Func<Asset, AssetDropContext, TItem?> factory) =>
        AssetTypeCatalog.Guarded(asset.Rule.Label, () => factory(asset.Asset, context()));

    DroppableAsset<TItem>? AsDroppable(AssetEntry entry) =>
        entry.AssetMetadata is { } asset && types.DropRuleFor<TItem>(entry, panelId) is { } rule
            ? new DroppableAsset<TItem>(asset, Path.GetFileNameWithoutExtension(entry.AbsolutePath), rule)
            : null;

    bool IsAllowed(DroppableAsset<TItem> item)
    {
        if (!allowed.TryGetValue(item.Asset.Id, out var verdict))
        {
            verdict = item.Rule.Allows is not { } allows
                || AssetTypeCatalog.Guarded(item.Rule.Label, () => allows(item.Asset, context()));
            allowed[item.Asset.Id] = verdict;
        }

        return verdict;
    }
}
