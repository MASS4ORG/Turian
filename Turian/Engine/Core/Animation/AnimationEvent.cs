namespace Turian.Engine.Core;

/// <summary>A marker of the playing clip that playback crossed.</summary>
/// <param name="Animator">The animator that raised it.</param>
/// <param name="EventId">The identity of the event.</param>
/// <param name="Asset">The authored event, or <c>null</c> for a code-only one.</param>
/// <param name="KeyId">The identity of the animation that was playing, or empty for a clip played directly.</param>
/// <param name="Time">The marker's time in seconds in the clip.</param>
[PublicAPI]
public readonly record struct AnimationEvent(
    AnimatorComponent Animator,
    Guid EventId,
    AnimationEventAsset? Asset,
    Guid KeyId,
    float Time)
{
    /// <summary>Gets whether this is a code-authored event.</summary>
    /// <typeparam name="TEvent">The event's key.</typeparam>
    /// <returns><c>true</c> when the identities match.</returns>
    public bool Is<TEvent>() where TEvent : class, IAnimationEventKey => EventId == LayerKeyIdentity<TEvent>.Id;

    /// <summary>Gets whether this is a designer-authored event.</summary>
    /// <param name="asset">The event.</param>
    /// <returns><c>true</c> when the identities match.</returns>
    public bool Is(AnimationEventAsset asset)
    {
        ArgumentNullException.ThrowIfNull(asset);
        return EventId == asset.Id;
    }
}

/// <summary>A component told about the events of the animator on its node.</summary>
public interface IAnimationEventListener
{
    /// <summary>Called after the pose is written, once for each marker crossed.</summary>
    /// <param name="e">The event.</param>
    void OnAnimationEvent(in AnimationEvent e);
}
