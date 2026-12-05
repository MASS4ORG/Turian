namespace Turian.Tests;

/// <summary>
/// Integration coverage for <see cref="WorldUiRenderSystem"/> through <see cref="SceneViewerService"/>:
/// a <see cref="WorldUiQuad"/> supplied via <see cref="SceneViewerService.WorldUiSource"/> is drawn
/// into the scene and shows up in the offscreen read-back. Skipped without a Vulkan device.
/// </summary>
[Collection(SerialTests.Name)]
public sealed class WorldUiRenderSystemTests : IClassFixture<VulkanFixture>
{
    const int size = 32;
    readonly VulkanFixture fixture;

    /// <summary>Instantiates the fixture shared by the Vulkan-backed tests.</summary>
    public WorldUiRenderSystemTests(VulkanFixture fixture) => this.fixture = fixture;

    static Texture OpaqueGreen(Vulkan vulkan)
    {
        var rgba = new byte[size * size * 4];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            rgba[i + 1] = 255; // G
            rgba[i + 3] = 255; // A
        }

        return new Texture(vulkan, size, size, rgba, isSrgb: false, generateMips: false,
            SamplerAddressMode.ClampToEdge);
    }

    /// <summary>With no panels supplied the frame matches the empty baseline.</summary>
    [Fact]
    public void NoPanels_LeavesFrameUnchanged()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var svc = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        var root = new Node();

        svc.Render(root, 0.016);
        var baseline = new byte[size * size * 4];
        svc.CopyPixels(baseline);

        svc.WorldUiSource = static _ => Array.Empty<WorldUiQuad>();
        svc.Render(root, 0.016);
        var again = new byte[size * size * 4];
        svc.CopyPixels(again);

        Assert.Equal(baseline, again);
    }

    /// <summary>Screen and world UI callbacks can detach a scene camera without ending the next frame.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DetachedCameraDuringUiSkipsFrame(bool detachDuringOverlay)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        using var svc = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size);
        var root = new Node();
        var cameraNode = new Node();
        var camera = new CameraComponent();
        cameraNode.AddComponent(camera);
        var worldUiCalls = 0;
        if (detachDuringOverlay)
        {
            svc.OverlaySource = (_, _, _) =>
            {
                cameraNode.RemoveComponent(camera);
                return null;
            };
        }
        svc.WorldUiSource = _ =>
        {
            worldUiCalls++;
            if (!detachDuringOverlay)
            {
                cameraNode.RemoveComponent(camera);
            }
            return Array.Empty<WorldUiQuad>();
        };

        svc.Render(root, 0.016, camera);
        Assert.False(svc.FrameRendered);
        Assert.Equal(detachDuringOverlay ? 0 : 1, worldUiCalls);
        var pixels = Enumerable.Repeat((byte)255, size * size * 4).ToArray();
        svc.CopyPixels(pixels);
        Assert.All(pixels, pixel => Assert.Equal((byte)0, pixel));

        cameraNode.AddComponent(camera);
        svc.OverlaySource = null;
        svc.WorldUiSource = null;
        svc.Render(root, 0.016, camera);
        Assert.True(svc.FrameRendered);
    }

    /// <summary>A green quad in front of the camera is visible in the offscreen read-back.</summary>
    [Fact]
    public void Panel_InFrontOfCamera_IsDrawn()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);

        // Keep the texture alive while the source closure can still be called.
        using (var green = OpaqueGreen(fixture.Vulkan))
        using (var svc = new SceneViewerService(fixture.Vulkan, new AssetDatabase(), size, size))
        {
            var root = new Node();

            // Default EditorCamera sits at the origin looking down -Z; put a big quad two metres ahead.
            var model = Matrix4x4.CreateScale(20f) * Matrix4x4.CreateTranslation(0f, 0f, -2f);
            var quads = new[] { new WorldUiQuad(green, model) };
            svc.WorldUiSource = _ => quads;
            svc.Render(root, 0.016);

            var pixels = new byte[size * size * 4];
            svc.CopyPixels(pixels);

            // OffscreenFrameTarget is B8G8R8A8Unorm; the center pixel should be the panel's green.
            var center = (((size / 2) * size) + (size / 2)) * 4;
            Assert.True(pixels[center + 1] > 200 && pixels[center + 0] < 80 && pixels[center + 2] < 80,
                $"expected green panel at center, got B={pixels[center]} G={pixels[center + 1]} R={pixels[center + 2]}");
            svc.WorldUiSource = null;
        }
    }
}
