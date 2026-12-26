namespace Turian.Engine.Core;

/// <summary>The morph targets (blend shapes) of one mesh: the deltas of its primitives' vertices.</summary>
/// <param name="SubMeshStart">The mesh's first submesh in the model.</param>
/// <param name="Targets">The targets, in the order weights refer to them.</param>
[PublicAPI]
public sealed record MeshMorphs(uint SubMeshStart, IReadOnlyList<MorphTarget> Targets);

/// <summary>
/// One morph target's deltas, kept only for the range of vertices from its first to its last moving one:
/// <see cref="Stride"/> floats a vertex (position, normal and tangent).
/// </summary>
/// <param name="FirstVertex">The first vertex of the model's buffer the range covers.</param>
/// <param name="VertexCount">The number of vertices the range covers.</param>
/// <param name="DeltaStart">The index of the range's first float in <see cref="ModelBuilder.MorphDeltas"/>.</param>
/// <param name="Radius">The longest position delta, which bounds how far a weight of one moves any vertex.</param>
[PublicAPI]
public readonly record struct MorphTarget(uint FirstVertex, uint VertexCount, uint DeltaStart, float Radius)
{
    /// <summary>The number of floats stored for each covered vertex.</summary>
    public const int Stride = 9;
}
