namespace Turian.Engine.Core;

/// <summary>
/// A renderable model: the submesh layout and bounds every host can read, with the GPU buffers owned by the
/// render backend that created it.
/// </summary>
public abstract class Model : IDisposable
{
    /// <summary>
    /// The submeshes that make up this model. Each submesh covers a contiguous
    /// range of the shared index buffer and may carry its own material.
    /// Always contains at least one submesh.
    /// </summary>
    public IReadOnlyList<SubMesh> SubMeshes { get; }

    /// <summary>Gets the model-space bounds enclosing all submeshes.</summary>
    public Bounds Bounds { get; }

    /// <summary>Gets the morph targets of each mesh that has them.</summary>
    public IReadOnlyList<MeshMorphs> Morphs { get; }

    /// <summary>Gets the morph targets of the mesh that starts at a submesh, or <c>null</c>.</summary>
    /// <param name="subMeshStart">The mesh's first submesh.</param>
    public MeshMorphs? MorphsAt(int subMeshStart)
    {
        for (var i = 0; i < Morphs.Count; i++)
        {
            if (Morphs[i].SubMeshStart == subMeshStart)
            {
                return Morphs[i];
            }
        }

        return null;
    }

    /// <summary>Takes the submesh layout and bounds of <paramref name="builder"/>.</summary>
    /// <param name="builder">The geometry the backend uploads.</param>
    protected Model(ModelBuilder builder)
    {
        Morphs = builder.Morphs ?? [];
        SubMeshes = builder.GetBoundedSubMeshes();
        Bounds = SubMeshes.Aggregate(Bounds.Empty, static (bounds, sub) => bounds.Encapsulate(sub.Bounds));
    }

    /// <summary>Shares the submesh layout and bounds of <paramref name="source"/>, for another view of its geometry.</summary>
    /// <param name="source">The model viewed.</param>
    protected Model(Model source)
    {
        ArgumentNullException.ThrowIfNull(source);
        SubMeshes = source.SubMeshes;
        Morphs = source.Morphs;
        Bounds = source.Bounds;
    }

    /// <summary>Releases the backend resources held by the model.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the backend resources; <paramref name="disposing"/> is false from a finalizer.</summary>
    protected abstract void Dispose(bool disposing);
}
