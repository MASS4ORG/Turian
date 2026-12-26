namespace Turian.Engine.Core;

public partial class SkeletonAsset
{
    /// <summary>
    /// Reads the skeleton registered under <paramref name="assetId"/>. The instance is shared between callers and
    /// must not be changed.
    /// </summary>
    /// <param name="database">The asset database the skeleton is registered in.</param>
    /// <param name="assetId">Identifier of the skeleton child asset.</param>
    /// <returns>The skeleton, or <c>null</c> when it cannot be resolved or is inconsistent.</returns>
    public static SkeletonAsset? Resolve(AssetDatabase database, Guid assetId)
    {
        ArgumentNullException.ThrowIfNull(database);
        return AnimationAssetCache.Of(database).Resolve(database, assetId, static stream =>
        {
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var skeleton = Serializer.LoadData<SkeletonAsset>(reader.ReadToEnd());
            skeleton?.Validate();
            return skeleton;
        });
    }

    void Validate()
    {
        var count = Names.Count;
        var valid = Parents.Count == count && Rest.Count == count;
        for (var i = 0; valid && i < count; i++)
        {
            valid = Parents[i] >= -1 && Parents[i] < i;
        }

        foreach (var node in Humanoid)
        {
            valid &= node >= -1 && node < count;
        }

        if (!valid)
        {
            throw new InvalidDataException("The skeleton's node lists are inconsistent.");
        }
    }
}
