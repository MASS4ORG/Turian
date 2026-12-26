namespace Turian.Engine.Core;

/// <summary>
/// A keyframed animation of a skeleton's nodes, produced as a child asset by the model importers. Its payload is the
/// binary form <see cref="Write"/> stores and <see cref="Read"/> loads, not JSON.
/// </summary>
[TypeId("32b3ef37-3fff-5627-ac8f-bfe59177b1b4")]
[PublicAPI]
public partial class AnimationClipAsset : Asset
{
    /// <summary>Gets or sets the clip's name in the source file.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the length in seconds.</summary>
    public float Duration { get; set; }

    /// <summary>Gets or sets the skeleton the tracks were authored for.</summary>
    public AssetReference<SkeletonAsset>? Skeleton { get; set; }

    /// <summary>Gets or sets the animated properties; a property without a track keeps its rest value.</summary>
    [JsonIgnore]
    public AnimationTrack[] Tracks { get; set; } = [];

    /// <summary>Gets or sets the animated morph target weights; a target without a track keeps its default.</summary>
    [JsonIgnore]
    public MorphTrack[] MorphTracks { get; set; } = [];

    /// <summary>Gets or sets the key times in seconds of every track, ascending within each track.</summary>
    [JsonIgnore]
    public float[] Times { get; set; } = [];

    /// <summary>Gets or sets the key values of every track, packed as the track's target and interpolation define.</summary>
    [JsonIgnore]
    public float[] Values { get; set; } = [];
}
