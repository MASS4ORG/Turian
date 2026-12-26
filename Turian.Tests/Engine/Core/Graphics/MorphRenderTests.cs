namespace Turian.Tests;

/// <summary>Offscreen renders of a morphed strip. Skipped without a Vulkan device.</summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class MorphRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 64;

    // The skinned strip with one target that lifts every vertex by 0.25; without a skin when asked.
    static ModelBuilder Strip(bool skinned)
    {
        var builder = SkinnedModelRig.Strip();
        var deltas = new float[builder.Vertices.Length * MorphTarget.Stride];
        for (var i = 0; i < builder.Vertices.Length; i++)
        {
            deltas[(i * MorphTarget.Stride) + 1] = 0.25f;
        }

        builder.MorphDeltas = deltas;
        builder.Morphs = [new MeshMorphs(0, [new MorphTarget(0, (uint)builder.Vertices.Length, 0, 0.25f)])];
        if (!skinned)
        {
            builder.SkinVertices = [];
        }

        return builder;
    }

    /// <summary>A weight moves the mesh exactly as far as the target says, and zero restores it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WeightMovesPixels(bool skinned)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, Strip(skinned));
        using var plain = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        using var viewer = new SceneViewerService(fixture.Vulkan, rig.Database, size, size);
        var root = new Node();
        var component = rig.AddStrip(root, strip, new Vector3(0f, 0f, 4f), 3f);
        if (!skinned)
        {
            component.Skin = null;
        }

        var reference = new Node();
        var still = new Node { Position = new Vector3(0f, 0f, 4f), Scale = new Vector3(3f), Parent = reference };
        still.AddComponent(new ModelComponent { ModelOverride = plain });

        var rest = Frame(viewer, root);
        component.SetMorphWeight(0, 1);
        var morphed = Frame(viewer, root);
        still.Position += new Vector3(0f, 0.75f, 0f);
        var moved = Frame(viewer, reference);
        component.SetMorphWeight(0, 0);
        var restored = Frame(viewer, root);

        Assert.True(Differing(rest, morphed) > size, "the weight did not move the pixels");
        Assert.True(Differing(moved, morphed) < 4, "the morph is not where the delta puts it");
        Assert.Equal(rest, restored);
    }

    /// <summary>A mesh morphed into view is drawn although its bind pose is outside the frustum.</summary>
    [Fact]
    public void CullingIncludesTheMorph()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, Strip(skinned: false));
        using var viewer = new SceneViewerService(fixture.Vulkan, rig.Database, size, size);
        var root = new Node();
        var component = rig.AddStrip(root, strip, new Vector3(0f, -30f, 40f), 10f);
        component.Skin = null;
        Frame(viewer, root);
        Assert.Equal(new RenderCullingStats(0, 1), viewer.CullingStats);

        component.SetMorphWeight(0, 12);
        Frame(viewer, root);

        Assert.Equal(new RenderCullingStats(1, 0), viewer.CullingStats);
    }

    /// <summary>Steady morphed frames with a changing weight allocate what steady static frames do.</summary>
    [Fact]
    public void SteadyFramesDoNotAllocate()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var strip = new VulkanModel(fixture.Vulkan, Strip(skinned: false));
        var morphed = new Node();
        var component = rig.AddStrip(morphed, strip, new Vector3(0f, 0f, 4f));
        component.Skin = null;
        component.SetMorphWeight(0, 0.5f);
        var reference = new Node();
        var still = new Node { Position = new Vector3(0f, 0f, 4f), Parent = reference };
        still.AddComponent(new ModelComponent { ModelOverride = strip });

        var baseline = Allocated(rig, reference);
        var allocated = Allocated(rig, morphed);

        Assert.True(allocated <= baseline + 1024, $"Morphed frames allocated {allocated}, static {baseline}.");
    }

    long Allocated(SkinnedModelRig rig, Node root)
    {
        using var viewer = new SceneViewerService(fixture.Vulkan, rig.Database, size, size);
        for (var i = 0; i < 16; i++)
        {
            viewer.Render(root, 0.016);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 32; i++)
        {
            viewer.Render(root, 0.016);
        }

        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    static byte[] Frame(SceneViewerService viewer, Node root)
    {
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    static int Differing(byte[] a, byte[] b)
    {
        var count = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            if (!a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4)))
            {
                count++;
            }
        }

        return count;
    }
}
