namespace Turian.Engine.Core;

/// <summary>
/// Renders one view of a scene into linear HDR and hands it to the host's display pass. The swap chain and the
/// offscreen viewer share it, so both show the same frame.
/// </summary>
sealed class SceneRenderer : IDisposable
{
    readonly Vulkan vulkan;
    readonly HdrTarget hdr;
    readonly LightingSet lighting;
    readonly ViewUniforms views;
    readonly DecalPass decalPass;
    readonly SceneComposite composite;
    readonly ShadowPass shadows;
    readonly ScreenSpacePass screenSpace;
    readonly ProbePass probes;
    readonly List<DecalDraw> decals = [];
    readonly SceneFrame frame;
    Matrix4x4 lastViewProjection;
    uint frameNumber;
    bool hasShadows;

    /// <summary>
    /// For comparisons: forces the geometry prepass on or off instead of letting the frame's cost decide. The effects
    /// that read it keep it on.
    /// </summary>
    internal static bool? ForcePrepass { get; set; }

    /// <summary>The geometry renderer, which the hosts expose culling and statistics of.</summary>
    public StandardRenderSystem Standard { get; }

    /// <summary>The lighting term drawn instead of the lit result.</summary>
    public LightingDebugView DebugView { get; set; }

    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="assets">The asset database materials and textures are read from.</param>
    /// <param name="globalLayout">The layout of set 0, which the host's global sets use.</param>
    /// <param name="hostPass">The display render pass the composite draws in.</param>
    /// <param name="slots">The frames the host keeps in flight.</param>
    public SceneRenderer(Vulkan vulkan, AssetDatabase assets, DescriptorSetLayout globalLayout, RenderPass hostPass,
        int slots)
    {
        this.vulkan = vulkan;
        lighting = new LightingSet(vulkan, slots);
        Standard = new StandardRenderSystem(vulkan, assets, globalLayout.GetDescriptorSetLayout(),
            lighting.Layout.GetDescriptorSetLayout());
        hdr = new HdrTarget(vulkan);
        views = new ViewUniforms(vulkan, globalLayout, slots);
        decalPass = new DecalPass(vulkan, globalLayout.GetDescriptorSetLayout(), slots);
        composite = new SceneComposite(vulkan, hostPass);
        shadows = new ShadowPass(vulkan, lighting, slots);
        screenSpace = new ScreenSpacePass(vulkan, lighting, slots);
        probes = new ProbePass(vulkan, lighting, slots);
        frame = new SceneFrame
        {
            Ubo = null!,
            Standard = Standard,
            Lighting = lighting,
            Views = views,
            Hdr = hdr,
        };
    }

    /// <summary>Rebuilds what depends on the host's render pass; the device is idle.</summary>
    public void SetHostPass(RenderPass hostPass) => composite.SetHostPass(hostPass);

    /// <summary>
    /// Gathers and culls the scene, fills the lights of <paramref name="ubo"/> and writes this frame's uniforms. Call
    /// it before uploading the UBO.
    /// </summary>
    public void Prepare(in FrameInfo info, GlobalUbo ubo)
    {
        var extent = new Extent2D(info.ViewportWidth, info.ViewportHeight);
        if (hdr.Resize(extent))
        {
            composite.SetTarget(hdr);
            decalPass.InvalidateTargets();
            lighting.Invalidate();
        }

        hdr.Advance();
        views.Begin(info.FrameIndex);
        Standard.Prepare(info, ubo);

        var camera = info.Camera;
        var view = camera.GetViewMatrix();
        var projection = camera.GetProjectionMatrix();
        _ = Matrix4x4.Invert(view, out var world);
        var viewProjection = view * projection;
        _ = Matrix4x4.Invert(viewProjection, out var inverse);

        frame.Info = info;
        frame.Ubo = ubo;
        frame.Camera = new SceneView(view, projection, world.Translation, camera.Front,
            new Rect2D(default, extent));
        frame.PreviousViewProjection = hdr.HistoryValid ? lastViewProjection : viewProjection;
        frame.Quality = QualitySettings.From(vulkan.GraphicsSettings);
        lastViewProjection = viewProjection;

        var block = LightingUbo.Disabled();
        block.ViewProjection = viewProjection;
        block.InverseViewProjection = inverse;
        block.PreviousViewProjection = frame.PreviousViewProjection;
        // A perspective projection has no constant term in w.
        block.CameraPosition = new Vector4(world.Translation, MathF.Abs(projection.M44) < 0.5f ? 1f : 0f);
        block.Viewport = new Vector4(extent.Width, extent.Height, 1f / extent.Width, 1f / extent.Height);
        // The neutral environment lights at full strength until a pass replaces it.
        block.Environment = new Vector4(1f, 0f, 0f, frameNumber++);

        shadows.Prepare(frame, ref block);
        probes.Prepare(frame, ref block);
        hasShadows = HasShadows(block);
        // Shadow filtering and probe volumes make a shaded pixel cost far more than its depth alone.
        screenSpace.Prepare(frame, ref block, ForcePrepass ?? (hasShadows || block.Environment.Z > 0f));
        block.Features.Z = (float)DebugView;
        lighting.Upload(info.FrameIndex, block);
    }

