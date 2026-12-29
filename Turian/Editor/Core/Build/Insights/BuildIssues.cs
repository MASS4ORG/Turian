namespace Turian.Editor.Core;

/// <summary>What a build issue is about.</summary>
public enum BuildIssueKind
{
    /// <summary>Assets that ship although nothing uses them.</summary>
    Unreferenced,

    /// <summary>One asset stored in several packages.</summary>
    SharedDependency,

    /// <summary>Different assets with the same content.</summary>
    DuplicateContent,

    /// <summary>Assets referring to something that is gone.</summary>
    MissingReference,

    /// <summary>A size budget that was passed.</summary>
    OverBudget,
}

/// <summary>How much a build issue matters.</summary>
public enum BuildIssueSeverity
{
    /// <summary>Worth knowing.</summary>
    Info,

    /// <summary>Worth fixing.</summary>
    Warning,

    /// <summary>Broken, or rejects the build.</summary>
    Error,
}

/// <summary>One asset, package or limit behind a build issue.</summary>
/// <param name="AssetId">The asset, or <see cref="Guid.Empty"/> when the item is not one.</param>
/// <param name="Text">What to show.</param>
/// <param name="Bytes">The stored size at stake.</param>
[PublicAPI]
public sealed record BuildIssueItem(Guid AssetId, string Text, long Bytes);

/// <summary>Something a game developer can act on in a build.</summary>
/// <param name="Kind">What it is about.</param>
/// <param name="Severity">How much it matters.</param>
/// <param name="Title">The finding in one line.</param>
/// <param name="Explanation">What it means and what to do.</param>
/// <param name="SavableBytes">How much smaller the build gets when fixed.</param>
/// <param name="Items">The assets concerned.</param>
[PublicAPI]
public sealed record BuildIssue(BuildIssueKind Kind, BuildIssueSeverity Severity, string Title, string Explanation,
    long SavableBytes, IReadOnlyList<BuildIssueItem> Items);

/// <summary>Turns a build manifest into the short list of things worth fixing.</summary>
[PublicAPI]
public static class BuildIssues
{
    /// <summary>At most one issue per kind: errors first, then by the size fixing them saves.</summary>
    /// <param name="manifest">The build.</param>
    /// <param name="delivery">The delivery policy whose budgets apply, if any.</param>
    /// <param name="manifestPath">The manifest file, to measure the packages beside it.</param>
    public static IReadOnlyList<BuildIssue> Find(BuildManifest manifest, BuildDelivery? delivery,
        string? manifestPath)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var shipped = manifest.Assets.Where(static a => a.Packages.Count > 0)
            .OrderBy(static a => a.ProjectRelativePath, StringComparer.Ordinal).ToArray();
        var unused = shipped.Where(static a => a.Reason == BuildIncludeReason.Untracked)
            .Concat(RawParts(shipped)).ToHashSet();
        BuildIssue?[] issues =
        [
            Unreferenced([.. shipped.Where(unused.Contains)]),
            Shared(manifest, shipped),
            Duplicated([.. shipped.Where(a => !unused.Contains(a))]),
            Missing(manifest),
            OverBudget(manifest, delivery, manifestPath),
        ];

