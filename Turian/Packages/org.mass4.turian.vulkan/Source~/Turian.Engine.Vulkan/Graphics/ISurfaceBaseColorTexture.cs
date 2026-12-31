namespace Turian.Engine.Core;

/// <summary>Supplies a procedural base color texture matching a material's custom surface program.</summary>
[PublicAPI]
public interface ISurfaceBaseColorTexture
{
    /// <summary>Gets a texture owned by the material and valid for the specified renderer.</summary>
    Texture GetBaseColorTexture(Vulkan vulkan);

    /// <summary>Gets what the program samples in place of the metallic-roughness map, or null to keep it.</summary>
    Texture? GetMetallicRoughnessTexture(Vulkan vulkan) => null;

    /// <summary>Gets what the program samples in place of the normal map, or null to keep it.</summary>
    Texture? GetNormalTexture(Vulkan vulkan) => null;
}
