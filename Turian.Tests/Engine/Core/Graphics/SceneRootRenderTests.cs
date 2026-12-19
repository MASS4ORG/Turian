namespace Turian.Tests;

/// <summary>The scene root draws like any other node. Skipped without a Vulkan device.</summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class SceneRootRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 32;

    byte[] Pixels(Node root)
    {
        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    /// <summary>A model on the root gives the picture it gives on a child, and an inactive root draws nothing.</summary>
    [Fact]
    public void ModelOnTheRootDrawsAsOnAChild()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var placed = new Transform { Position = new Vector3(0, 0, 4), Scale = new Vector3(4) };
        var root = new Node { Transform = placed };
        root.AddComponent(new ModelComponent { ModelOverride = PreviewQuadMesh.Get(fixture.Vulkan) });
        var parent = new Node();
        var child = new Node { Transform = placed, Parent = parent };
        child.AddComponent(new ModelComponent { ModelOverride = PreviewQuadMesh.Get(fixture.Vulkan) });

        var empty = Pixels(new Node());
        var drawn = Pixels(root);
        root.IsActive = false;

        Assert.NotEqual(empty, drawn);
        Assert.Equal(Pixels(parent), drawn);
        Assert.Equal(empty, Pixels(root));
    }

    /// <summary>A line on the root draws too.</summary>
    [Fact]
    public void LineOnTheRootDraws()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var root = new Node();
        root.AddComponent(new LineRenderer
        {
            Positions = [new(-1, 0, 4), new(1, 0, 4)],
            WidthCurve = new() { Keys = [new(0, 0.4f)] },
            ColorGradient = new() { Keys = [new(0, new Color(1, 0, 0))] },
        });
        root.Awake(null);

        Assert.NotEqual(Pixels(new Node()), Pixels(root));
    }
}
