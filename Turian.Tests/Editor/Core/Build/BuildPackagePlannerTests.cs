namespace Turian.Tests.Editor.Core.Build;

/// <summary>Delivery membership, dependency and duplicate-planning regressions.</summary>
public sealed class BuildPackagePlannerTests
{
    static readonly Guid Root = Guid.Parse("00000000-0000-0000-0000-000000000001");
    static readonly Guid Dependency = Guid.Parse("00000000-0000-0000-0000-000000000002");
    static readonly Guid Extra = Guid.Parse("00000000-0000-0000-0000-000000000003");
    static readonly Guid ProjectOnly = Guid.Parse("00000000-0000-0000-0000-000000000004");

    static BuildManifest Manifest() => new()
    {
        Assets =
        [
            new() { Id = Extra, Packages = ["old"], ProjectRelativePath = "Assets/dlc/extra", DirectDependencies = [Dependency] },
            new() { Id = Dependency, Packages = ["old"], DirectDependencies = [Root], PackagedBytes = 10 },
            new() { Id = Root, Packages = ["old"], Reason = BuildIncludeReason.ShippedRoot, DirectDependencies = [Dependency] },
            new() { Id = ProjectOnly },
        ],
    };

    /// <summary>The default keeps every packable asset.</summary>
    [Fact]
    public void LegacyDefaultKeepsCandidatesAndSkipsProjectOnlyAssets()
    {
        var plan = BuildPackagePlanner.Plan(Manifest(), new BuildDelivery(), "game");
        Assert.Equal([Root, Dependency, Extra], Assert.Single(plan.Packages).AssetIds);
        Assert.Empty(plan.ExcludedAssetIds);
        Assert.Equal("legacy untracked", plan.Attribution["game"][Extra]);
    }

    /// <summary>An expansion uses its base package instead of duplicating its assets.</summary>
    [Fact]
    public void ExpansionReusesBaseClosureAndPlanIsIndependentOfInputOrder()
    {
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            Packages =
            [
                new() { Id = "dlc", Role = BuildPackageRole.Expansion, Folders = ["Assets/dlc"] },
                new() { Id = "base", Role = BuildPackageRole.Base },
            ],
        };
        var manifest = Manifest();
        var first = BuildPackagePlanner.Plan(manifest, delivery, "game");
        manifest.Assets.Reverse();
        delivery.Packages.Reverse();
        var second = BuildPackagePlanner.Plan(manifest, delivery, "game");
        Assert.Equal(["base", "dlc"], first.Packages.Select(static p => p.PackageId));
        Assert.Equal([Root, Dependency], first.Packages[0].AssetIds);
        Assert.Equal([Extra], first.Packages[1].AssetIds);
        Assert.Equal(["base"], first.Packages[1].Requires);
        Assert.Equal(first.Packages.SelectMany(static p => p.AssetIds), second.Packages.SelectMany(static p => p.AssetIds));
    }

    /// <summary>Invalid delivery policies cannot produce partial or cyclic plans.</summary>
    [Fact]
    public void RejectsExcludedOrMissingRequiredAssetsAndPackageCycles()
    {
        var delivery = new BuildDelivery { LegacyShipUntracked = false, Exclude = [Dependency] };
        Assert.Contains("excluded", Assert.Throws<InvalidOperationException>(
            () => BuildPackagePlanner.Plan(Manifest(), delivery, "game")).Message);
        delivery.Exclude.Clear();
        delivery.AlwaysInclude.Add(ProjectOnly);
        Assert.Contains("no candidate", Assert.Throws<InvalidOperationException>(
            () => BuildPackagePlanner.Plan(Manifest(), delivery, "game")).Message);
        delivery.AlwaysInclude.Clear();
        delivery.Packages = [new() { Id = "a", Requires = ["b"] }, new() { Id = "b", Requires = ["a"] }];
        Assert.Contains("cycle", Assert.Throws<InvalidOperationException>(
            () => BuildPackagePlanner.Plan(Manifest(), delivery, "game")).Message);
    }

    /// <summary>Duplicate estimates work with measured manifests and dry-run inventories.</summary>
    [Fact]
    public void DuplicatesAreAdvisoryAndDoNotMoveAssets()
    {
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            SharedPackageThresholdBytes = 10,
            Packages =
            [
                new() { Id = "base" },
                new() { Id = "other", Roots = [Dependency] },
            ],
        };
        var plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        Assert.Equal([Root, Dependency], plan.Packages[0].AssetIds);
        Assert.Equal([Root, Dependency], plan.Packages[1].AssetIds);
        Assert.Equal(10, Assert.Single(plan.DuplicateRecommendations).DuplicatedBytes);
        Assert.Equal([Extra], plan.ExcludedAssetIds);

        var inventory = Manifest();
        var asset = inventory.Assets.Single(static asset => asset.Id == Dependency);
        asset.PackagedBytes = 0;
        asset.RawBytes = 35;
        var dryRun = BuildPackagePlanner.Plan(inventory, delivery, "game");
        Assert.Equal(35, Assert.Single(dryRun.DuplicateRecommendations).DuplicatedBytes);
    }
}
