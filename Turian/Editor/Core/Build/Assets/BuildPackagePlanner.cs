namespace Turian.Editor.Core;

/// <summary>A planned package and its mounted prerequisites.</summary>
[PublicAPI]
public sealed record BuildPlannedPackage(string PackageId, BuildPackageRole Role, IReadOnlyList<Guid> AssetIds,
    IReadOnlyList<string> Requires);

/// <summary>Advises that duplicated assets may warrant a shared package, using stored bytes when available and raw bytes otherwise.</summary>
[PublicAPI]
public sealed record BuildDuplicateRecommendation(IReadOnlyList<Guid> AssetIds, IReadOnlyList<string> PackageIds,
    long DuplicatedBytes);

/// <summary>The deterministic, read-only result of applying a delivery policy.</summary>
[PublicAPI]
public sealed class BuildDeliveryPlan
{
    /// <summary>Packages in dependency order.</summary>
    public required IReadOnlyList<BuildPlannedPackage> Packages { get; init; }
    /// <summary>Observed package assets omitted by the policy.</summary>
    public required IReadOnlyList<Guid> ExcludedAssetIds { get; init; }
    /// <summary>Reasons each package contains each asset, keyed by package ID and asset ID.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<Guid, string>> Attribution { get; init; }
    /// <summary>Advisory duplicate groups that meet the configured threshold.</summary>
    public required IReadOnlyList<BuildDuplicateRecommendation> DuplicateRecommendations { get; init; }
}

/// <summary>Calculates package membership from observed assets and an authored delivery policy.</summary>
public static class BuildPackagePlanner
{
    /// <summary>Plans package closures without changing the manifest or delivery policy.</summary>
    /// <param name="manifest">The observed project assets and candidate package entries.</param>
    /// <param name="delivery">The authored delivery policy.</param>
    /// <param name="defaultPackageId">The ID for an implicit base package.</param>
    /// <param name="platform">The target platform, when filtering platform-specific packages.</param>
    /// <returns>The package plan and advisory duplicates.</returns>
    /// <exception cref="InvalidOperationException">The policy or a required closure is invalid.</exception>
    public static BuildDeliveryPlan Plan(BuildManifest manifest, BuildDelivery delivery, string defaultPackageId,
        string? platform = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(delivery);
        ValidateLists(manifest, delivery);
        var candidates = manifest.Assets.Where(static a => a.Packages.Count > 0).ToDictionary(static a => a.Id);
        List<BuildPackageDefinition> definitions = delivery.Packages.Count == 0
            ? [new BuildPackageDefinition { Id = IsValidPackageId(defaultPackageId) ? defaultPackageId : "base", Role = BuildPackageRole.Base }]
            : [.. delivery.Packages.Where(p => p.Platforms.Count == 0 || platform is null ||
                p.Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase))];
        var basePackage = definitions.Where(static p => p.Role == BuildPackageRole.Base)
            .OrderBy(static p => p.Id, StringComparer.Ordinal).FirstOrDefault()
            ?? throw new InvalidOperationException("Delivery requires a base package for startup and settings assets.");
        var ordered = OrderPackages(definitions, basePackage);
        var excluded = delivery.Exclude.ToHashSet();
        var membership = new Dictionary<string, Dictionary<Guid, string>>(StringComparer.Ordinal);

        foreach (var package in ordered)
        {
            var assets = new Dictionary<Guid, string>();
            membership.Add(package.Id, assets);
            var available = PrerequisiteAssets(package, basePackage, definitions, membership);
            var roots = package.Roots.Select(id => (Id: id, Reason: "explicit root"))
                .Concat(candidates.Values.Where(a => package.Folders.Any(f => InFolder(a.ProjectRelativePath, f)))
                    .Select(static a => (a.Id, Reason: "folder")))
                .Concat(candidates.Values.Where(a => package.Labels.Intersect(a.Labels, StringComparer.Ordinal).Any())
                    .Select(static a => (a.Id, Reason: "label")));
            if (package == basePackage)
            {
                roots = roots.Concat(delivery.AlwaysInclude.Select(static id => (id, Reason: "always include")))
                    .Concat(candidates.Values.Where(static a => a.Reason == BuildIncludeReason.ShippedRoot)
                        .Select(static a => (a.Id, Reason: "startup or settings root")));
            }

            foreach (var root in roots.OrderBy(static r => r.Id).ThenBy(static r => r.Reason, StringComparer.Ordinal))
            {
                Visit(root.Id, root.Reason, package, candidates, excluded, available, assets,
                    !delivery.LegacyShipUntracked);
            }
        }

