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
        var failure = Assert.Throws<BuildPlanException>(() => BuildPackagePlanner.Plan(Manifest(), delivery, "game"));
        Assert.Contains("excluded", failure.Message);
        Assert.Equal((Dependency, "game", Root), (failure.AssetId, failure.PackageId, failure.RequiredBy));
        delivery.Exclude.Clear();
        delivery.AlwaysInclude.Add(ProjectOnly);
        Assert.Contains("no candidate", Assert.Throws<BuildPlanException>(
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
                new() { Id = "other", Roots = [Extra] },
            ],
        };
        var plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        Assert.Equal([Root, Dependency], plan.Packages[0].AssetIds);
        Assert.Equal([Dependency, Extra], plan.Packages[1].AssetIds);
        Assert.Equal(10, Assert.Single(plan.DuplicateRecommendations).DuplicatedBytes);
        Assert.Empty(plan.ExcludedAssetIds);

        var inventory = Manifest();
        var asset = inventory.Assets.Single(static asset => asset.Id == Dependency);
        asset.PackagedBytes = 0;
        asset.RawBytes = 35;
        var dryRun = BuildPackagePlanner.Plan(inventory, delivery, "game");
        Assert.Equal(35, Assert.Single(dryRun.DuplicateRecommendations).DuplicatedBytes);
    }

    /// <summary>An asset assigned to one base package is not copied into another that depends on it.</summary>
    [Fact]
    public void AssignedAssetsStayInTheirOwnBasePackage()
    {
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            Packages = [new() { Id = "a" }, new() { Id = "b", Roots = [Dependency] }],
        };
        var plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        Assert.Equal([Root], plan.Packages[0].AssetIds);
        Assert.Equal([Dependency], plan.Packages[1].AssetIds);

        // A root wins over a folder rule; two roots are the author's choice and keep both.
        delivery.Packages[0].Folders = ["Assets/dlc"];
        delivery.Packages[1].Roots.Add(Extra);
        plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        Assert.DoesNotContain(Extra, plan.Packages[0].AssetIds);
        delivery.Packages[0].Roots = [Extra];
        plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        Assert.All(plan.Packages, static package => Assert.Contains(Extra, package.AssetIds));
    }

    /// <summary>The default package receives the startup assets, and expansions reuse every base package.</summary>
    [Fact]
    public void DefaultPackageReceivesStartupAssets()
    {
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            DefaultPackage = "zeta",
            Packages =
            [
                new() { Id = "alpha" },
                new() { Id = "zeta" },
                new() { Id = "dlc", Role = BuildPackageRole.Expansion, Roots = [Extra] },
            ],
        };
        var plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        var packages = plan.Packages.ToDictionary(static p => p.PackageId, static p => p.AssetIds);
        Assert.Empty(packages["alpha"]);
        Assert.Equal([Root, Dependency], packages["zeta"]);
        Assert.Equal([Extra], packages["dlc"]);
    }

    /// <summary>A startup asset assigned to another package moves there instead of being stored twice.</summary>
    [Fact]
    public void AssignedStartupAssetLeavesTheDefaultPackage()
    {
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            Packages = [new() { Id = "a" }, new() { Id = "b", Roots = [Root] }],
        };
        var plan = BuildPackagePlanner.Plan(Manifest(), delivery, "game");
        Assert.Empty(plan.Packages[0].AssetIds);
        Assert.Equal([Root, Dependency], plan.Packages[1].AssetIds);
    }

    /// <summary>A choice about a source file covers the assets imported from it.</summary>
    [Fact]
    public void ChoicesAboutASourceFileCoverItsParts()
    {
        var manifest = Manifest();
        var part = Guid.Parse("00000000-0000-0000-0000-000000000005");
        manifest.Assets.Add(new() { Id = part, SourceGuid = Extra, Packages = ["old"] });

        var left = BuildPackagePlanner.Plan(manifest, new BuildDelivery { Exclude = [Extra] }, "game");
        Assert.Equal([Extra, part], left.ExcludedAssetIds);

        var kept = BuildPackagePlanner.Plan(manifest,
            new BuildDelivery { LegacyShipUntracked = false, AlwaysInclude = [Extra] }, "game");
        Assert.Contains(part, Assert.Single(kept.Packages).AssetIds);

        var moved = BuildPackagePlanner.Plan(manifest, new BuildDelivery
        {
            LegacyShipUntracked = false,
            Packages = [new() { Id = "a" }, new() { Id = "b", Roots = [Extra] }],
        }, "game");
        Assert.Equal([Extra, part], moved.Packages[1].AssetIds.Except([Dependency]));
    }

    /// <summary>A script's reference yields to an assignment, and a left-out asset leaves its folder rule.</summary>
    [Fact]
    public void ScriptReferencesAndFolderRulesYieldToTheAuthor()
    {
        var manifest = Manifest();
        var extra = manifest.Assets.Single(static asset => asset.Id == Extra);
        extra.Reason = BuildIncludeReason.ShippedRoot;
        extra.WitnessPath = [ProjectOnly, Extra];
        var delivery = new BuildDelivery
        {
            LegacyShipUntracked = false,
            Packages = [new() { Id = "a" }, new() { Id = "b", Folders = ["Assets/dlc"] }],
        };
        var plan = BuildPackagePlanner.Plan(manifest, delivery, "game");
        Assert.DoesNotContain(Extra, plan.Packages[0].AssetIds);
        Assert.Contains(Extra, plan.Packages[1].AssetIds);

        extra.Reason = BuildIncludeReason.Untracked;
        delivery.Exclude = [Extra];
        Assert.Equal([Extra], BuildPackagePlanner.Plan(manifest, delivery, "game").ExcludedAssetIds);
    }
}
