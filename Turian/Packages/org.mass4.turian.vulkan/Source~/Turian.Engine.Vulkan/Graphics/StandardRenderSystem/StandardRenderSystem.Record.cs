namespace Turian.Engine.Core;

/// <summary>Recording of the frame's draws and the state they bind.</summary>
public partial class StandardRenderSystem
{
    void RecordDraws(CommandBuffer commandBuffer, int frameIndex)
    {
        var draws = CollectionsMarshal.AsSpan(renderList.Draws);
        var state = new RecordState { Pipeline = pipeline };
        if (!draws.IsEmpty)
        {
            // One instance per draw, at the draw's index: merged runs read consecutive instances, and an indirect
            // command's first instance is its candidate index.
            var instances = FrameInstances(frameIndex, draws.Length);
            WriteInstances(instances.Instances, draws);
            BindInstances(commandBuffer, instances.Set);
            RecordDrawItems(commandBuffer, draws, ref state);
        }

        RecordBatches(commandBuffer, ref state);
        FrameStats = CollectStatistics ? new RenderFrameStats
        {
            DrawCalls = state.Draws,
            Instances = state.Instances,
            Triangles = state.Triangles,
            MaterialBinds = state.MaterialBinds,
            PipelineBinds = state.PipelineBinds,
            Submeshes = CullingStats,
            Indirect = indirect,
        } : default;
    }

    void RecordDrawItems(CommandBuffer commandBuffer, ReadOnlySpan<DrawItem> draws, ref RecordState state)
    {
        for (var start = 0; start < draws.Length;)
        {
            ref readonly var draw = ref draws[start];
            var count = indirect ? 1 : RenderList.RunLength(draws, start);
            Bind(commandBuffer, ref state, draw.Model, draw.Material);
            if (indirect)
            {
                draw.Model.DrawSubMeshIndirect(commandBuffer, occlusion!.IndirectBuffer, (ulong)start * 20);
            }
            else
            {
                draw.Model.DrawSubMesh(commandBuffer, draw.SubMesh, (uint)count, (uint)start);
            }

            state.Count(draw.Model, draw.SubMesh, count);
            start += count;
        }
    }

    void RecordBatches(CommandBuffer commandBuffer, ref RecordState state)
    {
        foreach (var batch in batches.Visible)
        {
            // A batch whose upload was never recorded has nothing valid to draw yet.
            if (batch.Buffer is not { } buffer || batch.Count == 0)
            {
                continue;
            }

            BindInstances(commandBuffer, buffer.Set);
            var model = batch.Model;
            for (var i = 0; i < model.SubMeshes.Count; i++)
            {
                var material = ResolveMaterial(batch.Component.ModelAssetId, model.SubMeshes[i].MaterialIndex,
                    batch.Component.Material);
                Bind(commandBuffer, ref state, model, material);
                model.DrawSubMesh(commandBuffer, i, (uint)batch.Count, 0);
                state.Count(model, i, batch.Count);
            }
        }
    }

    /// <summary>The state bound while recording one frame, and the counts it reports.</summary>
    struct RecordState
    {
        public VulkanModel? Model;
        public MaterialResource? Material;
        public StandardPipeline? Pipeline;
        public int Draws;
        public int Instances;
        public long Triangles;
        public int MaterialBinds;
        public int PipelineBinds;

        /// <summary>Counts one draw command of <paramref name="instances"/> instances of a submesh.</summary>
        public void Count(VulkanModel model, int subMesh, int instances)
        {
            Draws++;
            Instances += instances;
            Triangles += model.SubMeshes[subMesh].IndexCount / 3 * instances;
        }
    }
}
