namespace Turian.Editor.Core;

/// <summary>Validates a manifest against the delivery policy selected for a build.</summary>
[PublicAPI]
public static class BuildDeliveryValidator
{
    /// <summary>Evaluates enabled delivery rules without changing the manifest or packages.</summary>
    public static BuildDeliveryValidationResult Validate(BuildManifest manifest, BuildDelivery delivery,
        string? manifestPath = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(delivery);
        var findings = BuildInsightReport.Create(manifest, manifestPath).Findings
            .Where(static finding => finding.RuleId != "BI1004").ToList();
        var known = manifest.Assets.ToDictionary(static asset => asset.Id);
        var shipped = manifest.Assets.Where(static asset => asset.Packages.Count > 0).ToArray();
        var enabled = delivery.Rules.Count == 0
            ? null
            : delivery.Rules.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsEnabled(string ruleId) => enabled is null || enabled.Contains(ruleId);
        var usage = new List<BuildDeliveryBudgetUsage>();
        void Add(string id, string severity, string code, Guid? asset = null, string? path = null)
        {
            if (IsEnabled(id))
            {
                findings.Add(new BuildInsightFinding(id, severity, code, asset, path, null, null));
            }
        }

        void CheckBudget(string id, string code, long bytes, long limit, Guid? asset = null, string? label = null)
        {
            if (limit < 0)
            {
                throw new InvalidOperationException("Delivery byte budgets must be nonnegative.");
            }

            if (bytes > limit && IsEnabled(id))
            {
                usage.Add(new BuildDeliveryBudgetUsage(id, asset, label, bytes, limit));
                Add(id, BudgetSeverity(delivery), code, asset, label);
            }
            else if (limit > 0 && delivery.Budgets.WarningThreshold is > 0 and <= 1 and { } threshold &&
                     bytes >= limit * threshold && IsEnabled(id))
            {
                usage.Add(new BuildDeliveryBudgetUsage(id, asset, label, bytes, limit));
                Add(id, "warning", "budget_near_limit", asset, label);
            }
        }

        foreach (var asset in shipped
                     .OrderBy(static item => item.ProjectRelativePath, StringComparer.Ordinal))
        {
            if (asset.Reason == BuildIncludeReason.Untracked)
            {
                Add("BI1005", "warning", "untracked_asset", asset.Id, asset.ProjectRelativePath);
            }

            foreach (var dependency in asset.DirectDependencies.Concat(asset.OapDependencies).Distinct().Order())
            {
                if (!known.ContainsKey(dependency))
                {
                    Add("BI1004", "error", "missing_project_reference", dependency, asset.ProjectRelativePath);
                }
            }

            if (delivery.Budgets.PerAssetBytes is { } assetLimit)
            {
                CheckBudget("BI1010", "asset_budget_exceeded", asset.PackageMetrics is { Count: > 0 } metrics
                    ? metrics.Values.Max() : asset.PackagedBytes, assetLimit, asset.Id, asset.ProjectRelativePath);
            }
        }

        foreach (var category in shipped
                     .GroupBy(static item => item.AssetType, StringComparer.Ordinal).OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            if (delivery.Budgets.Categories.TryGetValue(category.Key, out var limit))
            {
                var bytes = category.Sum(static item => item.PackageMetrics is { Count: > 0 } metrics
                    ? metrics.Values.Sum() : item.PackagedBytes);
                CheckBudget("BI1011", "category_budget_exceeded", bytes, limit, label: category.Key);
            }
        }

        var totalLimit = delivery.Budgets.TotalBytes;
        if (totalLimit is { } maxTotal)
        {
            var totalBytes = manifest.Packages.Sum(package => PackageBytes(package, manifestPath));
            CheckBudget("BI1012", "total_budget_exceeded", totalBytes, maxTotal);
        }

        foreach (var package in manifest.Packages.OrderBy(static item => item.PackageId, StringComparer.Ordinal))
        {
            if (delivery.Budgets.Packages.TryGetValue(package.PackageId, out var limit))
            {
                var bytes = PackageBytes(package, manifestPath);
                CheckBudget("BI1013", "package_budget_exceeded", bytes, limit, label: package.PackageId);
            }
        }

        foreach (var group in manifest.Assets.Where(static asset => asset.Packages.Count > 0
                     && asset.ContentDigest.Length > 0)
                     .GroupBy(static asset => asset.ContentDigest, StringComparer.OrdinalIgnoreCase)
                     .Where(static group => group.Select(asset => asset.RawBytes).Distinct().Count() == 1 && group.Count() > 1)
                     .OrderBy(static group => group.Key, StringComparer.Ordinal))
        {
            foreach (var asset in group.OrderBy(static item => item.ProjectRelativePath, StringComparer.Ordinal))
            {
                Add("BI1014", "warning", "exact_duplicate_content", asset.Id, asset.ProjectRelativePath);
            }
        }

        var definitions = delivery.Packages.ToDictionary(static package => package.Id, StringComparer.Ordinal);
        var packagesById = manifest.Packages.Select(package => ObservedPackage(package, definitions))
            .ToDictionary(static package => package.Id, StringComparer.Ordinal);
        foreach (var asset in shipped.Where(static item => item.Packages.Count > 1)
                     .OrderBy(static item => item.ProjectRelativePath, StringComparer.Ordinal))
        {
            var packageRoles = packagesById.Values.Where(package => asset.Packages.Contains(package.Id, StringComparer.Ordinal))
                .Select(static package => package.Role).ToArray();
            if (packageRoles.Contains(BuildPackageRole.Expansion) && packageRoles.Contains(BuildPackageRole.Base))
            {
                Add("BI1019", "error", "expansion_duplicates_base_asset", asset.Id, asset.ProjectRelativePath);
            }

            if (packageRoles.Contains(BuildPackageRole.Mod) || packageRoles.Contains(BuildPackageRole.Patch))
            {
                continue;
            }

            Add("BI1015", "info", "multi_package_asset", asset.Id, asset.ProjectRelativePath);
        }

        foreach (var package in packagesById.Values.OrderBy(static item => item.Id, StringComparer.Ordinal))
        {
            foreach (var required in package.Requires.Where(required => !packagesById.ContainsKey(required)))
            {
                Add("BI1016", "error", "missing_required_package", null, package.Id);
            }

            if (package.Role == BuildPackageRole.Mod)
            {
                foreach (var asset in manifest.Assets.Where(asset => asset.Packages.Contains(package.Id, StringComparer.Ordinal)))
                {
                    var shadowsBase = asset.Packages.Any(id => packagesById.TryGetValue(id, out var basePackage)
                        && basePackage.Role == BuildPackageRole.Base);
                    if (shadowsBase && !package.Overrides.Contains(asset.Id))
                    {
                        Add("BI1017", "info", "undeclared_mod_override", asset.Id, asset.ProjectRelativePath);
                    }
                }
            }

            var mounted = MountedPackages(package, packagesById);
            foreach (var asset in manifest.Assets.Where(asset => asset.Packages.Contains(package.Id, StringComparer.Ordinal)))
            {
                foreach (var dependencyId in asset.DirectDependencies.Concat(asset.OapDependencies).Distinct())
                {
                    if (known.TryGetValue(dependencyId, out var dependency) && !dependency.Packages.Any(mounted.Contains))
                    {
                        Add("BI1018", "error", "unresolved_mounted_dependency", dependency.Id,
                            asset.ProjectRelativePath);
                    }
                }
            }
        }

        // The legacy catalog leaks authoring paths. Gate this rule when the profile explicitly enables it.
        var normalized = findings.Where(finding => IsEnabled(finding.RuleId))
            .Select(finding => enabled is null && finding.RuleId == "BI1002"
                ? finding with { Severity = "warning" } : finding)
            .OrderBy(static finding => finding.RuleId, StringComparer.Ordinal)
            .ThenBy(static finding => finding.ProjectRelativePath, StringComparer.Ordinal)
            .ThenBy(static finding => finding.AssetId)
            .Distinct().ToArray();
        return new BuildDeliveryValidationResult(normalized,
            delivery.Gate == BuildValidationGate.Fail && normalized.Any(static finding => finding.Severity == "error"))
        {
            BudgetUsage = usage,
        };
    }

