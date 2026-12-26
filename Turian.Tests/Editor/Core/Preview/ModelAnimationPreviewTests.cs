namespace Turian.Tests;

/// <summary>What the asset preview does with an imported rigged model: prefab, posed bounds and playback.</summary>
[Collection(SerialTests.Name)]
public sealed class ModelAnimationPreviewTests : IClassFixture<VulkanFixture>, IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("turian-animation-preview-").FullName;
    readonly AssetDatabase database = new();
    readonly AssetImporter importer;
    readonly ServiceProvider services;
    readonly VulkanFixture fixture;

    /// <summary>Imports a rigged and a static model into a throwaway project.</summary>
    public ModelAnimationPreviewTests(VulkanFixture fixture)
    {
        this.fixture = fixture;
        ProjectPackages.OptOutOfDefault(root, ProjectPackages.RenderBrick);
        var assets = Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName;
        SkinnedGltfFixture.Save(Path.Combine(assets, "rig.glb"));
        GltfGeometryFixture.Save(Path.Combine(assets, "still.glb"),
            [new(Vector3.Zero, Vector3.One), new(Vector3.UnitX, Vector3.One), new(Vector3.UnitY, Vector3.One)],
            [0, 1, 2]);
        var settings = new SettingsService();
        importer = new AssetImporter(NullLogger.Instance, database, settings);
        settings.Set(new AppSettings { ProjectAbsoluteDir = root });
        importer.StartMonitoring();
        importer.StopMonitoring();
        services = new ServiceCollection().AddSingleton(database).BuildServiceProvider();
    }

    /// <summary>Removes the project.</summary>
    public void Dispose()
    {
        services.Dispose();
        importer.Dispose();
        Directory.Delete(root, recursive: true);
    }

    Guid Model(string file) => database.GetAssetsSnapshot().Single(record => record.ParentAssetId == Guid.Empty
        && record.SourceRelativePath.EndsWith(file, StringComparison.Ordinal)).AssetId;

    Node Scene(Guid modelId)
    {
        var scene = new Node { Name = "preview" };
        scene.Children.Add(ModelPlacement.CreateModelNode(database, modelId, "Model"));
        scene.Awake(null, services, allowMissingServices: true);
        return scene;
    }

    /// <summary>A rigged model starts paused at zero, plays by frame time and holds where it is scrubbed to.</summary>
    [Fact]
    public void RiggedModelPlaysAndScrubs()
    {
        var modelId = Model("rig.glb");
        Assert.True(ModelAnimationPreview.IsRigged(database, modelId));
        var scene = Scene(modelId);
        var preview = ModelAnimationPreview.Create(scene, database, modelId)!;

        Assert.Equal(["Wave"], preview.ClipNames);
        Assert.False(preview.IsPlaying);
        preview.Advance(0.25f);
        Assert.Equal(0f, preview.Time);
        var rest = ModelAnimationPreview.PosedBounds(scene);
        Assert.False(rest.IsEmpty);

        preview.Toggle();
        preview.Advance(0.25f);
        Assert.Equal(0.25f, preview.Time, 3);

        preview.Seek(preview.Duration);
        Assert.False(preview.IsPlaying);
        Assert.Equal(preview.Duration, preview.Time, 3);
        Assert.NotEqual(rest, ModelAnimationPreview.PosedBounds(scene));

        preview.Toggle();
        preview.Select(0);
        Assert.True(preview.IsPlaying);
        Assert.Equal(0f, preview.Time);
    }

    /// <summary>Without hips the framing follows the pose, at the size of the clip's largest one.</summary>
    [Fact]
    public void FramingFollowsThePoseAtOneSize()
    {
        var modelId = Model("rig.glb");
        var scene = Scene(modelId);
        var preview = ModelAnimationPreview.Create(scene, database, modelId)!;
        var size = preview.FramingBounds.Size;

        foreach (var time in new[] { 0f, preview.Duration * 0.5f, preview.Duration })
        {
            preview.Seek(time);
            var pose = ModelAnimationPreview.PosedBounds(scene);
            var framing = preview.FramingBounds;
            Assert.Equal(pose.Center.X, framing.Center.X, 1e-4f);
            Assert.Equal(pose.Center.Z, framing.Center.Z, 1e-4f);
            Assert.True(Vector3.Distance(size, framing.Size) < 1e-4f);
            Assert.True(pose.Size.Length() <= size.Length() + 1e-4f);
        }
    }

    /// <summary>A humanoid is centred over its hips, wherever its limbs reach.</summary>
    [Fact]
    public void FramingFollowsTheHips()
    {
        var modelId = Model("rig.glb");
        var scene = Scene(modelId);
        var hips = Child(scene, "Hips");
        hips.Position = new Vector3(5, 1, 2);
        Child(Child(hips, "Spine"), "Head");
        foreach (var side in new[] { "Left", "Right" })
        {
            Child(Child(Child(hips, side + "UpLeg"), side + "Leg"), side + "Foot");
            Child(Child(Child(hips.Children[0], side + "Arm"), side + "ForeArm"), side + "Hand");
        }

        var centre = ModelAnimationPreview.Create(scene, database, modelId)!.FramingBounds.Center;

        Assert.Equal(5f, centre.X, 1e-4f);
        Assert.Equal(2f, centre.Z, 1e-4f);

        static Node Child(Node parent, string name)
        {
            var child = new Node { Name = name };
            parent.Children.Add(child);
            return child;
        }
    }

    /// <summary>The provider's scene draws the pose the playback is scrubbed to.</summary>
    [Fact]
    public void PreviewDrawsThePose()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var modelId = Model("rig.glb");
        var scene = new ModelAssetPreviewProvider()
            .BuildPreview(new ModelAsset { Id = modelId }, fixture.Vulkan, database);
        AssetPreviewServices.Initialize(scene, fixture.Vulkan, database);
        var preview = ModelAnimationPreview.Create(scene.Root, database, modelId)!;
        using var viewer = new SceneViewerService(fixture.Vulkan, database, 64, 64) { ClearColor = Vector4.Zero };
        PreviewFraming.Frame(viewer, scene);
        var rest = new byte[64 * 64 * 4];
        var posed = new byte[rest.Length];

        viewer.Render(scene.Root, 0);
        viewer.CopyPixels(rest);
        preview.Seek(preview.Duration);
        viewer.Render(scene.Root, 0);
        viewer.CopyPixels(posed);

        Assert.Contains(rest, static value => value != 0);
        Assert.NotEqual(rest, posed);
    }

    /// <summary>A static model keeps its geometry preview.</summary>
    [Fact]
    public void StaticModelHasNoPlayback()
    {
        var modelId = Model("still.glb");

        Assert.False(ModelAnimationPreview.IsRigged(database, modelId));
        var scene = Scene(modelId);
        Assert.Null(ModelAnimationPreview.Create(scene, database, modelId));
        Assert.True(ModelAnimationPreview.PosedBounds(scene).IsEmpty);
    }
}
