namespace Turian.Engine.Core;

/// <summary>
/// Instances a <see cref="SceneDraw"/> reads in place of the renderer's own: a storage buffer bound at set 2, binding 0,
/// laid out as the vertex stage of the draw's material declares it.
/// </summary>
[PublicAPI]
public sealed class SceneInstances : IDisposable
{
    readonly DescriptorSetLayout layout;
    readonly DescriptorPool pool;

    /// <summary>Binds <paramref name="buffer"/>, which the caller owns and keeps until this is disposed.</summary>
    /// <param name="vulkan">The Vulkan context.</param>
    /// <param name="buffer">A storage buffer.</param>
    public SceneInstances(Vulkan vulkan, Buffer buffer)
    {
        ArgumentNullException.ThrowIfNull(vulkan);
        ArgumentNullException.ThrowIfNull(buffer);
        // Declared as the renderer's own set 2 is, which makes the two compatible.
        layout = new DescriptorSetLayoutBuilder(vulkan.Vk, vulkan.Device)
            .AddBinding(0, DescriptorType.StorageBuffer, ShaderStageFlags.VertexBit)
            .Build();
        pool = new DescriptorPoolBuilder(vulkan.Vk, vulkan.Device).SetMaxSets(1)
            .AddPoolSize(DescriptorType.StorageBuffer, 1).Build();
        DescriptorSet set = default;
        if (!new DescriptorSetWriter(vulkan.Vk, vulkan.Device, layout).WriteBuffer(0, buffer.DescriptorInfo())
                .Build(pool, layout.GetDescriptorSetLayout(), ref set))
        {
            throw new VulkanException("Instance descriptor allocation failed.");
        }

        Set = set;
    }

    internal DescriptorSet Set { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        pool.Dispose();
        layout.Dispose();
    }
}
