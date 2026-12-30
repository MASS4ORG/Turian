using System.Runtime.InteropServices;

namespace Turian.Tests;

/// <summary>Checks static browser thumbnails through real texture and scene preview providers.</summary>
[Collection(SerialTests.Name)]
public sealed class AssetThumbnailRendererTests(VulkanFixture fixture) : IClassFixture<VulkanFixture>
{
    /// <summary>Model and material providers draw geometry rather than only the viewer's clear color.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SceneThumbnailsContainGeometry(bool material)
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-preview-pixels-");
        var modelId = Guid.Empty;
        try
        {
            var assetsFolder = Directory.CreateDirectory(Path.Combine(directory.FullName, "Assets")).FullName;
            var path = Path.Combine(assetsFolder, material ? "swatch.material" : "quad.glb");
            Asset asset;
            if (material)
            {
                asset = new MaterialAsset { Id = Guid.NewGuid(), BaseColorFactor = new Vector4(1, 0, 0, 1) };
                File.WriteAllText(path, Serializer.Serialize(asset));
            }
            else
            {
                asset = new ModelAsset { Id = Guid.NewGuid() };
                modelId = asset.Id;
                GltfGeometryFixture.Save(path,
                    [
                        new(new(-0.5f, -0.5f, 0), Vector3.One) { Normal = -Vector3.UnitZ },
                        new(new(0.5f, -0.5f, 0), Vector3.One) { Normal = -Vector3.UnitZ },
                        new(new(0.5f, 0.5f, 0), Vector3.One) { Normal = -Vector3.UnitZ },
                        new(new(-0.5f, 0.5f, 0), Vector3.One) { Normal = -Vector3.UnitZ },
                    ], [0, 1, 2, 0, 2, 3]);
            }
            asset.RelativePath = path;
            var database = new AssetDatabase();
            Assert.True(database.RegisterAsset(asset, path));
            using var build = new BuildManager(new AppSettings { ProjectAbsoluteDir = directory.FullName },
                NullLogger.Instance);
            var catalog = new AssetPreviewCatalog(build);
            using var renderer = new VulkanThumbnailRenderer(fixture.Vulkan, database, catalog);
            var image = renderer.Render(new AssetEntry(path, false, asset, directory.FullName), 64);
            Assert.NotNull(image);
            var pixels = MemoryMarshal.Cast<byte, uint>(image.Pixels);
            var background = pixels[0];
            Assert.Equal(0, image.Pixels[3]);
            Assert.Equal(255, image.Pixels[(((32 * image.Width) + 32) * 4) + 3]);
            Assert.NotEqual(background, pixels[(32 * image.Width) + 32]);
            var differing = 0;
            foreach (var pixel in pixels)
            {
                differing += pixel != background ? 1 : 0;
            }

            Assert.True(differing > 100);
            using var inspector = new AssetPreviewView(fixture.Vulkan, database, catalog);
            using var surface = SKSurface.Create(new SKImageInfo(180, 180));
            var font = Font.FromFamilyName("sans-serif", 14);
            var gui = new Gui { Input = Substitute.For<IInputHandler>() };
            try
            {
                InspectorFormsRenderingTests.Frame(gui, surface, font, current => inspector.Draw(current, asset));
                InspectorFormsRenderingTests.Frame(gui, surface, font, current => inspector.Draw(current, asset));
            }
            finally { font.Dispose(); }
            using var inspectorImage = surface.Snapshot();
            using var inspectorPixels = SKBitmap.FromImage(inspectorImage);
            Assert.Equal(0, inspectorPixels.GetPixel(0, 0).Alpha);
            Assert.Equal(255, inspectorPixels.GetPixel(90, 90).Alpha);
        }
        finally
        {
            if (modelId != Guid.Empty)
            {
                ModelAsset.InvalidateCacheEntry(modelId);
            }

            directory.Delete(recursive: true);
        }
    }

    /// <summary>Built-in texture previews are bounded, cached and use type icons for unsupported assets.</summary>
    [Fact]
    public void TexturePreviewIsDecodedAndBounded()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"turian-thumbnail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "image.png");
            using (var bitmap = new SKBitmap(400, 200))
            {
                bitmap.Erase(SKColors.Red);
                using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var stream = File.Create(path);
                data.SaveTo(stream);
            }
            using var build = new BuildManager(new AppSettings { ProjectAbsoluteDir = directory }, NullLogger.Instance);
            using var renderer = new VulkanThumbnailRenderer(null!, new AssetDatabase(), new AssetPreviewCatalog(build));
            using var cache = new AssetThumbnailCache<RasterImage>(renderer.Render);
            var entry = new AssetEntry(path, false, new TextureAsset(), directory);
            cache.RequestImage(entry, "");
            cache.Process();
            var image = cache.RequestImage(entry, "")!;
            Assert.NotNull(image);
            Assert.InRange(image.Width, 1, 128);
            Assert.InRange(image.Height, 1, 128);
            Assert.True(image.Width > image.Height);
            Assert.Null(renderer.Render(entry with { AssetMetadata = null }, 128));
            Assert.Null(renderer.Render(entry with { AssetMetadata = new Asset() }, 128));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>A scene provider renders once per revision and its owned resources are disposed.</summary>
    [Fact]
    public void SceneProviderRendersOnceAndHonorsCustomTextureProviders()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Path.Combine(Path.GetTempPath(), $"turian-thumbnail-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            using var build = new BuildManager(new AppSettings { ProjectAbsoluteDir = directory }, NullLogger.Instance);
            var catalog = new AssetPreviewCatalog(build);
            using var renderer = new VulkanThumbnailRenderer(fixture.Vulkan, new AssetDatabase(), catalog);
            using var cache = new AssetThumbnailCache<RasterImage>(renderer.Render);
            SceneProvider.Builds = 0;
            SceneProvider.Disposals = 0;
            var entry = new AssetEntry("model.obj", false, new ThumbnailSceneAsset(), directory);
            cache.RequestImage(entry, "first");
            cache.Process();
            Assert.NotNull(cache.RequestImage(entry, "first"));
            cache.Process();
            Assert.Equal(1, SceneProvider.Builds);
            Assert.Equal(1, SceneProvider.Disposals);
            cache.RequestImage(entry, "second", 256);
            cache.Process();
            Assert.Equal(2, SceneProvider.Builds);
            Assert.Equal(2, SceneProvider.Disposals);
            CustomTextureProvider.Calls = 0;
            var custom = renderer.Render(entry with { AssetMetadata = new ThumbnailTextureAsset() }, 64);
            Assert.Null(custom);
            Assert.Equal(1, CustomTextureProvider.Calls);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    /// <summary>A 16:9 texture preview of a custom asset is letterboxed into the square thumbnail.</summary>
    [Fact]
    public void WideTexturePreviewKeepsItsAspectRatio()
    {
        Assert.SkipUnless(fixture.Available, fixture.SkipReason);
        var directory = Directory.CreateTempSubdirectory("turian-preview-aspect-");
        try
        {
            var rgba = new byte[32 * 18 * 4];
            Array.Fill(rgba, byte.MaxValue);
            using var texture = new Texture(fixture.Vulkan, 32, 18, rgba, isSrgb: true);
            WideProvider.Preview = texture;
            using var build = new BuildManager(new AppSettings { ProjectAbsoluteDir = directory.FullName },
                NullLogger.Instance);
            using var renderer = new VulkanThumbnailRenderer(fixture.Vulkan, new AssetDatabase(),
                new AssetPreviewCatalog(build));
            var image = renderer.Render(new AssetEntry("hud.ui", false, new WideAsset(), directory.FullName), 64)!;

            Assert.Equal((64, 64), (image.Width, image.Height));
            Assert.Equal(0, Alpha(13));
            Assert.Equal(255, Alpha(15));
            Assert.Equal(255, Alpha(48));
            Assert.Equal(0, Alpha(50));

            byte Alpha(int row) => image.Pixels[(((row * 64) + 32) * 4) + 3];
        }
        finally
        {
            WideProvider.Preview = null;
            directory.Delete(recursive: true);
        }
    }

    /// <summary>The fit keeps the content's shape inside the area.</summary>
    [Theory]
    [InlineData(1600, 900, 128, 72)]
    [InlineData(900, 1600, 72, 128)]
    public void PreviewFitKeepsTheAspectRatio(int width, int height, int fittedWidth, int fittedHeight)
    {
        var fitted = PreviewFit.Contain(128, 128, width, height);

        Assert.Equal(fittedWidth, fitted.Width, 0.001f);
        Assert.Equal(fittedHeight, fitted.Height, 0.001f);
    }

    /// <summary>Returns whatever texture the test assigns.</summary>
    [AssetPreview(typeof(WideAsset))]
    public sealed class WideProvider : ITexturePreviewProvider
    {
        /// <summary>The texture to preview.</summary>
        public static Texture? Preview { get; set; }

        /// <inheritdoc />
        public Texture? GetPreviewTexture(Asset asset, Vulkan vulkan, AssetDatabase assets) => Preview;
    }

    /// <summary>An asset previewed by a wide texture.</summary>
    public sealed class WideAsset : Asset;

    /// <summary>A counted scene provider with an owned preview resource.</summary>
    [AssetPreview(typeof(ThumbnailSceneAsset))]
    public sealed class SceneProvider : IScenePreviewProvider
    {
        /// <summary>Number of preview scenes produced.</summary>
        public static int Builds { get; set; }

        /// <summary>Number of preview resources released.</summary>
        public static int Disposals { get; set; }

        /// <inheritdoc />
        public AssetPreviewScene BuildPreview(Asset asset, Vulkan vulkan, AssetDatabase assets)
        {
            Builds++;
            return new AssetPreviewScene(new Node(), new Bounds(new Vector3(-1), new Vector3(1)), new Resource());
        }

        sealed class Resource : IDisposable
        {
            public void Dispose() => Disposals++;
        }
    }

    /// <summary>A custom texture provider that replaces the source-file thumbnail.</summary>
    [AssetPreview(typeof(ThumbnailTextureAsset))]
    public sealed class CustomTextureProvider : ITexturePreviewProvider
    {
        /// <summary>Number of provider invocations.</summary>
        public static int Calls { get; set; }

        /// <inheritdoc />
        public Texture? GetPreviewTexture(Asset asset, Vulkan vulkan, AssetDatabase assets)
        {
            Calls++;
            return null;
        }
    }

    /// <summary>An asset with a counted scene preview.</summary>
    public sealed class ThumbnailSceneAsset : Asset;

    /// <summary>A texture asset with a custom provider instead of a source-file preview.</summary>
    public sealed class ThumbnailTextureAsset : TextureAsset;
}
