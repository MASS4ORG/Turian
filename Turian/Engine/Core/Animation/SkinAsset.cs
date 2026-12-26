namespace Turian.Engine.Core;

/// <summary>
/// The joints that deform a skinned mesh, produced as a child asset by the model importers. Vertex joint indices
/// point into <see cref="Joints"/>.
/// </summary>
[TypeId("9ee465fa-fb78-553f-8f6b-0f584298979f")]
[PublicAPI]
public class SkinAsset : Asset
{
    /// <summary>Gets or sets the skeleton the joints belong to.</summary>
    public AssetReference<SkeletonAsset>? Skeleton { get; set; }

    /// <summary>Gets or sets the node index in <see cref="Skeleton"/> of each joint.</summary>
    public List<int> Joints { get; set; } = [];

    /// <summary>Gets or sets the matrix of each joint that takes a bind-pose vertex into the joint's space.</summary>
    public List<Matrix4x4> InverseBinds { get; set; } = [];

    /// <summary>
    /// Gets or sets, for each joint, the bounds in the joint's space of the vertices it moves, so the bounds of a
    /// posed mesh follow from its joints. Empty bounds mark a joint that moves no vertex.
    /// </summary>
    public List<Bounds> JointBounds { get; set; } = [];

    /// <summary>Reads the skin registered under <paramref name="assetId"/> from <paramref name="database"/>.</summary>
    /// <param name="database">The asset database the skin is registered in.</param>
    /// <param name="assetId">Identifier of the skin child asset.</param>
    /// <returns>The skin asset, or <c>null</c> when it cannot be resolved.</returns>
    public static SkinAsset? Resolve(AssetDatabase database, Guid assetId)
    {
        ArgumentNullException.ThrowIfNull(database);
        return AnimationAssetCache.Of(database).Resolve(database, assetId, static stream =>
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return Serializer.LoadData<SkinAsset>(reader.ReadToEnd());
        });
    }
}
