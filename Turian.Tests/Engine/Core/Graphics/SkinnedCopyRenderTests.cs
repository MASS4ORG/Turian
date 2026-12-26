namespace Turian.Tests;

/// <summary>A viewer that drew one scene and then draws a copy of it, as the Scene view does when Play starts.</summary>
[Collection(SerialTests.Name)]
public sealed class SkinnedCopyRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    /// <summary>A copy holds components with the same ids; its own joints pose it, not the first scene's.</summary>
    [Fact]
    public void CopyWithTheSameIdsShowsItsOwnPose()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        using var rig = new SkinnedModelRig();
        using var model = new VulkanModel(fixture.Vulkan, SkinnedModelRig.Strip());
        using var viewer = new SceneViewerService(fixture.Vulkan, rig.Database, 64, 64);
        viewer.ClearColor = new Vector4(0, 0, 0, 1);
        viewer.Camera.Position = new Vector3(0, 0, -2);
        var id = Guid.NewGuid();

        var edited = new Node();
        rig.AddStrip(edited, model, Vector3.Zero).Id = id;
        var rest = Draw(viewer, edited);

        var running = new Node();
        var copy = rig.AddStrip(running, model, Vector3.Zero);
        copy.Id = id;
        SkinnedModelRig.Joint(copy, 1).Rotation = new Vector3(0f, 0f, 90f);
        var posed = Draw(viewer, running);

        Assert.False(rest.AsSpan().SequenceEqual(posed), "The copy was drawn with the first scene's pose.");
    }

    static byte[] Draw(SceneViewerService viewer, Node root)
    {
        viewer.Render(root, 1.0 / 60);
        var pixels = new byte[64 * 64 * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }
}
