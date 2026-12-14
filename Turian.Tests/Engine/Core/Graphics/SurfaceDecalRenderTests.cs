namespace Turian.Tests;

/// <summary>
/// Renders a decal box over a pane: the decal tints the pixels inside its box and leaves the rest of the frame alone.
/// Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class SurfaceDecalRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 64;

    /// <summary>A decal box around the pane's centre tints the centre pixel and leaves a corner pixel unchanged.</summary>
    [Fact]
    public void DecalTintsOnlyThePixelsInsideItsBox()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-decal-render-");
        try
        {
            var database = new AssetDatabase();
            var decal = SurfaceProgramRenderTests.RegisterMaterial(database, directory, DecalMaterial());
            var plain = Scene(fixture.Vulkan, null);
            var decaled = Scene(fixture.Vulkan, decal.Id);

            var without = Frame(plain, database);
            var with = Frame(decaled, database);

            Assert.False(Pixel(without, size / 2, size / 2).SequenceEqual(Pixel(with, size / 2, size / 2)),
                "the decal did not change the centre pixel");
            Assert.Equal(Pixel(without, 0, 0), Pixel(with, 0, 0));
            Assert.True(Differing(without, with) < size * size, "the decal changed every pixel of the frame");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>A decal program keeps its shader bytes through the material's JSON.</summary>
    [Fact]
    public void DecalProgramSurvivesSerialization()
    {
        var material = DecalMaterial();

        var loaded = Serializer.LoadData<MaterialAsset>(Serializer.Serialize(material));

        Assert.NotNull(loaded?.DecalProgram);
        Assert.Equal(material.DecalProgram!.Vertex, loaded.DecalProgram!.Vertex);
        Assert.Equal(material.DecalProgram.Fragment, loaded.DecalProgram.Fragment);
    }

    static MaterialAsset DecalMaterial() => new()
    {
        Id = Guid.NewGuid(),
        DecalProgram = new DecalProgram(
            SurfaceDecalProgramData.Decode(SurfaceDecalProgramData.Vertex),
            SurfaceDecalProgramData.Decode(SurfaceDecalProgramData.Fragment)),
    };

    // A pane at depth 4, plus a decal box of size 2 centred on it when a material is given.
    static Node Scene(Vulkan vulkan, Guid? decal)
    {
        var root = new Node();
        SurfaceProgramRenderTests.AddPane(root, PreviewQuadMesh.Get(vulkan), Guid.Empty, 4f);
        if (decal is Guid material)
        {
            var node = new Node { Position = new Vector3(0, 0, 4f), Scale = new Vector3(2f), Parent = root };
            node.AddComponent(new DecalComponent { Material = new AssetReference<MaterialAsset>(material) });
            root.Children.Add(node);
        }

        return root;
    }

    // Renders one frame in a fresh viewer, so the renderer's time is fixed.
    byte[] Frame(Node root, AssetDatabase database)
    {
        using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size);
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return pixels;
    }

    static byte[] Pixel(byte[] frame, int x, int y) => frame.AsSpan(((y * size) + x) * 4, 4).ToArray();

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
