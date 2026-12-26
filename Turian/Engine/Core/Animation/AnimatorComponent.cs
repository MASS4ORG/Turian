namespace Turian.Engine.Core;

/// <summary>Plays animation clips on the nodes of a skeleton under its node, with cross-fading between clips.</summary>
[ComponentContextMenu("Animation/Animator")]
[TypeId("20a4cc71-1175-510b-96a4-d1f0b52d99d9")]
[PublicAPI]
public partial class AnimatorComponent : Component
{
    /// <summary>Gets or sets the skeleton whose nodes are found under this component's node, by name.</summary>
    public AssetReference<SkeletonAsset>? Skeleton { get; set; }

    /// <summary>
    /// Gets or sets the clip played on start. A clip made for another skeleton is retargeted when both are humanoid,
    /// and otherwise animates the nodes that share its nodes' names.
    /// </summary>
    public AssetReference<AnimationClipAsset>? Clip { get; set; }

    /// <summary>Gets or sets whether <see cref="Clip"/> plays when the scene starts.</summary>
    public bool PlayOnStart { get; set; } = true;

    /// <summary>Gets or sets whether playback restarts at the clip's end instead of holding the last frame.</summary>
    public bool Loop { get; set; } = true;

    /// <summary>Gets or sets the playback rate; a negative rate plays backwards.</summary>
    public float Speed { get; set; } = 1f;
}
