namespace Turian.Engine.Core;

/// <summary>Schedules the irradiance volumes' probes within a budget, captures and blends them.</summary>
sealed class IrradianceVolumeRenderer : IDisposable
{
    // Captures are deterministic, so a low hysteresis costs no noise and follows changes within a few refreshes.
    const float Hysteresis = 0.6f;

    readonly Vulkan vulkan;
    readonly EnvironmentSky sky;
    readonly LightingSet lightingSet;
    readonly IrradianceVolumeSet volumes = new();
    readonly IrradianceAtlas atlas;
    readonly ProbeRequest[] requests = new ProbeRequest[IrradianceAtlas.Captures];
    readonly int[] invalidated = new int[ProbeGrid.MaxProbes];
    int captured;
    int updates;
    int turn;

    public IrradianceVolumeRenderer(Vulkan vulkan, LightingSet lightingSet, EnvironmentSky sky, int slots)
    {
        this.vulkan = vulkan;
        this.lightingSet = lightingSet;
        this.sky = sky;
        atlas = new IrradianceAtlas(vulkan, slots);
    }

    /// <summary>Every probe of this frame's volumes has been captured.</summary>
    public bool Warm { get; private set; } = true;

    /// <summary>Drops the volumes and their images.</summary>
    public void Release()
    {
        captured = updates = 0;
        Warm = true;
        if (atlas.Irradiance is null)
        {
            return;
        }

        _ = vulkan.Vk.DeviceWaitIdle(vulkan.Device.VkDevice);
        atlas.Release();
        volumes.Reset();
        lightingSet.Set(LightingBinding.ProbeIrradiance, default);
        lightingSet.Set(LightingBinding.ProbeDistance, default);
        lightingSet.Invalidate();
    }

    /// <summary>Picks this frame's probes and describes the volumes in the lighting block.</summary>
    public void Prepare(SceneFrame frame, ref LightingUbo lighting)
    {
        var camera = frame.Camera.Position;
        var rebuilt = volumes.Update(frame.Info.Root, frame.Standard.IrradianceVolumes, camera);
        if (atlas.Ensure(volumes.Layers, volumes.LargestGrid, rebuilt))
        {
            lightingSet.Set(LightingBinding.ProbeIrradiance, atlas.Irradiance!.View);
            lightingSet.Set(LightingBinding.ProbeDistance, atlas.Distance!.View);
            lightingSet.Invalidate();
        }

        var active = volumes.Active;
        var entries = atlas.Updates(frame.Slot);
        Schedule(active, camera, frame.Quality.GlobalIllumination, entries);
        updates = captured;
        Warm = true;
        for (var i = 0; i < active.Length; i++)
        {
            var (grid, layer, blend, intensity) = active[i];
            var stale = grid.TakeInvalidated(invalidated);
            for (var s = 0; s < stale; s++)
            {
                entries[updates++] = new IrradianceAtlas.Update((uint)invalidated[s], (uint)layer, 0, -1f);
            }

            Warm &= grid.Unfilled == 0;
            var counts = grid.Counts;
            var baseCell = grid.BaseCell;
            lighting.Volumes[i] = new IrradianceVolumeData
            {
                Origin = new Vector4(grid.Origin, blend),
                Spacing = new Vector4(grid.Spacing, intensity),
                Counts = new Int4(counts.X, counts.Y, counts.Z, layer),
                BaseCell = new Int4(baseCell.X, baseCell.Y, baseCell.Z, 0),
            };
        }

        lighting.Environment.Z = active.Length;
    }

    /// <summary>Draws the scheduled probes and blends them; true when there were any.</summary>
    public bool Record(SceneFrame frame, float intensity)
    {
        var commandBuffer = frame.Info.CommandBuffer;
        atlas.Initialise(commandBuffer);
        if (updates == 0)
        {
            return false;
        }

        if (captured > 0)
        {
            var (color, depth) = (atlas.Color!, atlas.Depth!);
            ProbeCapture.Attach(commandBuffer, color, depth);
            for (var i = 0; i < captured; i++)
            {
                for (var face = 0; face < CubeFaces.Count; face++)
                {
                    var layer = (uint)(i * CubeFaces.Count + face);
                    ProbeCapture.Face(frame, vulkan.Vk, requests[i].Position, face, IrradianceAtlas.FaceSize,
                        color.LayerView(layer), depth.LayerView(layer), sky, intensity);
                }
            }
        }

        atlas.Blend(commandBuffer, frame.Slot, (uint)updates);
        return true;
    }

    /// <inheritdoc />
    public void Dispose() => atlas.Dispose();

    // The budget is shared in turns, so every volume gets probes even when the first would take them all.
    void Schedule(ReadOnlySpan<IrradianceVolumeSet.Volume> active, Vector3 camera, RenderQuality quality,
        Span<IrradianceAtlas.Update> entries)
    {
        captured = 0;
        if (active.IsEmpty)
        {
            return;
        }

        var budget = quality switch { RenderQuality.Low => 1, RenderQuality.Medium => 2, _ => 4 };
        // An empty volume fills at full speed; the far slab a walking camera uncovers is spread over many frames.
        foreach (var volume in active)
        {
            budget = Math.Clamp(volume.Grid.Unfilled / 32, budget, IrradianceAtlas.Captures);
        }

        turn = (turn + 1) % active.Length;
        for (var k = 0; k < active.Length; k++)
        {
            var (grid, layer, _, _) = active[(turn + k) % active.Length];
            var share = (budget - captured + active.Length - k - 1) / (active.Length - k);
            var count = grid.NextProbes(requests.AsSpan(captured, share), camera);
            var reach = 1.5f * grid.Spacing.Length();
            for (var i = captured; i < captured + count; i++)
            {
                entries[i] = new IrradianceAtlas.Update((uint)requests[i].Index, (uint)layer, (uint)i,
                    requests[i].Fresh ? 0f : Hysteresis, reach);
            }

            captured += count;
        }
    }
}
