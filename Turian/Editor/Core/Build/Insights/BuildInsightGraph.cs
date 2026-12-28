namespace Turian.Editor.Core;

/// <summary>Provides bounded dependency queries over the project edges stored in a build manifest.</summary>
[PublicAPI]
public sealed class BuildInsightGraph
{
    readonly ImmutableDictionary<Guid, BuildManifestAsset> assets;
    readonly ImmutableDictionary<Guid, ImmutableArray<Guid>> dependencies;
    readonly ImmutableDictionary<Guid, ImmutableArray<Guid>> dependents;
    readonly ImmutableHashSet<Guid> roots;
    readonly ImmutableHashSet<Guid> unusedCandidates;
    readonly Dictionary<(Guid Id, bool Up, int Depth), ImmutableArray<Guid>> closures = [];

    /// <summary>Creates a graph from all manifest assets, including assets that are not assigned to packages.</summary>
    public BuildInsightGraph(BuildManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        assets = manifest.Assets.ToImmutableDictionary(static asset => asset.Id);
        dependencies = manifest.Assets.ToImmutableDictionary(static asset => asset.Id,
            static asset => asset.DirectDependencies.ToImmutableArray());
        dependents = manifest.Assets.ToImmutableDictionary(static asset => asset.Id,
            static asset => asset.DirectDependents.ToImmutableArray());
        roots = [.. manifest.Assets.Where(static asset => asset.Reason == BuildIncludeReason.ShippedRoot)
            .Select(static asset => asset.Id)];
        unusedCandidates = [.. manifest.Assets
            .Where(static asset => asset.Reason == BuildIncludeReason.Untracked && asset.Packages.Count > 0)
            .Select(static asset => asset.Id)];
    }

    /// <summary>Returns the asset with this identifier, or null when it is not in the manifest.</summary>
    public BuildManifestAsset? Find(Guid id) => assets.GetValueOrDefault(id);

    /// <summary>Finds an asset by identifier or project relative path, using ordinal path matching.</summary>
    public BuildManifestAsset? Find(string pathOrId)
    {
        if (Guid.TryParse(pathOrId, out var id))
        {
            return Find(id);
        }

        BuildManifestAsset[] matches = [.. assets.Values.Where(asset => string.Equals(
            asset.ProjectRelativePath.Replace('\\', '/'), pathOrId.Replace('\\', '/'), StringComparison.Ordinal))];
        if (matches.Length == 1)
        {
            return matches[0];
        }

        BuildManifestAsset[] source = [.. matches.Where(static asset => asset.Id == asset.SourceGuid)];
        return source.Length == 1 ? source[0] : null;
    }

    /// <summary>Returns deterministic up or down closure IDs, excluding the starting asset.</summary>
    public ImmutableArray<Guid> Closure(Guid id, bool up, int depth = int.MaxValue)
    {
        if (depth < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(depth));
        }

        if (!assets.ContainsKey(id))
        {
            return [];
        }

        if (closures.TryGetValue((id, up, depth), out var cached))
        {
            return cached;
        }

        var result = ImmutableArray.CreateBuilder<Guid>();
        var seen = new HashSet<Guid> { id };
        var frontier = new Queue<(Guid Id, int Distance)>();
        frontier.Enqueue((id, 0));
        while (frontier.TryDequeue(out var current))
        {
            if (current.Distance >= depth || !assets.ContainsKey(current.Id))
            {
                continue;
            }

            var neighbors = up ? dependents[current.Id] : dependencies[current.Id];
            foreach (var neighbor in neighbors.Order())
            {
                if (!assets.ContainsKey(neighbor) || !seen.Add(neighbor))
                {
                    continue;
                }

                result.Add(neighbor);
                frontier.Enqueue((neighbor, current.Distance + 1));
            }
        }

        cached = result.ToImmutable();
        closures[(id, up, depth)] = cached;
        return cached;
    }

    /// <summary>Returns root assets that reach this asset through project dependency edges.</summary>
    public ImmutableArray<BuildManifestAsset> RootsFor(Guid id)
    {
        var reachable = Closure(id, up: true).Prepend(id).ToHashSet();
        return [.. assets.Values
            .Where(asset => roots.Contains(asset.Id) && reachable.Contains(asset.Id))
            .OrderBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal)];
    }

    /// <summary>Returns project assets that are shipped but are unreachable from any shipped root.</summary>
    public ImmutableArray<BuildManifestAsset> Unused()
    {
        var reachable = roots.SelectMany(id => Closure(id, up: false).Prepend(id)).ToHashSet();
        return [.. assets.Values
            .Where(asset => unusedCandidates.Contains(asset.Id) && !reachable.Contains(asset.Id))
            .OrderBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal)];
    }
}
