namespace Turian.Engine.Core;

/// <summary>Graphics pipelines of the standard render system: the layout, the standard and surface pipelines.</summary>
public partial class StandardRenderSystem
{
    /// <summary>Gets the pipeline a material draws with: its surface program's pipeline, built once per program, or the standard one.</summary>
    StandardPipeline PipelineFor(MaterialResource material)
    {
        if (material.SurfaceKey is not { } key)
        {
            return material.Blended ? transparentPipeline : pipeline;
        }

        if (!surfacePipelines.TryGetValue((key, material.Blended), out var surface))
        {
            surface = Build(material.Blended, material.SurfaceProgram);
            surfacePipelines[(key, material.Blended)] = surface;
        }

        return surface;
    }

    unsafe void CreatePipelineLayout(Silk.NET.Vulkan.DescriptorSetLayout globalSetLayout)
    {
        Silk.NET.Vulkan.DescriptorSetLayout[] descriptorSetLayouts =
        [
            globalSetLayout,
            materials.SetLayout.GetDescriptorSetLayout(),
            instanceLayout.GetDescriptorSetLayout(),
        ];

        fixed (Silk.NET.Vulkan.DescriptorSetLayout* descriptorSetLayoutPtr = descriptorSetLayouts)
        {
            PipelineLayoutCreateInfo pipelineLayoutInfo = new()
            {
                SType = StructureType.PipelineLayoutCreateInfo,
                SetLayoutCount = (uint)descriptorSetLayouts.Length,
                PSetLayouts = descriptorSetLayoutPtr,
            };

            var resultVulkan = vulkan.Vk.CreatePipelineLayout(vulkan.Device.VkDevice, in pipelineLayoutInfo, null, out pipelineLayout);
            if (resultVulkan != Result.Success)
            {
                throw new VulkanException("Vulkan: failed to create pipeline layout: {0}", resultVulkan);
            }
        }
    }

    void CreatePipeline()
    {
        Debug.Assert(pipelineLayout.Handle != 0, "Cannot create pipeline before pipeline layout");
        pipeline = Build(transparent: false, program: null);
        transparentPipeline = Build(transparent: true, program: null);
    }

    // Fills the config and builds the pipeline in one scope: the color blend state points at the config it was filled in.
    StandardPipeline Build(bool transparent, SurfaceProgram? program)
    {
        var pipelineConfig = new PipelineConfigInfo();
        StandardPipeline.DefaultPipelineConfigInfo(ref pipelineConfig);

        StandardPipeline.EnableMultiSampling(ref pipelineConfig, vulkan.Device.MsaaSamples);
        if (transparent)
        {
            StandardPipeline.EnableTransparency(ref pipelineConfig);
        }

        pipelineConfig.RenderPass = renderPass;
        pipelineConfig.PipelineLayout = pipelineLayout;
        if (program is null)
        {
            return new StandardPipeline(vulkan.Vk, vulkan.Device, vertShaderPath, fragShaderPath, pipelineConfig);
        }

        // A program without its own vertex stage keeps the standard one, so its vertex inputs match the mesh.
        var vertBytes = program.Vertex ?? FileUtil.GetShaderBytes(vertShaderPath, "unknown");
        return new StandardPipeline(vulkan.Vk, vulkan.Device, vertBytes, program.Fragment, pipelineConfig);
    }
}
