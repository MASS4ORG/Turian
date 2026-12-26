namespace Turian.Engine.Core;

/// <summary>A designer-authored identity of a place under an animator that property tracks drive.</summary>
[CreateAssetMenu(fileName: "AnimationSlot", path: "Animation/Slot")]
[TypeId("ec43bd03-4e85-44a5-9e53-f54a4642d09c")]
[PublicAPI]
public sealed class AnimationSlotAsset : EnumValueAsset;

/// <summary>
/// Marks a class or record whose TypeId identifies a code-authored animation slot. Give it the id of an
/// <see cref="AnimationSlotAsset"/> to make both name the same slot.
/// </summary>
public interface IAnimationSlotKey;

/// <summary>Names a node under an animator, so property tracks can drive the components on it.</summary>
[ComponentContextMenu("Animation/Animation Slot")]
[TypeId("af4bc88b-e66e-485a-9031-6bbba05eca59")]
[PublicAPI]
public class AnimationSlotComponent : Component
{
    /// <summary>Gets or sets the slot this node stands for.</summary>
    public AnimationSlotAsset? Slot { get; set; }

    /// <summary>Makes a component for a code-authored slot.</summary>
    /// <typeparam name="TSlot">The slot.</typeparam>
    /// <returns>The component.</returns>
    public static AnimationSlotComponent Of<TSlot>() where TSlot : class, IAnimationSlotKey =>
        new() { Slot = new AnimationSlotAsset { Id = LayerKeyIdentity<TSlot>.Id, Name = typeof(TSlot).Name } };
}
