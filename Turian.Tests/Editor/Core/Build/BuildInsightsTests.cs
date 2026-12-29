namespace Turian.Tests;

/// <summary>Checks immutable graph closures, shipping projections and catalog path lint.</summary>
public sealed class BuildInsightsTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-insights-").FullName;

    /// <summary>Removes the generated manifest fixtures.</summary>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Closures stop at the requested depth, tolerate cycles and retain the original topology.</summary>
    [Fact]
    public void ClosureIsDepthLimitedCycleSafeAndSnapshotted()
    {
        var a = Asset("a", BuildIncludeReason.ShippedRoot);
        var b = Asset("b", BuildIncludeReason.DependencyOf);
        var c = Asset("c", BuildIncludeReason.DependencyOf);
        a.DirectDependencies = [b.Id];
        b.DirectDependencies = [c.Id];
        c.DirectDependencies = [a.Id];
        a.DirectDependents = [c.Id];
        b.DirectDependents = [a.Id];
        c.DirectDependents = [b.Id];
        var graph = new BuildInsightGraph(new BuildManifest { Assets = [a, b, c] });

        Assert.Equal([b.Id], graph.Closure(a.Id, up: false, depth: 1));
        Assert.Equal([b.Id, c.Id], graph.Closure(a.Id, up: false));
        b.DirectDependencies.Clear();
        Assert.Equal([b.Id, c.Id], graph.Closure(a.Id, up: false));
        Assert.Equal([c.Id, b.Id], graph.Closure(a.Id, up: true));
    }

    /// <summary>Report schema stays pinned, unshipped nodes are excluded and only packaged Untracked assets are unused.</summary>
    [Fact]
    public void ReportContractAndUnusedProjectionAreStable()
    {
        var rootAsset = Asset("Assets/root.scene", BuildIncludeReason.ShippedRoot, "base");
        var dependency = Asset("Assets/used.prefab", BuildIncludeReason.DependencyOf, "base");
        var untracked = Asset("Assets/orphan.png", BuildIncludeReason.Untracked, "base");
        var projectOnly = Asset("Assets/editor-only.png", BuildIncludeReason.Untracked);
        var duplicated = Asset("Assets/shared.asset", BuildIncludeReason.PackageContents, "base");
        duplicated.Packages.Add("dlc");
        rootAsset.DirectDependencies = [dependency.Id];
        dependency.DirectDependents = [rootAsset.Id];
        rootAsset.OapDependencies = [untracked.Id];
        var manifest = new BuildManifest
        {
            EngineVersion = "5.0",
            ProfileId = "desktop",
            Packages =
            [
                new BuildManifestPackage { PackageId = "base", FileName = "Content/base.oap", TotalPackagedBytes = 20 },
                new BuildManifestPackage { PackageId = "dlc", FileName = "Content/dlc.oap", TotalPackagedBytes = 10 }
            ],
            Assets = [rootAsset, dependency, untracked, projectOnly, duplicated]
        };

        var report = BuildInsightReport.Create(manifest);
        var graph = new BuildInsightGraph(manifest);
        Assert.Equal(4, report.Summary.AssetCount);
        Assert.Equal(30, report.Summary.PackageFileBytes);
        Assert.Equal([untracked], graph.Unused());
        Assert.Null(graph.Find("missing"));
        Assert.Equal(rootAsset, graph.Find("Assets/root.scene"));
        using var serialized = JsonDocument.Parse(JsonSerializer.Serialize(report,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Assert.Equal(["schemaVersion", "summary", "categories", "packageRollups", "topOffenders", "includeReasons", "duplicates", "findings"],
            serialized.RootElement.EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["rawBytes", "assetPackagedBytes", "assetCount", "packageCount", "packageFileBytes",
                "engineVersion", "profileId", "sourceRevision"],
            serialized.RootElement.GetProperty("summary").EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["assetType", "assetCount", "rawBytes", "packagedBytes"],
            serialized.RootElement.GetProperty("categories")[0].EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["packageId", "fileName", "manifestAssetCount", "packageFileBytes", "matchedAssetCount"],
            serialized.RootElement.GetProperty("packageRollups")[0].EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["id", "projectRelativePath", "assetType", "rawBytes", "packagedBytes", "includeReason", "packages"],
            serialized.RootElement.GetProperty("topOffenders")[0].EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["reason", "assetCount", "packagedBytes"],
            serialized.RootElement.GetProperty("includeReasons")[0].EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["id", "projectRelativePath", "packagedBytes", "estimatedDuplicateBytes", "packages"],
            serialized.RootElement.GetProperty("duplicates")[0].EnumerateObject().Select(static property => property.Name));
        Assert.Equal(["ruleId", "severity", "code", "assetId", "projectRelativePath", "projectOnlyEdges", "oapOnlyEdges"],
            serialized.RootElement.GetProperty("findings")[0].EnumerateObject().Select(static property => property.Name));
        Assert.Equal("Assets/orphan.png", serialized.RootElement.GetProperty("topOffenders")[0]
            .GetProperty("projectRelativePath").GetString());
    }

    /// <summary>Lint reads only a catalog contained beside the package and reports leaked values without echoing them.</summary>
    [Fact]
    public void CatalogPathLintDoesNotPrintLeakedValues()
    {
        var packageDirectory = Path.Combine(root, "Content");
        Directory.CreateDirectory(packageDirectory);
        var catalog = Path.Combine(packageDirectory, "assetCatalog.json");
        File.WriteAllText(catalog, "{\"path\":\"/private/build/project/Assets/a.png\"}");
        var manifestPath = Path.Combine(root, "build-manifest.json");
        var manifest = new BuildManifest
        {
            Packages = [new BuildManifestPackage { PackageId = "base", FileName = "Content/base.oap" }]
        };

        var finding = Assert.Single(BuildInsightReport.Create(manifest, manifestPath).Findings);
        Assert.Equal("error", finding.Severity);
        Assert.Equal("shipped_catalog_path_leak", finding.Code);
        Assert.DoesNotContain("/private/build/project", JsonSerializer.Serialize(finding), StringComparison.Ordinal);

        File.WriteAllText(catalog, "{\"sourcePath\":\"Assets/secret-source.png\",\"metaPath\":\"Assets/secret-source.png.meta\"}");
        Assert.Equal("shipped_catalog_path_leak", Assert.Single(BuildInsightReport.Create(manifest, manifestPath).Findings).Code);
    }

    /// <summary>Dangling project references remain visible as stable findings without opening referenced paths.</summary>
    [Fact]
    public void MissingReferenceProducesFinding()
    {
        var source = Asset("Assets/source.asset", BuildIncludeReason.ShippedRoot, "base");
        var missing = Guid.Parse("00000000-0000-0000-0000-000000000010");
        source.DirectDependencies = [missing];
        source.OapDependencies = [missing];

        var finding = Assert.Single(BuildInsightReport.Create(new BuildManifest { Assets = [source] }).Findings);
        Assert.Equal("BI1004", finding.RuleId);
        Assert.Equal(missing, finding.AssetId);
        Assert.Equal(source.ProjectRelativePath, finding.ProjectRelativePath);
    }

    /// <summary>Fail mode gates configured byte limits and missing references without gating graph divergence warnings.</summary>
    [Fact]
    public void DeliveryValidatorUsesPackageFileBytesRulesAndGateSemantics()
    {
        var source = Asset("Assets/source.asset", BuildIncludeReason.Untracked, "base");
        var missing = Guid.Parse("00000000-0000-0000-0000-000000000010");
        source.DirectDependencies = [missing];
        source.OapDependencies = [IdFor("Assets/shared.asset")];
        var packageDirectory = Path.Combine(root, "Content");
        Directory.CreateDirectory(packageDirectory);
        var packagePath = Path.Combine(packageDirectory, "base.oap");
        File.WriteAllBytes(packagePath, new byte[32]);
        var manifestPath = Path.Combine(root, "manifest.json");
        var manifest = new BuildManifest
        {
            Packages = [new BuildManifestPackage { PackageId = "base", FileName = "Content/base.oap", TotalPackagedBytes = 2 }],
            Assets = [source]
        };
        var delivery = new BuildDelivery
        {
            Gate = BuildValidationGate.Fail,
            Budgets = new BuildDeliveryBudgets { TotalBytes = 20 },
            Rules = ["BI1001", "BI1004", "BI1005", "BI1012"]
        };

        var result = BuildDeliveryValidator.Validate(manifest, delivery, manifestPath);

        Assert.True(result.Failed);
        Assert.Contains(result.Findings, static finding => finding.Code == "total_budget_exceeded"
            && finding.Severity == "error");
        Assert.Equal(32, Assert.Single(result.BudgetUsage).ActualBytes);
        Assert.Contains(result.Findings, static finding => finding.Code == "missing_project_reference"
            && finding.Severity == "error");
        Assert.Contains(result.Findings, static finding => finding.Code == "untracked_asset"
            && finding.Severity == "warning");
        Assert.Contains(result.Findings, static finding => finding.RuleId == "BI1001"
            && finding.Severity == "warning");

        delivery.Gate = BuildValidationGate.Warn;
        delivery.Rules = ["BI1012"];
        var warning = Assert.Single(BuildDeliveryValidator.Validate(manifest, delivery, manifestPath).Findings);
        Assert.Equal("warning", warning.Severity);
    }

    /// <summary>Duplicate checks use the SHA-256 digest and size, not CRC-32 alone.</summary>
    [Fact]
    public void DeliveryValidatorDoesNotTreatCrcCollisionAsExactDuplicate()
    {
        var first = Asset("Assets/source.asset", BuildIncludeReason.ShippedRoot, "base");
        var second = Asset("Assets/shared.asset", BuildIncludeReason.ShippedRoot, "base");
        first.Crc32 = second.Crc32 = 17;
        first.ContentDigest = "digest-a";
        second.ContentDigest = "digest-b";

        var findings = BuildDeliveryValidator.Validate(new BuildManifest { Assets = [first, second] }, new BuildDelivery()).Findings;

        Assert.DoesNotContain(findings, static finding => finding.RuleId == "BI1014");
    }

    /// <summary>A reference the package index does not carry is normal; only the opposite is reported.</summary>
    [Fact]
    public void EdgeDivergenceReportsOnlyPackageOnlyEdges()
    {
        var source = Asset("Assets/source.asset", BuildIncludeReason.ShippedRoot, "base");
        var target = Asset("Assets/shared.asset", BuildIncludeReason.DependencyOf, "base");
        source.DirectDependencies = [target.Id];
        var manifest = new BuildManifest { Assets = [source, target] };
        Assert.Empty(BuildInsightReport.Create(manifest).Findings);

        target.OapDependencies = [source.Id];
        Assert.Equal("BI1001", Assert.Single(BuildInsightReport.Create(manifest).Findings).RuleId);
    }

    static BuildManifestAsset Asset(string path, BuildIncludeReason reason, string? package = null) => new()
    {
        Id = IdFor(path),
        SourceGuid = IdFor(path),
        ProjectRelativePath = path,
        AssetType = path.EndsWith(".scene", StringComparison.Ordinal) ? "unknown" : "texture",
        RawBytes = 100,
        PackagedBytes = 50,
        Reason = reason,
        Packages = package is null ? [] : [package]
    };

    static Guid IdFor(string path) => path switch
    {
        "Assets/root.scene" => Guid.Parse("00000000-0000-0000-0000-000000000001"),
        "Assets/used.prefab" => Guid.Parse("00000000-0000-0000-0000-000000000002"),
        "Assets/orphan.png" => Guid.Parse("00000000-0000-0000-0000-000000000003"),
        "Assets/editor-only.png" => Guid.Parse("00000000-0000-0000-0000-000000000004"),
        "Assets/source.asset" => Guid.Parse("00000000-0000-0000-0000-000000000008"),
        "Assets/shared.asset" => Guid.Parse("00000000-0000-0000-0000-000000000009"),
        "a" => Guid.Parse("00000000-0000-0000-0000-000000000005"),
        "b" => Guid.Parse("00000000-0000-0000-0000-000000000006"),
        "c" => Guid.Parse("00000000-0000-0000-0000-000000000007"),
        _ => throw new ArgumentOutOfRangeException(nameof(path))
    };
}
