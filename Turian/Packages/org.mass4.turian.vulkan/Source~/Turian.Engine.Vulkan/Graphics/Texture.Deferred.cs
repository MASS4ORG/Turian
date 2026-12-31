namespace Turian.Engine.Core;

public sealed unsafe partial class Texture
{
    Texture(Vulkan vulkan, Format format, uint width, uint height, uint mipLevels, uint arrayLayers,
        SamplerAddressMode addressMode)
    {
        if (!vulkan.Device.SupportsFormat(format, FormatFeatureFlags.SampledImageBit, ImageTiling.Optimal))
        {
            throw new VulkanException($"Vulkan: device cannot sample texture format {format}");
        }

        this.vulkan = vulkan;
        Width = width;
        Height = height;
        MipLevels = mipLevels;
        ArrayLayers = arrayLayers;
        Format = format;
        SizeBytes = checked(TotalLevelBytes(format, width, height, (int)mipLevels) * arrayLayers);
        try
        {
            vulkan.Device.CreateImage2D(width, height, mipLevels, format, ImageTiling.Optimal,
                ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit, MemoryPropertyFlags.DeviceLocalBit,
                out image, out memory, arrayLayers);
            CreateView();
            CreateSampler(addressMode);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates an array texture without uploading it, so filling it never stalls the queue. It may be sampled once every
    /// layer has been filled by <see cref="RecordLayerUpload"/> and that command buffer submitted.
    /// </summary>
    public static Texture CreateUnfilled(Vulkan vulkan, Format format, uint width, uint height, uint mipLevels,
        uint arrayLayers, SamplerAddressMode addressMode = SamplerAddressMode.Repeat)
    {
        ArgumentNullException.ThrowIfNull(vulkan);
        ArgumentOutOfRangeException.ThrowIfZero(mipLevels);
        ArgumentOutOfRangeException.ThrowIfZero(arrayLayers);
        return new Texture(vulkan, format, width, height, mipLevels, arrayLayers, addressMode);
    }

    /// <summary>
    /// Records the copy of one layer outside a render pass. <paramref name="staging"/> holds every layer in turn, each
    /// with its mips tightly packed largest first, and must live until the command buffer has finished.
    /// </summary>
    public void RecordLayerUpload(CommandBuffer commandBuffer, Buffer staging, uint layer)
    {
        ArgumentNullException.ThrowIfNull(staging);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, ArrayLayers);
        var regions = stackalloc BufferImageCopy[(int)MipLevels];
        var offset = layer * (SizeBytes / ArrayLayers);
        for (var level = 0; level < MipLevels; level++)
        {
            var (width, height) = TextureFormats.LevelExtent(Width, Height, level);
            regions[level] = new BufferImageCopy
            {
                BufferOffset = offset,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)level, layer, 1),
                ImageExtent = new Extent3D(width, height, 1),
            };
            offset += TextureFormats.LevelSizeBytes((Ktx2VkFormat)Format, width, height);
        }

        ImageMemoryBarrier barrier = new()
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = ImageLayout.Undefined,
            NewLayout = ImageLayout.TransferDstOptimal,
            DstAccessMask = AccessFlags.TransferWriteBit,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, MipLevels, layer, 1),
        };
        var vk = vulkan.Vk;
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0, 0,
            null, 0, null, 1, in barrier);
        vk.CmdCopyBufferToImage(commandBuffer, staging.VkBuffer, image, ImageLayout.TransferDstOptimal, MipLevels,
            regions);
        barrier.OldLayout = ImageLayout.TransferDstOptimal;
        barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
        barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
        barrier.DstAccessMask = AccessFlags.ShaderReadBit;
        vk.CmdPipelineBarrier(commandBuffer, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0,
            0, null, 0, null, 1, in barrier);
    }
}
