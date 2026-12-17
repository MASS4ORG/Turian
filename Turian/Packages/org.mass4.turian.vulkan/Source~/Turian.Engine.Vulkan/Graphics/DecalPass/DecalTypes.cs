namespace Turian.Engine.Core;

/// <summary>
/// The render target a decal pass draws into: the single-sample colour the decals blend into, and the multisampled depth
/// the scene rendered into. The colour stays in <see cref="ColorLayout"/> before and after the pass.
/// </summary>
/// <param name="Color">The colour view the decals blend into.</param>
/// <param name="ColorFormat">The format of <paramref name="Color"/>.</param>
/// <param name="ColorLayout">The layout the colour is in before and after the pass.</param>
/// <param name="Extent">The size of the target.</param>
/// <param name="DepthView">The depth view the scene rendered into, in <see cref="ImageLayout.DepthStencilAttachmentOptimal"/>.</param>
/// <param name="DepthFormat">The format of <paramref name="DepthView"/>.</param>
/// <param name="Samples">The sample count of <paramref name="DepthView"/>.</param>
/// <param name="Slot">The frame slot whose resolved depth and buffers the pass uses; below the pass's slot count.</param>
readonly record struct DecalTarget(
    ImageView Color,
    Format ColorFormat,
    ImageLayout ColorLayout,
    Extent2D Extent,
    ImageView DepthView,
    Format DepthFormat,
    SampleCountFlags Samples,
    int Slot);

/// <summary>One decal to draw: its material, which carries the decal program, and the node's world matrix.</summary>
/// <param name="Material">The decal material, with a baked decal program.</param>
/// <param name="World">The node's world matrix, which places and scales the unit box.</param>
readonly record struct DecalDraw(MaterialResource Material, Matrix4x4 World);
