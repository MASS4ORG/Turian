namespace Turian.Engine.Core;

/// <summary>Point and directional light uniforms of the global UBO.</summary>
public partial class StandardRenderSystem
{
    /// <summary>Fills the UBO's light slots from <paramref name="lights"/>, clearing slots no light uses.</summary>
    /// <param name="lights">The active lights, in scene order; lights beyond the slot count are ignored.</param>
    /// <param name="ubo">The global UBO to fill.</param>
    internal static void UpdateLights(List<LightComponent> lights, GlobalUbo ubo)
    {
        // Slots are filled from scratch every frame: a slot left over from a scene with more lights
        // would keep shining, and a default point light sits on the world origin at full intensity.
        ubo.ClearLights();

        var pointIndex = 0;
        var directionalIndex = 0;
        foreach (var component in lights)
        {
            if (component.Node is not { } lightNode)
            {
                continue;
            }

            if (component.Type == LightType.Directional)
            {
                if (directionalIndex == ubo.DirectionalCount)
                {
                    continue;
                }

                ubo.SetDirectionalLight(
                    directionalIndex,
                    lightNode.GlobalTransform.Forward,
                    component.Color,
                    component.Intensity);
                ubo.SetDirectionalLightMask(directionalIndex++, component.CullingMask);
                continue;
            }

            if (pointIndex == ubo.Count)
            {
                continue;
            }

            ubo.SetPointLightPosition(pointIndex, lightNode.GlobalTransform.Position);
            ubo.SetPointLightColor(pointIndex, component.Color, component.Intensity);
            ubo.SetPointLightMask(pointIndex++, component.CullingMask);
        }
    }
}
