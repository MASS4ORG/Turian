namespace Turian.Engine.Core;

/// <summary>The occlusion pass's program-shaped occluders, drawn with the camera's vertex stage and instance data.</summary>
public partial class StandardRenderSystem : IOccluderRecorder
{
    // Whether a program's surface is where its vertex stage puts it: nothing animates it or cuts it away.
    readonly ConditionalWeakTable<SurfaceProgram, StrongBox<bool>> solidPrograms = [];
    Silk.NET.Vulkan.RenderPass occluderPass;
    FrameInfo occluderFrame;
    RecordState occluderState;

    bool IsSolid(SurfaceProgram program)
    {
        if (!solidPrograms.TryGetValue(program, out var solid))
        {
            solid = new StrongBox<bool>((program.Vertex is null || !program.MovesVertices)
                                        && !ShapesDepth(program.Fragment)
                                        && (program.Depth is null || !ShapesDepth(program.Depth)));
            solidPrograms.Add(program, solid);
        }

        return solid.Value;
    }

    /// <inheritdoc />
    void IOccluderRecorder.RecordOccluder(CommandBuffer commandBuffer, Silk.NET.Vulkan.RenderPass depthPass, int draw)
    {
        if (occluderState.Pipeline is null)
        {
            occluderPass = depthPass;
            var instances = FrameInstances(frameInstances, occluderFrame.FrameIndex, renderList.Draws.Count);
            WriteInstances(instances.Instances, CollectionsMarshal.AsSpan(renderList.Draws));
            BindFrameSets(commandBuffer, occluderFrame.GlobalDescriptorSet, default);
            BindInstances(commandBuffer, instances.Set);
        }

        var item = renderList.Draws[draw];
        Bind(commandBuffer, ref occluderState, item.Model, item.Material);
        item.Model.DrawSubMesh(commandBuffer, item.SubMesh, 1, (uint)draw);
    }
}
