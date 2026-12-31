namespace Turian.Engine.Core;

/// <summary>
/// Supplies a storage buffer that a material's custom surface program reads at set 1, binding 6, in its vertex and
/// fragment stages.
/// </summary>
[PublicAPI]
public interface ISurfaceVertexData
{
    /// <summary>Gets a buffer owned by the material's supplier that outlives the material, valid for the renderer.</summary>
    Buffer GetVertexData(Vulkan vulkan);
}
