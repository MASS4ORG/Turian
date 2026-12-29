using Turian.Editor.Core;

namespace Turian.BuildInsights.Studio;

public sealed partial class BuildInsightsPanel
{
    List<AssetRow> ProjectRows()
    {
        var key = $"{scope}\n{filter}\n{manifest!.Assets.Count}";
        if (string.Equals(projectionKey, key, StringComparison.Ordinal) && cachedRows is not null)
        {
            return cachedRows;
        }

        projectionKey = key;
        IEnumerable<BuildManifestAsset> assets = manifest!.Assets;
        if (scope == "Largest")
        {
            assets = assets.Where(static asset => asset.Packages.Count > 0);
        }
        else if (scope == "Untracked")
        {
            var unused = graph!.Unused().Select(static asset => asset.Id).ToHashSet();
            assets = assets.Where(asset => unused.Contains(asset.Id));
        }
        else if (scope == "Duplicates")
        {
            var duplicateIds = report!.Duplicates.Select(static item => item.Id).ToHashSet();
            assets = assets.Where(asset => duplicateIds.Contains(asset.Id));
        }
        else if (scope == "Broken refs")
        {
            var known = manifest.Assets.Select(static asset => asset.Id).ToHashSet();
            assets = assets.Where(asset => asset.DirectDependencies.Any(id => !known.Contains(id)));
        }
        else if (scope == "Project only")
        {
            assets = assets.Where(static asset => asset.Packages.Count == 0);
        }

        if (!string.IsNullOrWhiteSpace(filter))
        {
            var query = filter.Trim();
            assets = assets.Where(asset => asset.ProjectRelativePath.Contains(query, StringComparison.OrdinalIgnoreCase)
                || asset.AssetType.Contains(query, StringComparison.OrdinalIgnoreCase)
                || asset.Id.ToString("D").Contains(query, StringComparison.OrdinalIgnoreCase)
                || asset.Packages.Any(package => package.Contains(query, StringComparison.OrdinalIgnoreCase)));
        }

        if (scope == "Largest")
        {
            assets = assets.OrderByDescending(static asset => asset.PackagedBytes)
                .ThenBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal).Take(50);
        }

        cachedRows = [.. assets.Select(static asset => new AssetRow(asset))];
        return cachedRows;
    }

    static string Bytes(long bytes) => bytes switch
    {
        < 1024L => $"{bytes:N0} B",
        < 1024L * 1024 => $"{bytes / 1024d:N1} KiB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576d:N1} MiB",
        _ => $"{bytes / 1073741824d:N1} GiB",
    };

    static string AssetName(BuildManifestAsset asset) => string.IsNullOrWhiteSpace(asset.ProjectRelativePath)
        ? "Unnamed asset"
        : asset.ProjectRelativePath;

    static string ShortType(string type) => string.IsNullOrEmpty(type) ? "Unknown" : type[(type.LastIndexOf('.') + 1)..];

    static string Reason(BuildManifestAsset asset) => asset.Packages.Count == 0 ? "Project only" : asset.Reason switch
    {
        BuildIncludeReason.ShippedRoot => "Root",
        BuildIncludeReason.DependencyOf => "Dependency",
        BuildIncludeReason.PackageContents => "Package rule",
        BuildIncludeReason.PlatformIncluded => "Platform rule",
        _ => "Untracked",
    };

    readonly record struct StoredSize(long Value, bool Packaged) : IComparable<StoredSize>
    {
        public int CompareTo(StoredSize other) => Value.CompareTo(other.Value);
        public override string ToString() => Packaged ? Bytes(Value) : "—";
    }

    sealed record AssetRow(BuildManifestAsset Asset);
}
