namespace Turian.Tests.Editor.Core.Build;

/// <summary>Delivery policy edits, the actionable issue list and the search for past builds.</summary>
public sealed class BuildDeliveryEditingTests
{
    static readonly Guid First = Guid.Parse("00000000-0000-0000-0000-000000000001");
    static readonly Guid Second = Guid.Parse("00000000-0000-0000-0000-000000000002");
    static readonly Guid Third = Guid.Parse("00000000-0000-0000-0000-000000000003");
    static readonly Guid Gone = Guid.Parse("00000000-0000-0000-0000-000000000004");

    /// <summary>Packages are added, renamed and removed with everything that names them.</summary>
    [Fact]
    public void KeepsPackagesConsistent()
    {
        var delivery = new BuildDelivery();
        delivery.AddPackage("menus", "My Game");
        Assert.Equal(["base", "menus"], delivery.Packages.Select(static p => p.Id));
        Assert.Equal("base", delivery.DefaultPackage);
        Assert.NotNull(delivery.PackageNameError("MENUS"));
        Assert.NotNull(delivery.PackageNameError("a b"));
        Assert.Null(delivery.PackageNameError("Menus", renaming: "menus"));

        delivery.Packages[1].Requires.Add("base");
        delivery.Budgets.Packages["base"] = 10;
        delivery.RenamePackage("base", "core");
        Assert.Equal("core", delivery.DefaultPackage);
        Assert.Equal(["core"], delivery.Packages[1].Requires);
        Assert.Equal(10, delivery.Budgets.Packages["core"]);
        Assert.Throws<ArgumentException>(() => delivery.RenamePackage("core", "menus"));

        delivery.SetDefault("menus");
        delivery.RemovePackage("menus");
        Assert.Null(delivery.DefaultPackage);
        delivery.RemovePackage("core");
        Assert.Empty(delivery.Packages);
        Assert.Empty(delivery.Budgets.Packages);

        delivery.RenamePackage("game", "main");
        Assert.Equal("main", Assert.Single(delivery.Packages).Id);
        Assert.Equal("main", delivery.DefaultPackage);
    }

    /// <summary>An asset has one explicit choice at a time.</summary>
    [Fact]
    public void KeepsOneChoicePerAsset()
    {
        var delivery = new BuildDelivery();
        delivery.Assign([First], "game");
        Assert.Equal("game", delivery.DefaultPackage);
        delivery.AddPackage("menus");
        delivery.LeaveOut([Second]);
        delivery.Keep([Third]);
        delivery.Assign([First, Second, Third, Third], "menus");
        Assert.Empty(delivery.Packages[0].Roots);
        Assert.Equal([First, Second, Third], delivery.Packages[1].Roots);
        Assert.Empty(delivery.Exclude);
        Assert.Empty(delivery.AlwaysInclude);

        delivery.LeaveOut([First]);
        delivery.Keep([Second]);
        delivery.Keep([Second]);
        Assert.Equal([First], delivery.Exclude);
        Assert.Equal([Second], delivery.AlwaysInclude);
        delivery.MakeAutomatic([First, Second, Third]);
        Assert.Empty(delivery.Exclude);
        Assert.Empty(delivery.AlwaysInclude);
        Assert.Empty(delivery.Packages[1].Roots);

        delivery.AssignFolder("Assets/UI/", "game");
        delivery.AssignFolder("Assets\\UI", "menus");
        Assert.Empty(delivery.Packages[0].Folders);
        Assert.Equal(["Assets/UI"], delivery.Packages[1].Folders);
        delivery.RemoveFolder("Assets/UI");
        Assert.Empty(delivery.Packages[1].Folders);
        Assert.Throws<ArgumentException>(() => delivery.Assign([First], "missing"));
    }

