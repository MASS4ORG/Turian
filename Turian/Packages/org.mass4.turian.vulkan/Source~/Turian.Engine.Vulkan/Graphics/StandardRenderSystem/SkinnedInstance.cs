namespace Turian.Engine.Core;

/// <summary>
/// One <see cref="SkinnedModelComponent"/>'s GPU resources: the posed vertices, drawn through <see cref="Model"/>, and
/// the joint matrices and descriptors of each frame in flight.
/// </summary>
sealed class SkinnedInstance : IDisposable
{
    readonly Buffer[] joints = new Buffer[SwapChain.MaxFramesInFlight];
    readonly DescriptorSet[] sets = new DescriptorSet[SwapChain.MaxFramesInFlight];
    readonly DescriptorPool pool;

    /// <summary>Allocates the buffers, starting the posed vertices as the bind pose.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="layout">The layout of the four storage buffers the skinning shader binds.</param>
    /// <param name="component">The component posed.</param>
    /// <param name="source">Its model, which must have a skin buffer.</param>
    public SkinnedInstance(Vulkan vulkan, DescriptorSetLayout layout, SkinnedModelComponent component,
        VulkanModel source)
    {
        Component = component;
        Source = source;
        JointCount = component.JointCount;
        var posed = new Buffer(vulkan, Vertex.SizeOf(), source.VertexCount,
            BufferUsageFlags.VertexBufferBit | BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit,
            MemoryPropertyFlags.DeviceLocalBit);
        // A frame that draws without dispatching then shows the bind pose instead of uninitialized memory.
        vulkan.Device.CopyBuffer(source.VertexBuffer.VkBuffer, posed.VkBuffer, posed.BufferSize);
        Model = new VulkanModel(source, posed);

        var frames = (uint)joints.Length;
        pool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device).SetMaxSets(frames)
            .AddPoolSize(DescriptorType.StorageBuffer, frames * 4).Build();
        for (var i = 0; i < joints.Length; i++)
        {
            joints[i] = new Buffer(vulkan, (ulong)Unsafe.SizeOf<Matrix4x4>(), (uint)JointCount,
                BufferUsageFlags.StorageBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit);
            if (joints[i].Map() != Result.Success
                || !new DescriptorSetWriter(vulkan.Vk, vulkan.Device, layout)
                    .WriteBuffer(0, source.VertexBuffer.DescriptorInfo())
                    .WriteBuffer(1, source.SkinBuffer!.DescriptorInfo())
                    .WriteBuffer(2, posed.DescriptorInfo())
                    .WriteBuffer(3, joints[i].DescriptorInfo())
                    .Build(pool, layout.GetDescriptorSetLayout(), ref sets[i]))
            {
                throw new VulkanException("Skinning buffer setup failed.");
            }
        }
    }

    /// <summary>The component posed.</summary>
    public SkinnedModelComponent Component { get; }

    /// <summary>The model whose bind-pose vertices are posed.</summary>
    public VulkanModel Source { get; }

    /// <summary>The source model viewed through the posed vertices.</summary>
    public VulkanModel Model { get; }

    /// <summary>The number of joint matrices the buffers hold.</summary>
    public int JointCount { get; }

    /// <summary>The first vertex to pose.</summary>
    public uint First { get; private set; }

    /// <summary>One past the last vertex to pose.</summary>
    public uint End { get; private set; }

    /// <summary>The frame the component was last gathered in.</summary>
    public long LastSeen { get; set; }

    /// <summary>Limits posing to the vertices the submeshes from <paramref name="start"/> to <paramref name="end"/> read.</summary>
    /// <param name="start">The first submesh drawn.</param>
    /// <param name="end">One past the last submesh drawn.</param>
    public void SelectSubMeshes(int start, int end)
    {
        (First, End) = (uint.MaxValue, 0);
        for (var i = start; i < end; i++)
        {
            var (first, last) = Source.SkinRanges[i];
            First = Math.Min(First, first);
            End = Math.Max(End, last);
        }

        First = Math.Min(First, End);
    }

    /// <summary>Writes the component's current joint matrices for one frame and returns that frame's descriptors.</summary>
    /// <param name="frame">The frame slot, which no submitted work may still read.</param>
    public DescriptorSet Upload(int frame)
    {
        var slot = frame % joints.Length;
        Component.WriteJointMatrices(joints[slot].AsSpan<Matrix4x4>());
        return sets[slot];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        pool.Dispose();
        foreach (var buffer in joints)
        {
            buffer.Dispose();
        }

        Model.Dispose();
    }
}
