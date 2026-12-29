using Turian.Editor.Core;

namespace Turian.BuildInsights.Studio;

/// <summary>One shipped source file, with the parts imported from it folded in.</summary>
sealed record AssetRow(Guid Key, string Name, string Folder, string Type, IReadOnlyList<string> Packages,
    long Stored, long Raw, int Parts);

/// <summary>A build manifest seen as source files: what ships, what uses what and why.</summary>
sealed class BuildReport
{
    readonly Dictionary<Guid, Guid> keys;
    readonly Dictionary<Guid, BuildManifestAsset[]> files;
    readonly Dictionary<Guid, AssetRow> rows;
    readonly Dictionary<Guid, Guid[]> uses = [];
    readonly Dictionary<Guid, List<Guid>> usedBy = [];

    public BuildReport(BuildManifest manifest)
    {
        keys = manifest.Assets.ToDictionary(static a => a.Id, static a => a.SourceGuid == Guid.Empty ? a.Id : a.SourceGuid);
        files = manifest.Assets.GroupBy(a => keys[a.Id]).ToDictionary(static g => g.Key, static g => g.ToArray());
        foreach (var (key, assets) in files)
        {
            uses[key] = [.. assets.SelectMany(static a => a.DirectDependencies).Where(keys.ContainsKey)
                .Select(id => keys[id]).Where(other => other != key).Distinct()];
            foreach (var other in uses[key])
            {
                if (!usedBy.TryGetValue(other, out var users))
                {
                    usedBy[other] = users = [];
                }

                users.Add(key);
            }
        }

        rows = files.Keys.Select(Row).OfType<AssetRow>().ToDictionary(static r => r.Key);
        Rows = [.. rows.Values.OrderByDescending(static r => r.Stored).ThenBy(static r => r.Name, StringComparer.Ordinal)];
        TotalStored = Rows.Sum(static r => r.Stored);
    }

    /// <summary>The shipped files, largest first.</summary>
    public IReadOnlyList<AssetRow> Rows { get; }

    public long TotalStored { get; }

    public AssetRow? Find(Guid key) => rows.GetValueOrDefault(key);

    /// <summary>The source file an asset came from.</summary>
    public Guid KeyOf(Guid id) => keys.GetValueOrDefault(id, id);

    public string NameOf(Guid key) => rows.GetValueOrDefault(key)?.Name ?? FileName(key, Primary(key));

    public string PathOf(Guid key) => Primary(key)?.ProjectRelativePath ?? string.Empty;

    public IReadOnlyList<Guid> Uses(Guid key) => uses.GetValueOrDefault(key) ?? [];

    public IReadOnlyList<Guid> UsedBy(Guid key) => usedBy.GetValueOrDefault(key) ?? [];

    /// <summary>How many references of the file point at nothing.</summary>
    public int Broken(Guid key) => files.GetValueOrDefault(key)?.SelectMany(static a => a.DirectDependencies)
        .Distinct().Count(id => !keys.ContainsKey(id)) ?? 0;

    /// <summary>The strongest reason any part of the file ships.</summary>
    public BuildIncludeReason ReasonOf(Guid key) => Strongest(key)?.Reason ?? BuildIncludeReason.Untracked;

    /// <summary>The files leading from a starting point of the build to this one, which is last.</summary>
    public IReadOnlyList<Guid> Why(Guid key)
    {
        List<Guid> chain = [];
        foreach (var next in Strongest(key)?.WitnessPath.Select(KeyOf) ?? [])
        {
            if (chain.Count == 0 || chain[^1] != next)
            {
                chain.Add(next);
            }
        }

        if (chain.Count == 0 || chain[^1] != key)
        {
            chain.Add(key);
        }

        return chain;
    }

    AssetRow? Row(Guid key)
    {
        var shipped = files[key].Where(static a => a.Packages.Count > 0).ToArray();
        if (shipped.Length == 0)
        {
            return null;
        }

        var primary = Primary(key)!;
        var path = primary.ProjectRelativePath.Replace('\\', '/');
        var slash = path.LastIndexOf('/');
        return new AssetRow(key, FileName(key, primary), slash < 0 ? string.Empty : path[..slash],
            BuildAssetInventory.TypeName(primary.AssetType),
            [.. shipped.SelectMany(static a => a.Packages).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            shipped.Sum(static a => a.PackageMetrics is { Count: > 0 } sizes ? sizes.Values.Sum() : a.PackagedBytes),
            shipped.Sum(static a => a.RawBytes), shipped.Length - 1);
    }

    static string FileName(Guid key, BuildManifestAsset? asset)
    {
        var name = Path.GetFileName(asset?.ProjectRelativePath.Replace('\\', '/') ?? string.Empty);
        return name.Length > 0 ? name : $"{BuildAssetInventory.TypeName(asset?.AssetType ?? string.Empty)} {key.ToString("N")[..8]}";
    }

    BuildManifestAsset? Primary(Guid key) => files.GetValueOrDefault(key) is { } assets
        ? Array.Find(assets, a => a.Id == key) ?? assets[0]
        : null;

    BuildManifestAsset? Strongest(Guid key) => files.GetValueOrDefault(key)?
        .OrderBy(static a => a.Reason).ThenBy(a => a.Id == key ? 0 : 1)
        .ThenBy(static a => a.WitnessPath.Count).FirstOrDefault();
}
