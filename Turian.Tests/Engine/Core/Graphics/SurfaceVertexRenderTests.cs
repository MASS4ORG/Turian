namespace Turian.Tests;

/// <summary>
/// Renders a baked program whose vertex stage sways the pane with the renderer's time: the same time gives the same
/// frame, and a later time gives a different one. Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class SurfaceVertexRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 64;

    /// <summary>The vertex stage moves the pane as the time advances, and renders the same frame for the same time.</summary>
    [Fact]
    public void VertexStageFollowsTheRendererTime()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-vertex-render-");
        try
        {
            var database = new AssetDatabase();
            var material = SurfaceProgramRenderTests.RegisterMaterial(database, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                SurfaceProgram = new SurfaceProgram(
                    SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindFragment),
                    SurfaceVertexProgramData.Decode(SurfaceVertexProgramData.WindVertex)),
            });
            var root = new Node();
            SurfaceProgramRenderTests.AddPane(root, PreviewQuadMesh.Get(fixture.Vulkan), material.Id, 4f);

            var first = Frame(root, database, 1.0);
            var again = Frame(root, database, 1.0);
            var later = Frame(root, database, 1.5);

            Assert.True(first.Any(b => b != 0), "the frame is empty");
            Assert.Equal(first, again);
            Assert.True(Differing(first, later) > size, "the sway did not move the pane between two times");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    // Renders one frame in a fresh viewer, so the renderer's time is the given seconds.
    byte[] Frame(Node root, AssetDatabase database, double seconds)
    {
        using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size);
        viewer.Render(root, seconds);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    static int Differing(byte[] a, byte[] b)
    {
        var count = 0;
        for (var i = 0; i < a.Length; i += 4)
        {
            if (a.AsSpan(i, 4).SequenceEqual(b.AsSpan(i, 4)))
            {
                continue;
            }

            count++;
        }

        return count;
    }
}
