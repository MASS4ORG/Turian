namespace Gaya.Sdk;

/// <summary>Arithmetic over the order of a tab strip.</summary>
public static class DocumentTabs
{
    /// <summary>The tab a number of places from the active one, going around at the ends.</summary>
    /// <param name="tabs">The tabs in the order the strip shows them.</param>
    /// <param name="active">The active tab, or null or unlisted for none.</param>
    /// <param name="step">How many places to move; negative goes backwards.</param>
    /// <returns>
    /// The tab, or null when there are fewer than two; without an active tab, the first going forwards and the last
    /// going backwards.
    /// </returns>
    public static T? Neighbour<T>(IReadOnlyList<T> tabs, T? active, int step) where T : class
    {
        ArgumentNullException.ThrowIfNull(tabs);
        if (tabs.Count < 2)
        {
            return null;
        }

        var index = -1;
        for (var candidate = 0; active is not null && candidate < tabs.Count; candidate++)
        {
            if (ReferenceEquals(tabs[candidate], active))
            {
                index = candidate;
            }
        }

        if (index < 0)
        {
            return step < 0 ? tabs[^1] : tabs[0];
        }

        return tabs[(((index + step) % tabs.Count) + tabs.Count) % tabs.Count];
    }
}