        return [.. issues.OfType<BuildIssue>()
            .OrderByDescending(static i => i.Severity == BuildIssueSeverity.Error)
            .ThenByDescending(static i => i.SavableBytes)];
    }

    // Files a folder or label rule adds although a model already contains them, such as its geometry buffer.
    static IEnumerable<BuildManifestAsset> RawParts(BuildManifestAsset[] shipped)
    {
        var parts = shipped.Where(static a => a.SourceGuid != Guid.Empty && a.SourceGuid != a.Id
                && a.ContentDigest.Length > 0).Select(static a => (a.ContentDigest, a.RawBytes)).ToHashSet();
        return shipped.Where(a => a.Reason == BuildIncludeReason.PackageContents && a.DirectDependents.Count == 0
            && (a.SourceGuid == Guid.Empty || a.SourceGuid == a.Id) && parts.Contains((a.ContentDigest, a.RawBytes)));
    }

    static BuildIssue? Unreferenced(BuildManifestAsset[] unused)
    {
        var items = unused
            .GroupBy(static a => a.SourceGuid == Guid.Empty ? a.Id : a.SourceGuid)
            .Select(static file =>
            {
                var source = file.FirstOrDefault(a => a.Id == file.Key) ?? file.First();
                return new BuildIssueItem(source.Id, Name(source), file.Sum(Stored));
            })
            .OrderByDescending(static item => item.Bytes).ToArray();
        return items.Length == 0
            ? null
            : new BuildIssue(BuildIssueKind.Unreferenced, BuildIssueSeverity.Warning,
                Count(items.Length, "asset ships but nothing uses it", "assets ship but nothing uses them"),
                "No scene, prefab, setting or script refers to them. Leave them out, or keep them if your game loads "
                + "them by name or label.",
                items.Sum(static item => item.Bytes), items);
    }

    static BuildIssue? Shared(BuildManifest manifest, BuildManifestAsset[] shipped)
    {
        // Patches and mods repeat assets on purpose.
        var overlays = manifest.Packages
            .Where(static p => p.Role is BuildPackageRole.Patch or BuildPackageRole.Mod)
            .Select(static p => p.PackageId).ToHashSet(StringComparer.Ordinal);
        var items = shipped.Where(a => a.Packages.Count > 1 && !a.Packages.Any(overlays.Contains))
            .Select(static a => new BuildIssueItem(a.Id,
                $"{Name(a)} " +
                    $"(in {string.Join(", ", a.Packages.Order(StringComparer.Ordinal).Select(static p => p + ".oap"))})",
                a.PackageMetrics is { Count: > 0 } sizes
                    ? sizes.Values.Sum() - sizes.Values.Max()
                    : Stored(a) * (a.Packages.Count - 1)))
            .OrderByDescending(static item => item.Bytes).ToArray();
        return items.Length == 0
            ? null
            : new BuildIssue(BuildIssueKind.SharedDependency, BuildIssueSeverity.Warning,
                Count(items.Length, "asset is stored in more than one package",
                    "assets are stored in more than one package"),
                "Assign them to one package to store them once.", items.Sum(static item => item.Bytes), items);
    }

    static BuildIssue? Duplicated(BuildManifestAsset[] shipped)
    {
        var groups = shipped.Where(static a => a.ContentDigest.Length > 0)
            .GroupBy(static a => (a.ContentDigest, a.RawBytes))
            .Select(static g => g.DistinctBy(static a => a.SourceGuid == Guid.Empty ? a.Id : a.SourceGuid).ToArray())
            .Where(static g => g.Length > 1).ToArray();
        var items = groups.SelectMany(static g => g.Select((a, i) => new BuildIssueItem(a.Id,
            $"{Name(a)} (same content as {Name(g[i == 0 ? 1 : 0])})", Stored(a)))).ToArray();
        return items.Length == 0
            ? null
            : new BuildIssue(BuildIssueKind.DuplicateContent, BuildIssueSeverity.Info,
                Count(items.Length, "asset has an identical copy", "assets have identical copies"),
                "They are separate files with the same content. Keep one and point every use to it.",
                groups.Sum(static g => g.Skip(1).Sum(Stored)), items);
    }

    static BuildIssue? Missing(BuildManifest manifest)
    {
        var ids = manifest.Assets.Select(static a => a.Id).ToHashSet();
        var items = manifest.Assets
            .Select(a => (Asset: a, Count: a.DirectDependencies.Count(id => !ids.Contains(id))))
            .Where(static x => x.Count > 0)
            .OrderBy(static x => x.Asset.ProjectRelativePath, StringComparer.Ordinal)
            .Select(static x => new BuildIssueItem(x.Asset.Id,
                $"{Name(x.Asset)} refers to " +
                    $"{Count(x.Count, "thing that no longer exists", "things that no longer exist")}",
                Stored(x.Asset)))
            .ToArray();
        return items.Length == 0
            ? null
            : new BuildIssue(BuildIssueKind.MissingReference, BuildIssueSeverity.Error,
                Count(items.Length, "asset has a broken reference", "assets have broken references"),
                "Something they use was deleted or moved outside the project. Open them and pick a replacement.",
                0, items);
    }

    static BuildIssue? OverBudget(BuildManifest manifest, BuildDelivery? delivery, string? manifestPath)
    {
        if (delivery is null)
        {
            return null;
        }

        var items = BuildDeliveryValidator.Validate(manifest, delivery, manifestPath).BudgetUsage
            .Where(static u => u.ActualBytes > u.LimitBytes)
            .Select(static u => new BuildIssueItem(u.AssetId ?? Guid.Empty,
                $"{(u.Subject is { Length: > 0 } subject ? subject : "The whole build")}: {Size(u.ActualBytes)}, "
                + $"limit {Size(u.LimitBytes)}",
                u.ActualBytes - u.LimitBytes))
            .OrderByDescending(static item => item.Bytes).ToArray();
        return items.Length == 0
            ? null
            : new BuildIssue(BuildIssueKind.OverBudget,
                delivery.Gate == BuildValidationGate.Fail ? BuildIssueSeverity.Error : BuildIssueSeverity.Warning,
                Count(items.Length, "size budget is exceeded", "size budgets are exceeded"),
                "Make these smaller, leave something out, or raise the limit.", 0, items);
    }

    static long Stored(BuildManifestAsset asset) =>
        asset.PackageMetrics is { Count: > 0 } sizes ? sizes.Values.Sum()
        : asset.PackagedBytes > 0 ? asset.PackagedBytes : asset.RawBytes;

    static string Name(BuildManifestAsset asset) => asset.ProjectRelativePath.Length > 0
        ? asset.ProjectRelativePath
        : $"{asset.AssetType} {asset.Id.ToString("N")[..8]}";

    static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    static string Size(long bytes) => bytes switch
    {
        >= 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024d):0.#} MiB"),
        >= 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:0.#} KiB"),
        _ => $"{bytes} B",
    };
}
