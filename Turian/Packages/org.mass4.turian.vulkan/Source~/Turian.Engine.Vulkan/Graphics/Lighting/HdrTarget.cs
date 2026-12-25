namespace Turian.Engine.Core;

/// <summary>
/// The linear HDR image the scene is lit into: a multisampled attachment and two single-sample images that take turns,
/// so a frame can read the one before it.
/// </summary>
sealed class HdrTarget(Vulkan vulkan) : IDisposable
{
    /// <summary>The format of every HDR attachment.</summary>
    public const Format Format = Format.R16G16B16A16Sfloat;

    readonly GpuImage[] resolved = new GpuImage[2];
    GpuImage? multisampled;
    int current;
    int written;

    /// <summary>The size of the images.</summary>
    public Extent2D Extent { get; private set; }

    /// <summary>The multisampled attachment, or null when the device renders one sample.</summary>
    public GpuImage? Multisampled => multisampled;

    /// <summary>The single-sample image of this frame.</summary>
    public GpuImage Current => resolved[current];

    /// <summary>The single-sample image of the frame before, sampled in the shader-read layout.</summary>
    public GpuImage Previous => resolved[current ^ 1];

    /// <summary>The index of <see cref="Current"/>.</summary>
    public int CurrentIndex => current;

    /// <summary>Whether <see cref="Previous"/> holds a frame of this size.</summary>
    public bool HistoryValid => written > 0;

    /// <summary>The two single-sample images, by <see cref="CurrentIndex"/>.</summary>
    public GpuImage Resolved(int index) => resolved[index];

    /// <summary>Recreates the images for a new size, waiting for the device; returns whether it did.</summary>
    public bool Resize(Extent2D extent)
    {
        if (extent.Width == Extent.Width && extent.Height == Extent.Height)
        {
            return false;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        Dispose();
        Extent = extent;
        written = 0;
        var samples = vulkan.Device.MsaaSamples;
        if (samples != SampleCountFlags.Count1Bit)
        {
            multisampled = new GpuImage(vulkan, extent, Format,
                ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransientAttachmentBit, samples: samples);
        }

        for (var i = 0; i < resolved.Length; i++)
        {
            resolved[i] = new GpuImage(vulkan, extent, Format, ImageUsageFlags.ColorAttachmentBit
                | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);
        }

        vulkan.Device.RunOnce(commandBuffer =>
        {
            foreach (var image in resolved)
            {
                image.Clear(commandBuffer, default);
                image.Transition(commandBuffer, ImageLayout.ShaderReadOnlyOptimal,
                    PipelineStageFlags2.FragmentShaderBit | PipelineStageFlags2.ComputeShaderBit,
                    AccessFlags2.ShaderSampledReadBit);
            }
        });
        return true;
    }

    /// <summary>Makes the other image this frame's.</summary>
    public void Advance() => current ^= 1;

    /// <summary>Notes that this frame's image was rendered.</summary>
    public void MarkWritten() => written++;

    /// <inheritdoc />
    public void Dispose()
    {
        multisampled?.Dispose();
        multisampled = null;
        for (var i = 0; i < resolved.Length; i++)
        {
            resolved[i]?.Dispose();
            resolved[i] = null!;
        }

        Extent = default;
    }
}
