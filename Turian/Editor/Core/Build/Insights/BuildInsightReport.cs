namespace Turian.Editor.Core;

/// <summary>Creates stable report data and read-only findings from a build manifest.</summary>
[PublicAPI]
public static class BuildInsightReport
{
    /// <summary>Builds the pinned version 1 report projection, excluding unshipped assets from shipping totals.</summary>
    public static BuildInsightReportData Create(BuildManifest manifest, string? manifestPath = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var shipped = manifest.Assets.Where(static asset => asset.Packages.Count > 0).ToArray();
        var findings = FindCatalogLeaks(manifest, manifestPath)
            .Concat(FindEdgeDivergence(manifest))
            .Concat(FindMissingReferences(manifest)).ToArray();
        return new BuildInsightReportData(
            1,
            new BuildInsightSummary(
                shipped.Sum(static asset => asset.RawBytes),
                shipped.Sum(static asset => asset.PackagedBytes),
                shipped.Length,
                manifest.Packages.Count,
                manifest.Packages.Sum(static package => package.TotalPackagedBytes),
                manifest.EngineVersion,
                manifest.ProfileId,
                manifest.SourceRevision),
            shipped.GroupBy(static asset => asset.AssetType, StringComparer.Ordinal)
                .OrderBy(static group => group.Key, StringComparer.Ordinal)
                .Select(static group => new BuildInsightCategory(group.Key, group.Count(),
                    group.Sum(static asset => asset.RawBytes), group.Sum(static asset => asset.PackagedBytes)))
                .ToArray(),
            manifest.Packages.OrderBy(static package => package.PackageId, StringComparer.Ordinal)
                .Select(package => new BuildInsightPackageRollup(package.PackageId, package.FileName,
                    package.AssetCount, package.TotalPackagedBytes,
                    shipped.Count(asset => asset.Packages.Contains(package.PackageId, StringComparer.Ordinal))))
                .ToArray(),
            shipped.OrderByDescending(static asset => asset.PackagedBytes)
                .ThenBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal)
                .Take(50)
                .Select(static asset => new BuildInsightOffender(asset.Id, asset.ProjectRelativePath,
                    asset.AssetType, asset.RawBytes, asset.PackagedBytes, asset.Reason.ToString(),
                    asset.Packages.Order(StringComparer.Ordinal).ToArray()))
                .ToArray(),
            Enum.GetValues<BuildIncludeReason>()
                .Select(reason => new BuildInsightReason(reason.ToString(),
                    shipped.Count(asset => asset.Reason == reason),
                    shipped.Where(asset => asset.Reason == reason).Sum(static asset => asset.PackagedBytes)))
                .ToArray(),
            shipped.Where(static asset => asset.Packages.Count > 1)
                .OrderBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal)
                .Select(static asset => new BuildInsightDuplicate(asset.Id, asset.ProjectRelativePath,
                    asset.PackagedBytes, asset.PackagedBytes * (asset.Packages.Count - 1),
                    asset.Packages.Order(StringComparer.Ordinal).ToArray()))
                .ToArray(),
            findings);
    }

    static IEnumerable<BuildInsightFinding> FindEdgeDivergence(BuildManifest manifest)
    {
        foreach (var asset in manifest.Assets.OrderBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal))
        {
            var project = asset.DirectDependencies.ToHashSet();
            var oap = asset.OapDependencies.ToHashSet();
            if (oap.IsSubsetOf(project))
            {
                continue;
            }

            yield return new BuildInsightFinding("BI1001", "warning", "dependency_edge_divergence",
                asset.Id, asset.ProjectRelativePath,
                project.Except(oap).Count(), oap.Except(project).Count());
        }
    }

    static IEnumerable<BuildInsightFinding> FindMissingReferences(BuildManifest manifest)
    {
        var ids = manifest.Assets.Select(static asset => asset.Id).ToHashSet();
        foreach (var source in manifest.Assets.OrderBy(static asset => asset.ProjectRelativePath, StringComparer.Ordinal))
        {
            foreach (var missing in source.DirectDependencies.Where(id => !ids.Contains(id)).Order())
            {
                yield return new BuildInsightFinding("BI1004", "warning", "missing_project_reference", missing,
                    source.ProjectRelativePath, null, null);
            }
        }
    }

    static IEnumerable<BuildInsightFinding> FindCatalogLeaks(BuildManifest manifest, string? manifestPath)
    {
        if (manifestPath is null)
        {
            yield break;
        }

        var root = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!);
        foreach (var package in manifest.Packages.OrderBy(static package => package.PackageId, StringComparer.Ordinal))
        {
            if (Path.IsPathRooted(package.FileName) || package.FileName.Split('/').Any(static part => part == ".."))
            {
                continue;
            }

            var archive = Path.GetFullPath(Path.Combine(root, package.FileName.Replace('/', Path.DirectorySeparatorChar)));
            if (!IsWithin(root, archive) || HasReparsePoint(root, archive))
            {
                continue;
            }

            var catalog = Path.Combine(Path.GetDirectoryName(archive)!, "assetCatalog.json");
            if (!IsWithin(root, catalog) || HasReparsePoint(root, catalog) || !File.Exists(catalog))
            {
                continue;
            }

            var leakedPath = false;
            var invalidCatalog = false;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(catalog));
                leakedPath = ContainsReadablePath(document.RootElement);
            }
            catch (JsonException)
            {
                invalidCatalog = true;
            }

            if (leakedPath)
            {
                yield return new BuildInsightFinding("BI1002", "error", "shipped_catalog_path_leak", null,
                    null, null, null);
            }

            if (invalidCatalog)
            {
                yield return new BuildInsightFinding("BI1003", "warning", "invalid_shipped_catalog", null,
                    null, null, null);
            }
        }
    }

    static bool ContainsReadablePath(JsonElement element, bool pathProperty = false)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString()!;
            var absolute = Path.IsPathRooted(value) || value.StartsWith("\\\\", StringComparison.Ordinal)
                           || value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':'
                           && (value[2] == '\\' || value[2] == '/');
            return absolute || pathProperty && (value.Contains('/') || value.Contains('\\')
                                                 || value.EndsWith(".meta", StringComparison.OrdinalIgnoreCase));
        }

        return element.ValueKind switch
        {
            JsonValueKind.Array => element.EnumerateArray().Any(value => ContainsReadablePath(value, pathProperty)),
            JsonValueKind.Object => element.EnumerateObject().Any(static property => ContainsReadablePath(
                property.Value, property.Name.Contains("path", StringComparison.OrdinalIgnoreCase)
                               || property.Name.Contains("file", StringComparison.OrdinalIgnoreCase))),
            _ => false
        };
    }

    static bool IsWithin(string root, string path) =>
        path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    static bool HasReparsePoint(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        var current = root;
        foreach (var part in relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            if (!File.Exists(current) && !Directory.Exists(current))
            {
                return false;
            }

            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>Stable top-level shape for the headless build report JSON contract.</summary>
/// <param name="SchemaVersion">Pinned JSON schema version.</param>
/// <param name="Summary">Build metadata and shipping totals.</param>
/// <param name="Categories">Totals grouped by asset type.</param>
/// <param name="PackageRollups">Manifest size and membership totals grouped by package.</param>
/// <param name="TopOffenders">Up to fifty largest shipped assets.</param>
/// <param name="IncludeReasons">Shipped asset counts and packaged bytes by include reason.</param>
/// <param name="Duplicates">Assets included by more than one package.</param>
/// <param name="Findings">Stable non-gating report findings.</param>
[PublicAPI]
public sealed record BuildInsightReportData(int SchemaVersion, BuildInsightSummary Summary,
    IReadOnlyList<BuildInsightCategory> Categories, IReadOnlyList<BuildInsightPackageRollup> PackageRollups,
    IReadOnlyList<BuildInsightOffender> TopOffenders,
    IReadOnlyList<BuildInsightReason> IncludeReasons, IReadOnlyList<BuildInsightDuplicate> Duplicates,
    IReadOnlyList<BuildInsightFinding> Findings);

/// <summary>Build and shipping totals for report schema version 1.</summary>
/// <param name="RawBytes">Sum of source asset bytes for shipped assets.</param>
/// <param name="AssetPackagedBytes">Sum of packaged asset bytes for shipped assets.</param>
/// <param name="AssetCount">Number of shipped assets.</param>
/// <param name="PackageCount">Number of output packages.</param>
/// <param name="PackageFileBytes">Sum of on-disk package sizes.</param>
/// <param name="EngineVersion">Engine version stored in the manifest.</param>
/// <param name="ProfileId">Build profile identifier.</param>
/// <param name="SourceRevision">Source revision when known.</param>
[PublicAPI]
public sealed record BuildInsightSummary(long RawBytes, long AssetPackagedBytes, int AssetCount, int PackageCount,
    long PackageFileBytes, string EngineVersion, string ProfileId, string? SourceRevision);

/// <summary>Raw and packaged asset bytes grouped by manifest asset type.</summary>
/// <param name="AssetType">Manifest asset type label.</param>
/// <param name="AssetCount">Number of assets of this type.</param>
/// <param name="RawBytes">Sum of source bytes.</param>
/// <param name="PackagedBytes">Sum of packaged asset bytes.</param>
[PublicAPI]
public sealed record BuildInsightCategory(string AssetType, int AssetCount, long RawBytes, long PackagedBytes);

/// <summary>Manifest and package entry rollup for one output package.</summary>
/// <param name="PackageId">Stable package identifier.</param>
/// <param name="FileName">Path relative to the manifest.</param>
/// <param name="ManifestAssetCount">Index asset count reported by the package record.</param>
/// <param name="PackageFileBytes">On-disk package file size.</param>
/// <param name="MatchedAssetCount">Number of manifest assets associated with the package.</param>
[PublicAPI]
public sealed record BuildInsightPackageRollup(string PackageId, string FileName, int ManifestAssetCount,
    long PackageFileBytes, int MatchedAssetCount);

/// <summary>One of the largest shipped assets with its attribution and package membership.</summary>
/// <param name="Id">Asset identifier.</param>
/// <param name="ProjectRelativePath">Asset path relative to the project.</param>
/// <param name="AssetType">Manifest asset type.</param>
/// <param name="RawBytes">Source asset size.</param>
/// <param name="PackagedBytes">Packaged asset size.</param>
/// <param name="IncludeReason">Reason recorded by the manifest.</param>
/// <param name="Packages">Package identifiers containing the asset.</param>
[PublicAPI]
public sealed record BuildInsightOffender(Guid Id, string ProjectRelativePath, string AssetType, long RawBytes,
    long PackagedBytes, string IncludeReason, IReadOnlyList<string> Packages);

/// <summary>Count and packaged byte share for one manifest include reason.</summary>
/// <param name="Reason">Include reason name.</param>
/// <param name="AssetCount">Number of shipped assets with the reason.</param>
/// <param name="PackagedBytes">Sum of packaged asset bytes for the reason.</param>
[PublicAPI]
public sealed record BuildInsightReason(string Reason, int AssetCount, long PackagedBytes);

/// <summary>An asset duplicated across more than one package.</summary>
/// <param name="Id">Asset identifier.</param>
/// <param name="ProjectRelativePath">Asset path relative to the project.</param>
/// <param name="PackagedBytes">Packaged asset size.</param>
/// <param name="EstimatedDuplicateBytes">Approximate duplicated asset bytes, before shared compression and alignment effects.</param>
/// <param name="Packages">Package identifiers containing the asset.</param>
[PublicAPI]
public sealed record BuildInsightDuplicate(Guid Id, string ProjectRelativePath, long PackagedBytes,
    long EstimatedDuplicateBytes, IReadOnlyList<string> Packages);

/// <summary>A stable read-only lint finding; details never include leaked catalog contents or host paths.</summary>
/// <param name="RuleId">Stable rule identifier.</param>
/// <param name="Severity">Non-gating severity label.</param>
/// <param name="Code">Stable finding code.</param>
/// <param name="AssetId">Relevant asset identifier, when known.</param>
/// <param name="ProjectRelativePath">Relevant project path, when known.</param>
/// <param name="ProjectOnlyEdges">Project edges absent from the package index.</param>
/// <param name="OapOnlyEdges">Package index edges absent from project references.</param>
[PublicAPI]
public sealed record BuildInsightFinding(string RuleId, string Severity, string Code, Guid? AssetId,
    string? ProjectRelativePath, int? ProjectOnlyEdges, int? OapOnlyEdges);
