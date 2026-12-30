using System.CommandLine;
using Turian.Editor.CLI;

namespace Turian.Tests;

/// <summary>Exercises the headless report and dependency query commands against a pinned manifest fixture.</summary>
[Collection(SerialTests.Name)]
public sealed class BuildInsightsCliTests : IDisposable
{
    static readonly Guid RootId = Guid.Parse("a1000000-0000-4000-8000-000000000001");
    static readonly Guid DependencyId = Guid.Parse("a1000000-0000-4000-8000-000000000002");
    static readonly Guid UnusedId = Guid.Parse("a1000000-0000-4000-8000-000000000003");
    static readonly Guid RenamedFromId = Guid.Parse("a1000000-0000-4000-8000-000000000004");
    static readonly Guid RenamedToId = Guid.Parse("a1000000-0000-4000-8000-000000000005");
    readonly string root = Directory.CreateTempSubdirectory("turian-insights-cli-").FullName;
    readonly string manifestPath;

    /// <summary>Writes the manifest used by the CLI invocations.</summary>
    public BuildInsightsCliTests()
    {
        manifestPath = Path.Combine(root, "build-manifest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(SampleManifest()));
    }

    /// <inheritdoc/>
    public void Dispose() => Directory.Delete(root, recursive: true);

    /// <summary>Report text includes rollups while JSON preserves the pinned report schema.</summary>
    [Fact]
    public async Task ReportSupportsTextAndJson()
    {
        var (textCode, text) = await Invoke("report", "--manifest", manifestPath);
        Assert.Equal(0, textCode);
        Assert.Contains("Categories:", text);
        Assert.Contains("Packages:", text);
        Assert.Contains("Top assets:", text);
        Assert.Contains("Untracked", text);

        var (jsonCode, jsonText) = await Invoke("report", "--manifest", manifestPath, "--format", "json");
        Assert.Equal(0, jsonCode);
        using var json = JsonDocument.Parse(jsonText);
        Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(3, json.RootElement.GetProperty("summary").GetProperty("assetCount").GetInt32());
        Assert.Equal("Assets/orphan.png", json.RootElement.GetProperty("topOffenders")[0]
            .GetProperty("projectRelativePath").GetString());
    }

    /// <summary>Why prints a witness chain and attributes the selected dependency to its shipped root.</summary>
    [Fact]
    public async Task WhyPrintsWitnessAndRootAttribution()
    {
        var (code, output) = await Invoke("why", "--manifest", manifestPath, "Assets/hero.png");

        Assert.Equal(0, code);
        Assert.Contains(RootId.ToString("D"), output);
        Assert.Contains(DependencyId.ToString("D"), output);
        Assert.Contains("Assets/root.scene", output);
        Assert.Contains("Roots:", output);
    }

    /// <summary>Unused supports text thresholding and JSON output while retaining asset identifiers.</summary>
    [Fact]
    public async Task UnusedSupportsMinimumBytesAndJson()
    {
        var (smallCode, small) = await Invoke("unused", "--manifest", manifestPath, "--min-bytes", "100");
        Assert.Equal(0, smallCode);
        Assert.Contains(UnusedId.ToString("D"), small);

        var (largeCode, large) = await Invoke("unused", "--manifest", manifestPath, "--min-bytes", "101");
        Assert.Equal(0, largeCode);
        Assert.Empty(large.Trim());

        var (jsonCode, jsonText) = await Invoke("unused", "--manifest", manifestPath, "--format", "json");
        Assert.Equal(0, jsonCode);
        using var json = JsonDocument.Parse(jsonText);
        Assert.Equal(UnusedId, json.RootElement[0].GetProperty("id").GetGuid());
    }

    /// <summary>Graph text, JSON and DOT honor direction and depth and keep source IDs in text rows.</summary>
    [Fact]
    public async Task GraphSupportsTextJsonDotDirectionAndDepth()
    {
        var (downCode, downText) = await Invoke("graph", "--manifest", manifestPath, "--asset", RootId.ToString("D"),
            "--down", "--depth", "1");
        Assert.Equal(0, downCode);
        Assert.Contains(DependencyId.ToString("D"), downText);
        Assert.DoesNotContain(UnusedId.ToString("D"), downText);

        var (upCode, upText) = await Invoke("graph", "--manifest", manifestPath, "--asset", DependencyId.ToString("D"), "--up");
        Assert.Equal(0, upCode);
        Assert.Contains(RootId.ToString("D"), upText);

        var (jsonCode, jsonText) = await Invoke("graph", "--manifest", manifestPath, "--asset", RootId.ToString("D"),
            "--format", "json");
        Assert.Equal(0, jsonCode);
        using var json = JsonDocument.Parse(jsonText);
        Assert.Equal(DependencyId, json.RootElement[0].GetProperty("id").GetGuid());

        var (dotCode, dot) = await Invoke("graph", "--manifest", manifestPath, "--asset", DependencyId.ToString("D"),
            "--up", "--format", "dot");
        Assert.Equal(0, dotCode);
        Assert.Contains($"\"{RootId:D}\" -> \"{DependencyId:D}\"", dot);
    }

    /// <summary>Compare reports content, package and dependency changes with separate size totals.</summary>
    [Fact]
    public async Task CompareReportsDeterministicAssetAndPackageDeltas()
    {
        var firstPath = Path.Combine(root, "before.json");
        var secondPath = Path.Combine(root, "after.json");
        var before = SampleManifest();
        before.SourceRevision = "a-revision";
        before.Packages[0].TotalPackagedBytes = 320;
        before.Assets[1].ContentDigest = "unchanged";
        before.Assets[1].RawBytes = 50;
        before.Assets[1].PackagedBytes = 40;
        before.Assets[1].Packages = ["main"];
        before.Assets[1].DirectDependencies = [];
        before.Assets[2].ContentDigest = "stable-orphan";
        before.Assets.Add(new BuildManifestAsset
        {
            Id = RenamedFromId,
            ProjectRelativePath = "Assets/old-name.bin",
            AssetType = "data",
            RawBytes = 12,
            PackagedBytes = 9,
            ContentDigest = "same-payload",
            Packages = ["main"]
        });
        before.Packages[0].AssetCount = before.Assets.Count;

        var after = SampleManifest();
        after.ProfileId = "console";
        after.SourceRevision = "b-revision";
        after.Packages =
        [
            new BuildManifestPackage { PackageId = "base", FileName = "Content/base.oap", TotalPackagedBytes = 360 },
            new BuildManifestPackage { PackageId = "audio", FileName = "Content/audio.oap", TotalPackagedBytes = 25 }
        ];
        after.Assets[0].DirectDependencies = [UnusedId];
        after.Assets[0].OapDependencies = [UnusedId];
        after.Assets[1].ContentDigest = "changed-payload";
        after.Assets[1].PackagedBytes = 70;
        after.Assets[1].Packages = ["audio"];
        after.Assets[1].PackageMetrics = new Dictionary<string, long> { ["audio"] = 65 };
        after.Assets[2].Packages = ["base"];
        after.Assets[2].ContentDigest = "stable-orphan";
        after.Assets[2].PackagedBytes = 105;
        after.Assets.Add(new BuildManifestAsset
        {
            Id = RenamedToId,
            ProjectRelativePath = "Assets/new-name.bin",
            AssetType = "data",
            RawBytes = 12,
            PackagedBytes = 9,
            ContentDigest = "same-payload",
            Packages = ["base"]
        });
        after.Packages[0].AssetCount = after.Assets.Count - 1;
        after.Packages[1].AssetCount = 1;
        File.WriteAllText(firstPath, JsonSerializer.Serialize(before));
        File.WriteAllText(secondPath, JsonSerializer.Serialize(after));

        var (jsonCode, jsonText) = await InvokeCompare(firstPath, secondPath, "json");

        Assert.Equal(0, jsonCode);
        using var json = JsonDocument.Parse(jsonText);
        var report = json.RootElement;
        Assert.True(report.GetProperty("crossProfile").GetBoolean());
        Assert.Equal("a-revision", report.GetProperty("before").GetProperty("sourceRevision").GetString());
        Assert.Equal(2, report.GetProperty("changed").GetArrayLength());
        Assert.Equal(25, report.GetProperty("changed")[0].GetProperty("packagedBytesDelta").GetInt64());
        Assert.False(report.GetProperty("changed")[1].GetProperty("contentChanged").GetBoolean());
        Assert.True(report.GetProperty("changed")[1].GetProperty("packagedSizeChanged").GetBoolean());
        Assert.Equal(1, report.GetProperty("possibleRenames").GetArrayLength());
        Assert.Equal(RenamedFromId, report.GetProperty("possibleRenames")[0].GetProperty("from")
            .GetProperty("id").GetGuid());
        Assert.Equal(["audio"], report.GetProperty("packageMoves")[0].GetProperty("afterPackages")
            .EnumerateArray().Select(static item => item.GetString()).ToArray());
        Assert.Equal(UnusedId, report.GetProperty("dependencyChanges")[0].GetProperty("directAdded")[0].GetGuid());
        Assert.Equal(DependencyId, report.GetProperty("dependencyChanges")[0].GetProperty("oapRemoved")[0].GetGuid());
        Assert.Equal(30, report.GetProperty("sizeDelta").GetProperty("assetPackagedBytes").GetInt64());
        Assert.Equal(35, report.GetProperty("sizeDelta").GetProperty("archiveOverheadBytesDelta").GetInt64());

        var (textCode, text) = await InvokeCompare(firstPath, secondPath, "text");
        Assert.Equal(0, textCode);
        Assert.Contains("possible-rename", text);
        Assert.Contains("package-move", text);
        Assert.Contains("Archive bytes:", text);
    }

    static BuildManifest SampleManifest()
    {
        var root = new BuildManifestAsset
        {
            Id = RootId,
            SourceGuid = RootId,
            ProjectRelativePath = "Assets/root.scene",
            AssetType = "scene",
            RawBytes = 200,
            PackagedBytes = 80,
            Reason = BuildIncludeReason.ShippedRoot,
            Packages = ["main"],
            DirectDependencies = [DependencyId],
            OapDependencies = [DependencyId]
        };
        var dependency = new BuildManifestAsset
        {
            Id = DependencyId,
            SourceGuid = DependencyId,
            ProjectRelativePath = "Assets/hero.png",
            AssetType = "texture",
            RawBytes = 300,
            PackagedBytes = 90,
            Reason = BuildIncludeReason.DependencyOf,
            Packages = ["main"],
            DirectDependents = [RootId],
            WitnessPath = [RootId, DependencyId]
        };
        var unused = new BuildManifestAsset
        {
            Id = UnusedId,
            SourceGuid = UnusedId,
            ProjectRelativePath = "Assets/orphan.png",
            AssetType = "texture",
            RawBytes = 400,
            PackagedBytes = 100,
            Reason = BuildIncludeReason.Untracked,
            Packages = ["main"]
        };
        return new BuildManifest
        {
            EngineVersion = "5.0",
            ProfileId = "desktop",
            Packages =
            [
                new BuildManifestPackage
                {
                    PackageId = "main", FileName = "Content/main.oap", AssetCount = 3, TotalPackagedBytes = 320
                }
            ],
            Assets = [root, dependency, unused]
        };
    }

    async Task<(int Code, string Output)> Invoke(params string[] arguments)
    {
        var factory = typeof(Program).GetMethod("InsightsCommand", BindingFlags.Static | BindingFlags.NonPublic)!;
        var command = (Command)factory.Invoke(null, null)!;
        using var output = new StringWriter();
        var previous = Console.Out;
        try
        {
            Console.SetOut(output);
            var code = await new RootCommand { command }.Parse(["insights", .. arguments])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);
            return (code, output.ToString());
        }
        finally
        {
            Console.SetOut(previous);
        }
    }

    static async Task<(int Code, string Output)> InvokeCompare(string first, string second, string format)
    {
        var factory = typeof(Program).GetMethod("CompareInsightsCommand",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        var command = (Command)factory.Invoke(null, null)!;
        using var output = new StringWriter();
        var previous = Console.Out;
        try
        {
            Console.SetOut(output);
            var code = await new RootCommand { command }.Parse(["compare", first, second, "--format", format])
                .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);
            return (code, output.ToString());
        }
        finally
        {
            Console.SetOut(previous);
        }
    }
}