        if (delivery.LegacyShipUntracked)
        {
            var assigned = membership.Values.SelectMany(static p => p.Keys).ToHashSet();
            foreach (var asset in candidates.Values.OrderBy(static a => a.Id))
            {
                if (!assigned.Contains(asset.Id) && !membership[basePackage.Id].ContainsKey(asset.Id) && !excluded.Contains(asset.Id))
                {
                    Visit(asset.Id, "legacy untracked", basePackage, candidates, excluded, [],
                        membership[basePackage.Id], false);
                }
            }
        }

        var result = ordered.Select(p => new BuildPlannedPackage(p.Id, p.Role,
            membership[p.Id].Keys.Order().ToArray(), Requirements(p, basePackage).ToArray())).ToArray();
        var included = result.SelectMany(static p => p.AssetIds).ToHashSet();
        return new BuildDeliveryPlan
        {
            Packages = result,
            ExcludedAssetIds = candidates.Keys.Where(id => !included.Contains(id)).Order().ToArray(),
            Attribution = membership.ToDictionary(static p => p.Key,
                static p => (IReadOnlyDictionary<Guid, string>)p.Value.OrderBy(static x => x.Key)
                    .ToDictionary(static x => x.Key, static x => x.Value), StringComparer.Ordinal),
            DuplicateRecommendations = Recommend(result, candidates, delivery.SharedPackageThresholdBytes),
        };
    }

    static void Visit(Guid id, string reason, BuildPackageDefinition package,
        Dictionary<Guid, BuildManifestAsset> candidates, HashSet<Guid> excluded, HashSet<Guid> available,
        Dictionary<Guid, string> assets, bool strict)
    {
        var pending = new Stack<(Guid Id, string Reason)>();
        pending.Push((id, reason));
        while (pending.TryPop(out var current))
        {
            if (excluded.Contains(current.Id))
            {
                throw new InvalidOperationException($"Asset {current.Id} is excluded but required by package '{package.Id}' ({current.Reason}).");
            }
            if (!candidates.TryGetValue(current.Id, out var asset))
            {
                if (strict || current.Reason != "dependency")
                {
                    throw new InvalidOperationException($"Asset {current.Id} required by package '{package.Id}' ({current.Reason}) has no candidate package entry.");
                }
                continue;
            }
            if (available.Contains(current.Id) && !package.Overrides.Contains(current.Id))
            {
                continue;
            }

            if (!assets.TryAdd(current.Id, current.Reason))
            {
                continue;
            }

            foreach (var dependency in asset.DirectDependencies.Concat(asset.OapDependencies).Distinct().OrderDescending())
            {
                pending.Push((dependency, "dependency"));
            }
        }
    }

    static void ValidateLists(BuildManifest manifest, BuildDelivery delivery)
    {
        if (manifest.Assets is null || delivery.Packages is null || delivery.Exclude is null || delivery.AlwaysInclude is null ||
            delivery.Packages.Any(static p => p is null || p.Roots is null || p.Folders is null || p.Labels is null ||
                p.Platforms is null || p.Requires is null || p.Overrides is null ||
                p.Folders.Any(static s => s is null) || p.Labels.Any(static s => s is null) ||
                p.Platforms.Any(static s => s is null) || p.Requires.Any(static s => s is null)) ||
            manifest.Assets.Any(static a => a is null || a.Packages is null || a.DirectDependencies is null ||
                a.OapDependencies is null || a.Labels is null || a.ProjectRelativePath is null))
        {
            throw new InvalidOperationException("Delivery or manifest contains a missing package, asset, or list.");
        }
    }

    static List<BuildPackageDefinition> OrderPackages(List<BuildPackageDefinition> definitions,
        BuildPackageDefinition basePackage)
    {
        var byId = new Dictionary<string, BuildPackageDefinition>(StringComparer.Ordinal);
        var portableIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var package in definitions)
        {
            if (!IsValidPackageId(package.Id) || !Enum.IsDefined(package.Role) ||
                !portableIds.Add(package.Id) || !byId.TryAdd(package.Id, package))
            {
                throw new InvalidOperationException($"Invalid or duplicate package ID '{package.Id}'. Use letters, digits, '.', '_' or '-'.");
            }
            foreach (var folder in package.Folders)
            {
                if (string.IsNullOrWhiteSpace(folder) || Path.IsPathRooted(folder) || folder.Contains('\\') ||
                    folder.Contains(':') ||
                    folder.Split('/').Any(static part => part is ".." or "." or ""))
                {
                    throw new InvalidOperationException($"Package '{package.Id}' has unsafe folder '{folder}'.");
                }
            }
        }
        var result = new List<BuildPackageDefinition>();
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(BuildPackageDefinition package)
        {
            if (state.TryGetValue(package.Id, out var value))
            {
                if (value == 1)
                {
                    throw new InvalidOperationException($"Package requirement cycle includes '{package.Id}'.");
                }
                return;
            }
            state.Add(package.Id, 1);
            foreach (var required in Requirements(package, basePackage))
            {
                if (!byId.TryGetValue(required, out var dependency))
                {
                    throw new InvalidOperationException($"Package '{package.Id}' requires missing package '{required}'.");
                }
                Add(dependency);
            }
            state[package.Id] = 2;
            result.Add(package);
        }
        foreach (var package in definitions.OrderBy(static p => p.Id, StringComparer.Ordinal))
        {
            Add(package);
        }
        return result;
    }

    /// <summary>Checks whether an ID can be used as an OAP filename on supported platforms.</summary>
    public static bool IsValidPackageId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || id.EndsWith('.') ||
            !id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            return false;
        }

        var stem = id.Split('.')[0];
        return !new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
            .Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    static bool InFolder(string path, string folder) => path.Replace('\\', '/')
        .StartsWith(folder + "/", StringComparison.Ordinal);

    static IEnumerable<string> Requirements(BuildPackageDefinition package, BuildPackageDefinition basePackage) =>
        (package.Role == BuildPackageRole.Expansion ? package.Requires.Append(basePackage.Id) : package.Requires)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);

    static HashSet<Guid> PrerequisiteAssets(BuildPackageDefinition package, BuildPackageDefinition basePackage,
        List<BuildPackageDefinition> definitions,
        Dictionary<string, Dictionary<Guid, string>> membership)
    {
        var byId = definitions.ToDictionary(static p => p.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var assets = new HashSet<Guid>();
        void Add(string id)
        {
            if (!seen.Add(id))
            {
                return;
            }

            assets.UnionWith(membership[id].Keys);
            foreach (var required in Requirements(byId[id], basePackage))
            {
                Add(required);
            }
        }
        foreach (var required in Requirements(package, basePackage))
        {
            Add(required);
        }

        return assets;
    }

    static IReadOnlyList<BuildDuplicateRecommendation> Recommend(IReadOnlyList<BuildPlannedPackage> packages,
        Dictionary<Guid, BuildManifestAsset> candidates, long threshold)
    {
        var duplicates = packages.SelectMany(p => p.AssetIds.Select(id => (Id: id, p.PackageId)))
            .GroupBy(static x => x.Id).Where(static g => g.Count() > 1)
            .Select(g => new { Id = g.Key, Packages = g.Select(static x => x.PackageId).Order(StringComparer.Ordinal).ToArray() })
            .GroupBy(static x => string.Join("\n", x.Packages), StringComparer.Ordinal);
        return duplicates.Select(g => new BuildDuplicateRecommendation(g.Select(static x => x.Id).Order().ToArray(),
                g.First().Packages, g.Sum(x => EstimatedBytes(candidates[x.Id]) * (x.Packages.Length - 1))))
            .Where(r => r.DuplicatedBytes >= threshold).OrderBy(static r => string.Join("\n", r.PackageIds), StringComparer.Ordinal)
            .ToArray();
    }

    static long EstimatedBytes(BuildManifestAsset asset) =>
        asset.PackagedBytes > 0 ? asset.PackagedBytes : asset.RawBytes;
}
