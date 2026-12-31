namespace Turian.Tests;

/// <summary>Distant surfaces stay in front of what they cover, with the near plane right at the camera.</summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class DepthPrecisionRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    readonly VulkanFixture fixture = fixture.WithoutSpreadingLight();

    const int size = 32;

    /// <summary>A wall 5 km away hides one half a metre behind it, though the farther one is drawn first.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AWallKilometresAwayHidesWhatIsJustBehindIt(bool nearFirst)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var quad = PreviewQuadMesh.Get(fixture.Vulkan);
        var root = new Node();
        (float Depth, Color Color)[] walls = [(5000.5f, new Color(0f, 1f, 0f)), (5000f, new Color(1f, 0f, 0f))];
        foreach (var (depth, color) in nearFirst ? walls.Reverse() : walls)
        {
            var wall = new Node { Position = new Vector3(0, 0, depth), Scale = new Vector3(20000), Parent = root };
            wall.AddComponent(new ModelComponent { ModelOverride = quad, Color = color });
            root.Children.Add(wall);
        }

        var light = new Node { Parent = root };
        light.AddComponent(LightComponent.CreatePointLight(3e8f, Vector4.One));
        root.Children.Add(light);

        using var viewer = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        viewer.Camera.Position = Vector3.Zero;
        viewer.Camera.NearPlane = 0.01f;
        viewer.Camera.FarPlane = 20000;
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);

        var centre = (((size / 2) * size) + (size / 2)) * 4;
        Assert.True(pixels[centre + 2] > pixels[centre + 1], "The near wall should show in the middle.");
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.True(pixels[i + 1] <= pixels[i + 2], $"The wall behind shows through at pixel {i / 4}.");
        }
    }
}
