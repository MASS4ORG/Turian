namespace Turian.Editor.Core;

/// <summary>Composes browser filters independently of the view displaying their results.</summary>
public sealed record AssetFilter
{
    /// <summary>Case-insensitive filename text and optional <c>type:</c>, <c>label:</c> or <c>is:favorite</c> terms.</summary>
    public string Name { get; init; } = "";

    /// <summary>Allowed kind ids, including folder and other; an empty set allows every kind.</summary>
    public IReadOnlySet<string> Types { get; init; } = new HashSet<string>();

    /// <summary>Labels an asset must all carry.</summary>
    public IReadOnlySet<string> Labels { get; init; } = new HashSet<string>();

    /// <summary>Restricts results to favorite paths.</summary>
    public bool FavoritesOnly { get; init; }
}

/// <summary>Queries assets with stable folder-first ordering.</summary>
public static class AssetQuery
{
    /// <summary>The kind used for directories.</summary>
    public const string FolderType = "folder";

    /// <summary>The kind used for unregistered extensions.</summary>
    public const string OtherType = "other";

    sealed record SearchTerms(IReadOnlyList<string> Names, IReadOnlySet<string> Types,
        IReadOnlySet<string> Labels, bool FavoritesOnly, bool InvalidType);

    /// <summary>Returns current-folder contents, or project-wide results while any filter is active.</summary>
    public static IReadOnlyList<AssetEntry> Apply(IEnumerable<AssetEntry> entries, string folder,
        AssetFilter filter, AssetTypeCatalog catalog, IReadOnlySet<string> favorites)
    {
        var global = IsActive(filter);
        var terms = ParseSearch(filter.Name, catalog);
        return [.. entries.Where(entry => global ? entry.ParentPath is not null : entry.ParentPath == folder)
            .Where(entry => Matches(entry, filter, terms, catalog, favorites, keepFolders: !global))
            .OrderByDescending(entry => entry.IsDirectory)
            .ThenBy(entry => Path.GetFileName(entry.AbsolutePath), StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.AbsolutePath, StringComparer.Ordinal)];
    }

    /// <summary>Whether results need to span the project rather than just the current folder.</summary>
    public static bool IsActive(AssetFilter filter) => filter.Name.Length > 0 || filter.Types.Count > 0
        || filter.Labels.Count > 0 || filter.FavoritesOnly;

    /// <summary>Tests all active filters; browsing folders remain navigable outside a results view.</summary>
    public static bool Matches(AssetEntry entry, AssetFilter filter, AssetTypeCatalog catalog,
        IReadOnlySet<string> favorites, bool keepFolders = false)
        => Matches(entry, filter, ParseSearch(filter.Name, catalog), catalog, favorites, keepFolders);

    static bool Matches(AssetEntry entry, AssetFilter filter, SearchTerms terms, AssetTypeCatalog catalog,
        IReadOnlySet<string> favorites, bool keepFolders)
    {
        if (keepFolders && entry.IsDirectory)
        {
            return true;
        }

        if (!NameMatches(Path.GetFileName(entry.AbsolutePath), terms.Names))
        {
            return false;
        }

        if ((filter.FavoritesOnly || terms.FavoritesOnly) && !favorites.Contains(entry.AbsolutePath))
        {
            return false;
        }

        return !terms.InvalidType && MatchesType(entry, filter.Types, catalog)
            && (terms.Types.Count == 0 || MatchesType(entry, terms.Types, catalog))
            && MatchesLabels(entry, filter.Labels) && MatchesLabels(entry, terms.Labels);
    }

    // Every name term must appear in the file name, ignoring case.
    static bool NameMatches(string name, IEnumerable<string> terms) =>
        terms.All(term => name.Contains(term, StringComparison.OrdinalIgnoreCase));

    static SearchTerms ParseSearch(string search, AssetTypeCatalog catalog)
    {
        var names = new List<string>();
        var kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var labels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var favorite = false;
        var invalidType = false;
        foreach (var token in SearchTokens(search))
        {
            var separator = token.IndexOf(':');
            if (separator > 0)
            {
                var key = token[..separator];
                var value = token[(separator + 1)..];
                if (key.Equals("type", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                {
                    invalidType |= !AddType(value, catalog, kinds);
                    continue;
                }
                if (key.Equals("label", StringComparison.OrdinalIgnoreCase) && value.Length > 0)
                {
                    labels.Add(value);
                    continue;
                }
            }

            if (token.Equals("is:favorite", StringComparison.OrdinalIgnoreCase))
            {
                favorite = true;
            }
            else
            {
                names.Add(token);
            }
        }

        return new SearchTerms(names, kinds, labels, favorite, invalidType);
    }

    static IEnumerable<string> SearchTokens(string search)
    {
        for (var index = 0; index < search.Length;)
        {
            while (index < search.Length && char.IsWhiteSpace(search[index])) { index++; }
            if (index == search.Length) { yield break; }
            var start = index;
            var quoted = false;
            while (index < search.Length)
            {
                if (search[index] == '"') { quoted = !quoted; index++; continue; }
                if (!quoted && char.IsWhiteSpace(search[index])) { break; }
                index++;
            }
            var token = search[start..index].Replace("\"", "", StringComparison.Ordinal);
            if (token.Length > 0) { yield return token; }
        }
    }

    static bool AddType(string value, AssetTypeCatalog catalog, HashSet<string> kinds)
    {
        if (value.Equals("folder", StringComparison.OrdinalIgnoreCase)) { kinds.Add(FolderType); return true; }
        if (value.Equals("other", StringComparison.OrdinalIgnoreCase)) { kinds.Add(OtherType); return true; }
        var found = false;
        foreach (var type in catalog.Types.Where(type => type.Id.Equals(value, StringComparison.OrdinalIgnoreCase)
                     || type.DisplayName.Equals(value, StringComparison.OrdinalIgnoreCase)))
        {
            kinds.Add(type.Id);
            found = true;
        }
        return found;
    }

    static bool MatchesType(AssetEntry entry, IReadOnlySet<string> types, AssetTypeCatalog catalog)
    {
        if (types.Count == 0) { return true; }
        var kind = entry.IsDirectory ? FolderType : catalog.Resolve(entry)?.Id ?? OtherType;
        return types.Contains(kind) || !entry.IsDirectory
            && (types.Contains(catalog.Resolve(entry.AbsolutePath)?.Id ?? OtherType)
                || catalog.MatchesPresentation(entry, types));
    }

    static bool MatchesLabels(AssetEntry entry, IReadOnlySet<string> labels) => labels.Count == 0
        || entry.AssetMetadata is { } asset && labels.All(label => asset.Labels
            .Contains(label, StringComparer.OrdinalIgnoreCase));
}