    /// <summary>
    /// Records every pass up to the finished HDR image, outside any render pass. The host's depth is cleared, written
    /// and left in the depth attachment layout for the display pass to load; it must be a transfer source too.
    /// </summary>
    public void RecordScene(in FrameInfo info, Image depthImage, ImageView depthView,
        GpuTimestampQueries? timings = null)
    {
        frame.Timings = timings;
        var commandBuffer = info.CommandBuffer;
        Standard.UploadBatches(info);
        frame.Mark("Uploads and culling");
        shadows.Record(frame);
        if (hasShadows)
        {
            frame.Mark("Shadow maps");
        }

        probes.Record(frame);
        if (probes.Recorded)
        {
            frame.Mark("Probe captures");
        }
        screenSpace.Record(frame, depthImage, depthView);
        RecordMainPass(commandBuffer, depthImage, depthView);
        frame.Mark("Main pass");
        RecordDecals(commandBuffer, depthView);
        hdr.Current.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
            PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
            AccessFlags2.ShaderSampledReadBit);
        hdr.MarkWritten();
    }

    /// <summary>Draws the scene over <paramref name="background"/>, first in the host's display render pass.</summary>
    public void RecordComposite(CommandBuffer commandBuffer, Vector4 background) =>
        composite.Record(commandBuffer, hdr.CurrentIndex,
            Vector4.Clamp(background, Vector4.Zero, Vector4.One), frame.Quality);

    /// <inheritdoc />
    public void Dispose()
    {
        shadows.Dispose();
        probes.Dispose();
        screenSpace.Dispose();
        composite.Dispose();
        decalPass.Dispose();
        Standard.Dispose();
        views.Dispose();
        hdr.Dispose();
        lighting.Dispose();
    }

    void RecordMainPass(CommandBuffer commandBuffer, Image depthImage, ImageView depthView)
    {
        var vk = vulkan.Vk;
        if (!screenSpace.Prepasses)
        {
            ScreenSpacePrepass.DiscardDepth(vulkan, commandBuffer, depthImage);
        }

        Attach(commandBuffer, hdr.Current);
        var target = hdr.Current.View;
        var resolve = default(ImageView);
        if (hdr.Multisampled is { } multisampled)
        {
            Attach(commandBuffer, multisampled);
            (target, resolve) = (multisampled.View, target);
        }

        DynamicRendering.Begin(vk, commandBuffer, hdr.Extent, target, depthView, resolve,
            screenSpace.Prepasses ? AttachmentLoadOp.Load : AttachmentLoadOp.Clear);
        Standard.RecordOpaque(commandBuffer, frame.Slot, frame.Info.GlobalDescriptorSet, lighting.Camera(frame.Slot));
        probes.RecordSky(frame);
        Standard.RecordBlended(commandBuffer);
        vk.CmdEndRendering(commandBuffer);
    }

    static void Attach(CommandBuffer commandBuffer, GpuImage image) =>
        image.Transition(commandBuffer, ImageLayout.ColorAttachmentOptimal,
            PipelineStageFlags2.ColorAttachmentOutputBit,
            AccessFlags2.ColorAttachmentReadBit | AccessFlags2.ColorAttachmentWriteBit);

    // Decals blend into the resolved HDR image, so they are lit values and are tone mapped with the scene.
    void RecordDecals(CommandBuffer commandBuffer, ImageView depthView)
    {
        Standard.CollectDecals(decals);
        if (decals.Count == 0)
        {
            return;
        }

        var target = new DecalTarget(hdr.Current.View, HdrTarget.Format, ImageLayout.ColorAttachmentOptimal,
            hdr.Extent, depthView, vulkan.Device.FindDepthFormat(), vulkan.Device.MsaaSamples, frame.Slot);
        decalPass.Record(commandBuffer, target, frame.Info.GlobalDescriptorSet,
            frame.Camera.View * frame.Camera.Projection, decals);
        frame.Mark("Decals");
    }

    static bool HasShadows(in LightingUbo block)
    {
        for (var i = 0; i < LightingUbo.Cascades; i++)
        {
            if (block.CascadeInfo[i].Z > 0.5f)
            {
                return true;
            }
        }

        for (var i = 0; i < 10; i++)
        {
            if (block.PointShadows[i].X >= 0f)
            {
                return true;
            }
        }

        return false;
    }
}
