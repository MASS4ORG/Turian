namespace Turian.Engine.Core;

/// <summary>A designer-authored identity of an animation, such as walking, that gameplay selects clips by.</summary>
[CreateAssetMenu(fileName: "AnimationKey", path: "Animation/Key")]
[TypeId("e19c92a0-89ff-466a-9497-0f46aa2ce35a")]
[PublicAPI]
public sealed class AnimationKeyAsset : EnumValueAsset;

/// <summary>A designer-authored identity of an event a clip raises, such as a footstep.</summary>
[CreateAssetMenu(fileName: "AnimationEvent", path: "Animation/Event")]
[TypeId("405b26d7-4b9d-404b-b2f2-dc197eddacf2")]
[PublicAPI]
public sealed class AnimationEventAsset : EnumValueAsset;

/// <summary>
/// Marks a class or record whose TypeId identifies a code-authored animation key. Give it the id of an
/// <see cref="AnimationKeyAsset"/> to make both name the same animation.
/// </summary>
public interface IAnimationKey;

/// <summary>
/// Marks a class or record whose TypeId identifies a code-authored animation event. Give it the id of an
/// <see cref="AnimationEventAsset"/> to make both name the same event.
/// </summary>
public interface IAnimationEventKey;
