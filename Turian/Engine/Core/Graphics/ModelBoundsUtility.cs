namespace Turian.Engine.Core;

/// <summary>
/// Resolves a <see cref="ModelComponent"/>'s bounds. Bounds are baked at import time in local
/// (model) space; viewport picking and scene reporting transform them into world space.
/// </summary>
public static class ModelBoundsUtility
{
    /// <summary>
    /// Resolves a model component's bounds in its own local space.
    /// </summary>
    /// <param name="component">The component to measure.</param>
    /// <param name="loadModels">
    /// Whether to resolve <see cref="ModelComponent.ModelInstance"/> when the component references
    /// a whole model rather than a single mesh. Loading a model uploads its GPU resources, so
    /// callers that only need a mesh's precomputed bounds can pass <c>false</c> to skip that.
    /// </param>
    /// <param name="isResolved">
    /// <c>true</c> when the component's reference resolved to bounds (even if those bounds are
    /// empty because <paramref name="loadModels"/> was <c>false</c>); <c>false</c> when the
    /// reference is missing or could not be loaded.
    /// </param>
    /// <returns>The component's local-space bounds, or <see cref="Bounds.Empty"/> if unresolved.</returns>
    public static Bounds ComputeLocalBounds(ModelComponent component, bool loadModels, out bool isResolved)
    {
        ArgumentNullException.ThrowIfNull(component);
        return component.Mesh is { IsEmpty: false } mesh
            ? MeshBounds(component, mesh, loadModels, out isResolved)
            : ModelBounds(component, loadModels, out isResolved);
    }

    static Bounds MeshBounds(ModelComponent component, AssetReference<MeshAsset> meshReference, bool loadModels,
        out bool isResolved)
    {
        var mesh = component.Assets is { } assets ? MeshAsset.Resolve(assets, meshReference.AssetId) : null;
        isResolved = mesh is not null && (!loadModels || component.ModelInstance is not null);
        return mesh?.Bounds ?? Bounds.Empty;
    }

    static Bounds ModelBounds(ModelComponent component, bool loadModels, out bool isResolved)
    {
        if (component.Model is not { IsEmpty: false })
        {
            isResolved = false;
            return Bounds.Empty;
        }

        if (!loadModels)
        {
            isResolved = true;
            return Bounds.Empty;
        }

        var loaded = component.ModelInstance;
        isResolved = loaded is not null;
        return loaded is null ? Bounds.Empty
            : loaded.SubMeshes.Aggregate(Bounds.Empty, static (acc, sub) => acc.Encapsulate(sub.Bounds));
    }

    /// <summary>
    /// Transforms local-space bounds into world space by transforming all eight corners and
    /// re-encapsulating to handle rotation, nonuniform scale and reflection.
    /// </summary>
    /// <param name="local">Bounds in the source space.</param>
    /// <param name="transform">The transform from that space into world space.</param>
    public static Bounds ToWorldBounds(Bounds local, Matrix4x4 transform)
    {
        if (local.IsEmpty)
        {
            return Bounds.Empty;
        }

        var world = Bounds.Empty;

        for (var corner = 0; corner < 8; corner++)
        {
            var point = new Vector3(
                (corner & 1) == 0 ? local.Min.X : local.Max.X,
                (corner & 2) == 0 ? local.Min.Y : local.Max.Y,
                (corner & 4) == 0 ? local.Min.Z : local.Max.Z);

            world = world.Encapsulate(Vector3.Transform(point, transform));
        }

        return world;
    }
}
