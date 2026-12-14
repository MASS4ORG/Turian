namespace Turian.Tests;

/// <summary>
/// Renders materials that carry a baked <see cref="SurfaceProgram"/>: the program's own pipeline draws them in place of
/// the standard shader, and mixed draws bind each pipeline at most twice. Skipped without a Vulkan device.
/// </summary>
/// <param name="fixture">The headless Vulkan device shared by the class.</param>
[Collection(SerialTests.Name)]
public sealed class SurfaceProgramRenderTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    const int size = 32;
    const int center = (((size / 2) * size) + (size / 2)) * 4;

    // A fragment program that writes opaque magenta: `outColor = vec4(1.0, 0.0, 1.0, 1.0)`, compiled with glslc.
    const string magentaProgram =
        "AwIjBwAAAQALAA0ADQAAAAAAAAARAAIAAQAAAAsABgABAAAAR0xTTC5zdGQuNDUwAAAAAA4AAwAAAAAAAQAAAA8ABgAEAAAABAAAAG1haW4AAAAACQAAABAAAwAEAAAABwAAAAMAAwACAAAAwgEAAAQACgBHTF9HT09HTEVfY3BwX3N0eWxlX2xpbmVfZGlyZWN0aXZlAAAEAAgAR0xfR09PR0xFX2luY2x1ZGVfZGlyZWN0aXZlAAUABAAEAAAAbWFpbgAAAAAFAAUACQAAAG91dENvbG9yAAAAAEcABAAJAAAAHgAAAAAAAAATAAIAAgAAACEAAwADAAAAAgAAABYAAwAGAAAAIAAAABcABAAHAAAABgAAAAQAAAAgAAQACAAAAAMAAAAHAAAAOwAEAAgAAAAJAAAAAwAAACsABAAGAAAACgAAAAAAgD8rAAQABgAAAAsAAAAAAAAALAAHAAcAAAAMAAAACgAAAAsAAAAKAAAACgAAADYABQACAAAABAAAAAAAAAADAAAA+AACAAUAAAA+AAMACQAAAAwAAAD9AAEAOAABAA==";

    static readonly SurfaceProgram Magenta = new(Convert.FromBase64String(magentaProgram));

    // A unit-depth pane in front of the default quad: it fills the view at the given depth.
    internal static void AddPane(Node root, Model quad, Guid material, float depth, float scale = 8f, float x = 0f)
    {
        var pane = new Node { Position = new Vector3(x, 0, depth), Scale = new Vector3(scale), Parent = root };
        var model = new ModelComponent { ModelOverride = quad };
        if (material != Guid.Empty)
        {
            model.Materials = [new AssetReference<MaterialAsset>(material)];
        }

        pane.AddComponent(model);
        root.Children.Add(pane);
    }

    (byte B, byte G, byte R) CenterColor(Node root, AssetDatabase database)
    {
        using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size);
        viewer.Render(root, 0.016);
        var pixels = new byte[size * size * 4];
        viewer.CopyPixels(pixels);
        return (pixels[center], pixels[center + 1], pixels[center + 2]);
    }

    internal static MaterialAsset RegisterMaterial(AssetDatabase database, DirectoryInfo directory, MaterialAsset material)
    {
        material.RelativePath = Path.Combine(directory.CreateSubdirectory("Assets").FullName, $"{material.Id:N}.material");
        var path = Path.Combine(directory.FullName, $"{material.Id:N}.material.json");
        File.WriteAllText(path, Serializer.Serialize(material));
        Assert.True(database.RegisterAsset(material, path));
        return material;
    }

    /// <summary>A surface program replaces the standard shader on an opaque pane and on a blended pane with full alpha.</summary>
    [Theory]
    [InlineData(AlphaMode.Opaque)]
    [InlineData(AlphaMode.Blend)]
    public void SurfaceProgramDrawsInPlaceOfTheStandardShader(AlphaMode mode)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-surface-render-");
        try
        {
            var database = new AssetDatabase();
            var material = RegisterMaterial(database, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                AlphaMode = mode,
                SurfaceProgram = Magenta,
            });
            var root = new Node();
            AddPane(root, PreviewQuadMesh.Get(fixture.Vulkan), material.Id, 4f);

            var colour = CenterColor(root, database);

            Assert.True(colour.R > 200 && colour.B > 200 && colour.G < 60,
                $"expected the program's magenta: R={colour.R}, G={colour.G}, B={colour.B}");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>Six panes alternating between a surface program and the standard shader bind at most two pipelines.</summary>
    [Fact]
    public void MixedSurfaceAndStandardDrawsBindEachPipelineAtMostTwice()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-surface-binds-");
        try
        {
            var database = new AssetDatabase();
            var material = RegisterMaterial(database, directory, new MaterialAsset
            {
                Id = Guid.NewGuid(),
                SurfaceProgram = Magenta,
            });
            var quad = PreviewQuadMesh.Get(fixture.Vulkan);
            var root = new Node();
            for (var i = 0; i < 6; i++)
            {
                AddPane(root, quad, i % 2 == 0 ? material.Id : Guid.Empty, 3f, scale: 0.6f, x: (i - 2.5f) * 0.9f);
            }

            using var viewer = new SceneViewerService(fixture.Vulkan, database, size, size);
            viewer.CollectStatistics = true;
            viewer.Render(root, 0.016);

            // Panes sharing a material merge into one instanced draw: two materials, six instances, two draws.
            Assert.Equal(2, viewer.FrameStats.DrawCalls);
            Assert.Equal(6, viewer.FrameStats.Instances);
            Assert.InRange(viewer.FrameStats.PipelineBinds, 1, 2);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    /// <summary>
    /// Renders every baked material in <c>TURIAN_SNAPSHOT_MATERIALS</c>, each on a quad facing the camera, into PNG files in
    /// <c>TURIAN_SNAPSHOT_DIR</c>, for a visual check of the baked surface programs. Skipped unless both are set.
    /// </summary>
    [Fact]
    public void WriteBakedSurfaceSnapshots()
    {
        var source = Environment.GetEnvironmentVariable("TURIAN_SNAPSHOT_MATERIALS");
        var target = Environment.GetEnvironmentVariable("TURIAN_SNAPSHOT_DIR");
        Assert.SkipWhen(string.IsNullOrEmpty(source) || string.IsNullOrEmpty(target),
            "set TURIAN_SNAPSHOT_MATERIALS and TURIAN_SNAPSHOT_DIR to write the snapshots");
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        const int frame = 256;
        Directory.CreateDirectory(target);
        var directory = Directory.CreateTempSubdirectory("turian-surface-snapshots-");
        try
        {
            var quad = PreviewQuadMesh.Get(fixture.Vulkan);
            foreach (var file in Directory.EnumerateFiles(source, "*.material").Order())
            {
                var asset = Serializer.LoadData<MaterialAsset>(File.ReadAllText(file))
                    ?? throw new InvalidDataException($"{file} is not a material.");
                if (asset.SurfaceProgram is null)
                {
                    continue;
                }

                var name = Path.GetFileNameWithoutExtension(file);
                var database = new AssetDatabase();
                var material = RegisterMaterial(database, directory, asset);
                var root = new Node();
                AddPane(root, quad, material.Id, 4f);
                var light = new Node { Position = new Vector3(0, 0, 2), Parent = root };
                light.AddComponent(LightComponent.CreatePointLight(20f, Vector4.One));
                root.Children.Add(light);
                using var viewer = new SceneViewerService(fixture.Vulkan, database, frame, frame);
                viewer.Render(root, 0.016);
                var pixels = new byte[frame * frame * 4];
                viewer.CopyPixels(pixels);
                // An opaque surface stores full alpha; a stored zero alpha is what turned the purple toon white.
                var centre = (((frame / 2) * frame) + (frame / 2)) * 4;
                Assert.True(pixels[centre + 3] == 255, $"{name}: centre alpha {pixels[centre + 3]}, expected 255");
                PngEncoder.Save(Path.Combine(target, name + ".png"), new RasterImage(frame, frame, pixels));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
