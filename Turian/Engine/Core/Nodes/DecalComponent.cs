namespace Turian.Engine.Core;

/// <summary>
/// Projects a decal onto the scene. The node's transform places a unit box, scaled by the node, and the material's baked
/// decal program is blended over the geometry the box covers. A material without a decal program draws nothing.
/// </summary>
[DisallowMultipleComponent]
[ComponentContextMenu("Rendering/Decal")]
[TypeId("fd755459-9e4f-4953-8d79-0671492e8955")]
public class DecalComponent : Component
{
    /// <summary>Gets or sets the decal material, whose baked decal program is drawn inside the box.</summary>
    public AssetReference<MaterialAsset>? Material { get; set; }
}
