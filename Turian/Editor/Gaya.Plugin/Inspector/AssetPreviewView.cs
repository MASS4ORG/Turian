namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws a small render of the selected asset above its import settings. Resolves a provider from
/// <see cref="AssetPreviewCatalog"/> and draws nothing for asset types without one.
/// </summary>
sealed partial class AssetPreviewView : IDisposable
{
    const uint previewSize = 180;

    readonly Node emptyRoot = new() { Name = "__AssetPreviewEmpty" };
    readonly Vulkan vulkan;
    readonly AssetDatabase assets;
    readonly AssetPreviewCatalog catalog;
    readonly StudioLocalization text;

    // Set from the importer's thread; read on the next frame.
    volatile bool reimported;
    Node root;

    SceneViewerService? service;
    byte[] pixels = [];
    SKImage? frame;

    AssetPreviewScene? scene;
    Guid sceneAssetId;
    Type? sceneProviderType;

    public AssetPreviewView(Vulkan vulkan, AssetDatabase assets, AssetPreviewCatalog catalog,
        StudioLocalization? localization = null)
    {
        this.vulkan = vulkan;
        this.assets = assets;
        this.catalog = catalog;
        text = localization ?? new StudioLocalization();
        root = emptyRoot;
    }

    /// <summary>Draws the preview for <paramref name="asset"/>, or nothing when no provider matches.</summary>
    public void Draw(Gui gui, Asset? asset)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var provider = asset is null ? null : catalog.GetProvider(asset.GetType());
        if (provider is null || asset is null)
        {
            return;
        }

        // Built in the first pass, so both passes lay out the same controls.
        if (gui.Pass == Pass.Pass1Build)
        {
            if (!EnsureService())
            {
                return;
            }

            root = SceneRoot(asset, provider);
        }

        if (service is null)
        {
            return;
        }

        using (gui.Node(previewSize, previewSize, "inspector/asset/preview").Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                Advance(gui);
                Render(gui, gui.CurrentNode.Rect, asset, provider, gui.Time.DeltaTime);
            }
        }

        DrawPlayback(gui);
    }

    bool EnsureService()
    {
        if (service is not null)
        {
            return true;
        }

        try
        {
            service = new SceneViewerService(vulkan, assets, previewSize, previewSize) { ClearColor = Vector4.Zero };
            assets.AssetReimported += OnReimported;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    void Render(Gui gui, Rect rect, Asset asset, IAssetPreviewProvider provider, float deltaTime)
    {
        var svc = service!;

        svc.OverlayTexture = provider is ITexturePreviewProvider textureProvider
            ? textureProvider.GetPreviewTexture(asset, vulkan, assets)
            : null;

        svc.Render(root, deltaTime);

        if (pixels.Length != svc.Width * svc.Height * 4)
        {
            pixels = new byte[svc.Width * svc.Height * 4];
        }

        svc.CopyPixels(pixels);

        frame?.Dispose();
        frame = Snapshot(pixels, svc.Width, svc.Height);
        if (frame is not null)
        {
            gui.DrawImage(frame, rect);
        }
    }

    Node SceneRoot(Asset asset, IAssetPreviewProvider provider)
    {
        if (provider is not IScenePreviewProvider sceneProvider)
        {
            playback = null;
            sceneAssetId = Guid.Empty;
            return emptyRoot;
        }

        if (reimported || sceneAssetId != asset.Id || sceneProviderType != provider.GetType())
        {
            reimported = false;
            scene?.OwnedResources?.Dispose();
            var built = sceneProvider.BuildPreview(asset, vulkan, assets);
            AssetPreviewServices.Initialize(built, vulkan, assets);
            scene = built;
            sceneAssetId = asset.Id;
            sceneProviderType = provider.GetType();
            playback = asset is ModelAsset ? ModelAnimationPreview.Create(built.Root, assets, asset.Id) : null;
            pendingClip = null;
            PreviewFraming.Frame(service!, built);
        }

        return scene!.Value.Root;
    }

    void OnReimported(Guid assetId)
    {
        if (assetId == sceneAssetId)
        {
            reimported = true;
        }
    }

    /// <summary>
    /// Wraps the read-back pixels as an image for this frame. The copy is what makes the buffer safe
    /// to overwrite on the next one; the GPU-shared path is the follow-up to this.
    /// </summary>
    static SKImage? Snapshot(byte[] buffer, uint width, uint height)
    {
        if (width == 0 || height == 0)
        {
            return null;
        }

        var info = new SKImageInfo((int)width, (int)height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            using var pixmap = new SKPixmap(info, handle.AddrOfPinnedObject(), info.RowBytes);
            return SKImage.FromPixelCopy(pixmap);
        }
        finally
        {
            handle.Free();
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (service is not null)
        {
            assets.AssetReimported -= OnReimported;
        }

        scene?.OwnedResources?.Dispose();
        frame?.Dispose();
        service?.Dispose();
    }
}
