namespace Turian.Editor.Core;

public sealed partial class AssetTypeCatalog
{
    readonly List<object> dropRules = [SceneDropRules.Model, SceneDropRules.Prefab];

    /// <summary>Lets an asset type be dropped into a document type; a brick uses it for either one, or to replace a built-in rule.</summary>
    /// <typeparam name="TItem">What the target document is made of.</typeparam>
    /// <param name="rule">The rule.</param>
    /// <returns>The registration; disposing it removes the rule.</returns>
    public IDisposable Add<TItem>(AssetDropRule<TItem> rule) where TItem : class
    {
        ArgumentNullException.ThrowIfNull(rule);
        dropRules.Add(rule);
        return new ContributionLifetime(() => dropRules.Remove(rule));
    }

    /// <summary>The rule for dropping an asset in a panel: the panel's own before a general one, and the latest added of those.</summary>
    /// <typeparam name="TItem">What the target document is made of.</typeparam>
    /// <param name="entry">An asset browser entry.</param>
    /// <param name="panelId">The panel the asset is over.</param>
    /// <returns>The rule, or null when the asset cannot become such an item.</returns>
    public AssetDropRule<TItem>? DropRuleFor<TItem>(AssetEntry entry, string panelId) where TItem : class
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.AssetMetadata is null || entry.AssetMetadata.Id == Guid.Empty)
        {
            return null;
        }

        var rules = dropRules.OfType<AssetDropRule<TItem>>().Reverse()
            .Where(rule => rule.PanelId is null || rule.PanelId == panelId)
            .OrderByDescending(static rule => rule.PanelId is not null);
        return rules.FirstOrDefault(rule => Guarded(rule.Label, () => rule.Matches(entry)));
    }

    /// <summary>Runs a rule's code, so that one which throws counts as giving no answer instead of ending the frame.</summary>
    internal static T? Guarded<T>(string label, Func<T?> call)
    {
        try
        {
            return call();
        }
        catch (Exception ex)
        {
            Log.Logger.LogError(ex, "{Rule} failed for a dragged asset", label);
            return default;
        }
    }
}