    static BuildPackageDefinition ObservedPackage(BuildManifestPackage package,
        IReadOnlyDictionary<string, BuildPackageDefinition> definitions)
    {
        var definition = definitions.GetValueOrDefault(package.PackageId);
        return new BuildPackageDefinition
        {
            Id = package.PackageId,
            Role = package.Requires is null && package.Role == BuildPackageRole.Base
                ? definition?.Role ?? package.Role : package.Role,
            Requires = package.Requires ?? definition?.Requires ?? [],
            Overrides = package.Overrides ?? definition?.Overrides ?? [],
        };
    }

    static string BudgetSeverity(BuildDelivery delivery) => delivery.Gate == BuildValidationGate.Fail ? "error" : "warning";

    static long PackageBytes(BuildManifestPackage package, string? manifestPath)
    {
        if (manifestPath is null || Path.IsPathRooted(package.FileName)
            || package.FileName.Split('/').Any(static part => part == ".."))
        {
            return package.TotalPackagedBytes;
        }

        var root = Path.GetFullPath(Path.GetDirectoryName(Path.GetFullPath(manifestPath))!);
        var path = Path.GetFullPath(Path.Combine(root, package.FileName.Replace('/', Path.DirectorySeparatorChar)));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
            || !File.Exists(path))
        {
            return package.TotalPackagedBytes;
        }

