using Buffer = Turian.Engine.Core.Buffer;
using Stage = Turian.Tests.ShadowPassTests.Stage;

namespace Turian.Tests;

/// <summary>
/// A component that supplies its own models per view draws them through the main and shadow paths, culled one by one.
/// Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">Tells whether this machine has a Vulkan device.</param>
[Collection(SerialTests.Name)]
public sealed class SceneModelSourceTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    static readonly Vector3 OnQuad = new(0f, 1.5f, 0f);
    static readonly Vector3 InShadow = new(1.5f, 0f, 0f);

    Stage Scene(out TwoQuads source, out Node node)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var stage = new Stage(new Vector3(0f, 9f, -7f), Vector3.Zero);
        stage.Settings.ScreenSpaceReflections = RenderQuality.Off;
        stage.Settings.GlobalIllumination = RenderQuality.Off;
        _ = stage.Box(new Vector3(-10f, -1f, -10f), new Vector3(10f, 0f, 10f));
        _ = stage.Sun(Vector3.Normalize(new Vector3(1f, -1f, 0f)));
        node = new Node { Parent = stage.Root };
        source = new TwoQuads();
        node.AddComponent(source);
        stage.Root.Children.Add(node);
        return stage;
    }

    /// <summary>The source's models show and cast shadows with its material, and only the visible one is submitted.</summary>
    [Fact]
    public void ModelsAreDrawnCulledAndCast()
    {
        using var stage = Scene(out var source, out var node);
        node.IsActive = false;
        var bare = stage.Render();
        node.IsActive = true;
        var pixels = stage.Render();

        Assert.True(stage.At(pixels, OnQuad) < stage.At(bare, OnQuad) - 20, "the red quad is missing");
        Assert.True(stage.At(pixels, InShadow) < stage.At(bare, InShadow) - 20, "the quad casts no shadow");
        Assert.Equal(1, stage.Viewer.CullingStats.Culled);
        Assert.Equal(2, stage.Viewer.CullingStats.Submitted);
        Assert.Single(source.Views);
    }

    /// <summary>Unchanged models leave the maps alone, and one that leaves takes its shadow with it.</summary>
    [Fact]
    public void ShadowsFollowTheListedModels()
    {
        using var stage = Scene(out var source, out _);
        _ = stage.Render();
        var shadowed = stage.At(stage.Render(), InShadow);
        Assert.Equal(0, stage.Viewer.ShadowLayersDrawn);

        source.Hidden = true;
        var pixels = stage.Render();

        Assert.True(stage.Viewer.ShadowLayersDrawn > 0);
        Assert.True(stage.At(pixels, InShadow) > shadowed + 20, "the shadow stayed");
    }

    /// <summary>Custom values alone leave the shadow maps alone, a new version redraws them.</summary>
    [Fact]
    public void ShadowsFollowTheVersionNotTheCustomValues()
    {
        using var stage = Scene(out var source, out _);
        _ = stage.Render();
        _ = stage.Render();

        source.Custom = Vector4.One;
        _ = stage.Render();
        Assert.Equal(0, stage.Viewer.ShadowLayersDrawn);

        source.Version++;
        _ = stage.Render();
        Assert.True(stage.Viewer.ShadowLayersDrawn > 0);
    }

    /// <summary>Models that need their own material keep it when the component overrides it.</summary>
    [Fact]
    public void AnOverrideIsIgnoredByModelsThatNeedTheirMaterial()
    {
        using var stage = Scene(out var source, out _);
        source.NeedsMaterial = true;
        var own = stage.At(stage.Render(), OnQuad);
        source.Materials.Add(new AssetReference<MaterialAsset>(Guid.NewGuid()));

        Assert.Equal(own, stage.At(stage.Render(), OnQuad));
    }

    /// <summary>Each renderer gets its own models, and disposes them once the component is gone or it is disposed.</summary>
    [Fact]
    public void EveryViewOwnsItsModels()
    {
        using var stage = Scene(out var source, out var node);
        var other = new SceneViewerService(stage.Vulkan, stage.Assets, 64, 64);
        _ = stage.Render();
        other.Render(stage.Root, 0.016);
        Assert.Equal(2, source.Views.Count);

        _ = node.RemoveComponent(source);
        for (var i = 0; i <= SwapChain.MaxFramesInFlight + 1; i++)
        {
            _ = stage.Render();
        }

        Assert.True(source.Views[0].Disposed);
        Assert.False(source.Views[1].Disposed);
        other.Dispose();
        Assert.True(source.Views[1].Disposed);
    }

    /// <summary>
    /// A draw reads the range it names of its own instance buffer, with its own material, casts only if it says so, and
    /// another range redraws the shadows.
    /// </summary>
    [Fact]
    public void ADrawReadsItsRangeOfItsOwnInstances()
    {
        using var stage = Scene(out var source, out var node);
        node.IsActive = false;
        var bare = stage.Render();
        node.IsActive = true;
        // Two instances: the first 500 away, the second where the quad was made.
        source.Range = (0, 1);
        var away = stage.Render();
        source.Range = (1, 1);
        var pixels = stage.Render();

        Assert.Equal(stage.At(bare, OnQuad), stage.At(away, OnQuad));
        Assert.True(stage.At(pixels, OnQuad) < stage.At(bare, OnQuad) - 20, "the instance is missing");
        Assert.True(stage.At(pixels, InShadow) < stage.At(bare, InShadow) - 20, "the instance casts no shadow");
        Assert.True(stage.Viewer.ShadowLayersDrawn > 0, "another range left the maps as they were");

        source.Casts = false;
        var silent = stage.Render();
        Assert.Equal(stage.At(bare, InShadow), stage.At(silent, InShadow));
    }

    // Two red quads facing up: one over the origin and one far outside every camera.
    sealed class TwoQuads : ModelComponent, ISceneModelSource
    {
        public List<Quads> Views { get; } = [];

        public bool Hidden { get; set; }

        public bool NeedsMaterial { get; set; }

        public Vector4 Custom { get; set; }

        public int Version { get; set; }

        // When set, one quad drawn from a buffer of two instances instead.
        public (int First, int Count)? Range { get; set; }

        public bool Casts { get; set; } = true;

        public ISceneModels CreateView(Vulkan vulkan)
        {
            var view = new Quads(this, vulkan);
            Views.Add(view);
            return view;
        }
    }

    sealed class Quads(TwoQuads owner, Vulkan vulkan) : ISceneModels
    {
        readonly MaterialAsset material = new()
        {
            Id = Guid.NewGuid(),
            BaseColorFactor = new Vector4(1f, 0f, 0f, 1f),
            MetallicFactor = 0f,
        };

        readonly VulkanModel[] quads = [Quad(vulkan, 0f), Quad(vulkan, 500f)];

        Buffer? placed;
        SceneInstances? instances;

        public bool Disposed { get; private set; }

        public MaterialAsset? Material => material;

        public bool VerticesNeedMaterial => owner.NeedsMaterial;

        public void Prepare(in FrameInfo frame, List<SceneDraw> draws, Action<IDisposable> retire)
        {
            Assert.Empty(draws);
            if (owner.Hidden)
            {
                return;
            }

            if (owner.Range is var (first, count))
            {
                instances ??= new SceneInstances(vulkan, placed = Instances());
                // Bounds that cover both, so culling keeps the draw wherever its instances are.
                draws.Add(new SceneDraw(this, quads[0], 0, new Bounds(new Vector3(-600f), new Vector3(600f)),
                    Vector4.Zero, owner.Version, CastShadows: owner.Casts, Instances: instances,
                    FirstInstance: first, InstanceCount: count));
                return;
            }

            foreach (var quad in quads)
            {
                draws.Add(new SceneDraw(quad, quad, 0, quad.SubMeshes[0].Bounds, owner.Custom, owner.Version));
            }
        }

        public void Dispose()
        {
            Disposed = true;
            MaterialAsset.InvalidateCacheEntry(material.Id);
            foreach (var quad in quads)
            {
                quad.Dispose();
            }

            instances?.Dispose();
            placed?.Dispose();
        }

        Buffer Instances()
        {
            var buffer = new Buffer(vulkan, InstanceData.Size, 2, BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            _ = buffer.Map();
            var data = buffer.AsSpan<InstanceData>();
            var layers = Matrix4x4.Identity;
            layers.M44 = BitConverter.UInt32BitsToSingle(uint.MaxValue);
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = new InstanceData
                {
                    Model = Matrix4x4.CreateTranslation(i == 0 ? 500f : 0f, 0f, 0f),
                    Normal = layers,
                    Color = Vector4.One,
                };
            }

            return buffer;
        }

        static VulkanModel Quad(Vulkan vulkan, float x)
        {
            Vertex Corner(float dx, float dz) =>
                new(new Vector3(x + dx, OnQuad.Y, dz), Vector3.One) { Normal = Vector3.UnitY };
            var builder = new ModelBuilder
            {
                Vertices = [Corner(-0.6f, -0.6f), Corner(0.6f, -0.6f), Corner(0.6f, 0.6f), Corner(-0.6f, 0.6f)],
                // Both windings, so the test does not depend on which face is culled.
                Indices = [0, 1, 2, 0, 2, 3, 0, 2, 1, 0, 3, 2],
            };
            return new VulkanModel(vulkan, builder);
        }
    }
}