    /// <summary>Each problem a developer can fix appears once, errors first, then by what fixing saves.</summary>
    [Fact]
    public void ListsActionableIssues()
    {
        var source = Guid.NewGuid();
        static BuildManifestAsset Asset(string path, long bytes, BuildIncludeReason reason = BuildIncludeReason.DependencyOf,
            string digest = "") => new()
            {
                Id = Guid.NewGuid(),
                ProjectRelativePath = path,
                PackagedBytes = bytes,
                RawBytes = bytes,
                Reason = reason,
                ContentDigest = digest,
                Packages = ["base"],
            };
        var orphan = Asset("Assets/model.glb", 10, BuildIncludeReason.Untracked, "same");
        orphan.Id = orphan.SourceGuid = source;
        var part = Asset("Assets/model.glb", 30, BuildIncludeReason.Untracked);
        part.SourceGuid = source;
        var shared = Asset("Assets/shared.png", 100);
        shared.Packages = ["base", "menus"];
        var broken = Asset("Assets/broken.prefab", 1);
        broken.DirectDependencies = [Gone];
        var manifest = new BuildManifest
        {
            Packages = [new() { PackageId = "base", FileName = "base.oap", TotalPackagedBytes = 2048 }],
            Assets = [orphan, part, shared, broken, Asset("Assets/a.png", 7, digest: "same"),
                Asset("Assets/b.png", 7, digest: "same")],
        };
        foreach (var asset in manifest.Assets.Where(static a => a.SourceGuid == Guid.Empty))
        {
            asset.SourceGuid = asset.Id;
        }

        var delivery = new BuildDelivery { Budgets = new() { TotalBytes = 1024 } };
        var issues = BuildIssues.Find(manifest, delivery, null);

        Assert.Equal([BuildIssueKind.MissingReference, BuildIssueKind.SharedDependency, BuildIssueKind.Unreferenced,
            BuildIssueKind.DuplicateContent, BuildIssueKind.OverBudget], issues.Select(static i => i.Kind));
        Assert.Equal(broken.Id, Assert.Single(issues[0].Items).AssetId);
        Assert.Equal(100, issues[1].SavableBytes);
        Assert.Equal((source, 40L), (Assert.Single(issues[2].Items).AssetId, issues[2].SavableBytes));
        Assert.Equal("1 asset ships but nothing uses it", issues[2].Title);
        Assert.Equal(7, issues[3].SavableBytes);
        Assert.Contains("2 KiB, limit 1 KiB", Assert.Single(issues[4].Items).Text);
        Assert.Empty(BuildIssues.Find(new BuildManifest(), null, null));
    }

    /// <summary>A file a folder rule ships although a model already holds its content is unused, not a duplicate.</summary>
    [Fact]
    public void RawFilesHeldByAModelAreUnused()
    {
        var model = Guid.NewGuid();
        var raw = Guid.NewGuid();
        BuildManifestAsset Asset(Guid id, Guid source, string path, BuildIncludeReason reason) => new()
        {
            Id = id,
            SourceGuid = source,
            ProjectRelativePath = path,
            Reason = reason,
            RawBytes = 20,
            PackagedBytes = 9,
            ContentDigest = id == model ? "model" : "buffer",
            Packages = ["base"],
        };
        var manifest = new BuildManifest
        {
            Assets =
            [
                Asset(model, model, "Assets/tree.gltf", BuildIncludeReason.DependencyOf),
                Asset(Guid.NewGuid(), model, "Assets/tree.gltf", BuildIncludeReason.DependencyOf),
                Asset(raw, raw, "Assets/tree.bin", BuildIncludeReason.PackageContents),
            ],
        };

        var issue = Assert.Single(BuildIssues.Find(manifest, null, null));
        Assert.Equal((BuildIssueKind.Unreferenced, 9L), (issue.Kind, issue.SavableBytes));
        Assert.Equal(raw, Assert.Single(issue.Items).AssetId);
    }

    /// <summary>Exports are listed by their place under Output, newest first.</summary>
    [Fact]
    public void FindsPastBuildsNewestFirst()
    {
        var root = Directory.CreateTempSubdirectory("turian-builds-").FullName;
        try
        {
            Assert.Empty(BuildAssetInventory.FindBuilds(root));
            var client = Path.Combine(root, "Output", "Client", "Game.build-manifest.json");
            var server = Path.Combine(root, "Output", "Server.build-manifest.json");
            Directory.CreateDirectory(Path.GetDirectoryName(client)!);
            File.WriteAllText(client, "{}");
            File.WriteAllText(server, "{}");
            File.SetLastWriteTimeUtc(client, DateTime.UtcNow.AddHours(-1));

            var builds = BuildAssetInventory.FindBuilds(root);

            Assert.Equal(["Server", "Client · Game"], builds.Select(static b => b.DisplayName));
            Assert.Equal(client, builds[1].Path);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