        return new FileInfo(path).Length;
    }

    static HashSet<string> MountedPackages(BuildPackageDefinition package,
        IReadOnlyDictionary<string, BuildPackageDefinition> packages)
    {
        var mounted = new HashSet<string>(StringComparer.Ordinal) { package.Id };
        var pending = new Stack<string>(package.Requires);
        while (pending.TryPop(out var id))
        {
            if (!mounted.Add(id) || !packages.TryGetValue(id, out var required))
            {
                continue;
            }

            foreach (var dependency in required.Requires)
            {
                pending.Push(dependency);
            }
        }

        if (package.Role == BuildPackageRole.Expansion)
        {
            mounted.UnionWith(packages.Values.Where(static item => item.Role == BuildPackageRole.Base)
                .Select(static item => item.Id));
        }

        return mounted;
    }
}

/// <summary>Validation findings and whether the selected fail gate rejects the build.</summary>
/// <param name="Findings">Stable findings in deterministic order.</param>
/// <param name="Failed">True when fail mode found an error or configured budget threshold violation.</param>
[PublicAPI]
public sealed record BuildDeliveryValidationResult(IReadOnlyList<BuildInsightFinding> Findings, bool Failed)
{
    /// <summary>Records exact measurements for budgets that raised a finding.</summary>
    public IReadOnlyList<BuildDeliveryBudgetUsage> BudgetUsage { get; init; } = [];
}

/// <summary>Measured byte usage and the limit for a delivery finding.</summary>
/// <param name="RuleId">The budget rule.</param>
/// <param name="AssetId">The asset ID for per-asset limits, when applicable.</param>
/// <param name="Subject">The asset path, category, or package, when applicable.</param>
/// <param name="ActualBytes">The measured bytes.</param>
/// <param name="LimitBytes">The configured byte limit.</param>
[PublicAPI]
public sealed record BuildDeliveryBudgetUsage(string RuleId, Guid? AssetId, string? Subject, long ActualBytes, long LimitBytes);
