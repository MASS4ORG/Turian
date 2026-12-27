namespace Turian.Engine.Core;

/// <summary>Point and directional light uniforms of the global UBO.</summary>
public partial class StandardRenderSystem
{
    /// <summary>Fills the UBO's light slots from <paramref name="lights"/>, clearing slots no light uses.</summary>
    /// <param name="lights">The active lights, in scene order; lights beyond the slot count are ignored.</param>
    /// <param name="ubo">The global UBO to fill.</param>
    internal static void UpdateLights(IReadOnlyList<LightComponent> lights, GlobalUbo ubo)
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

            if (component.Type != LightType.Point || pointIndex == ubo.Count)
            {
                continue;
            }

            ubo.SetPointLightPosition(pointIndex, lightNode.GlobalTransform.Position);
            ubo.SetPointLightColor(pointIndex, component.Color, component.Intensity);
            ubo.SetPointLightMask(pointIndex++, component.CullingMask);
        }
    }

    /// <summary>Fills the lighting UBO's spot light slots from <paramref name="lights"/>.</summary>
    internal static void UpdateSpotLights(IReadOnlyList<LightComponent> lights, ref LightingUbo block)
    {
        var spotIndex = 0;
        foreach (var component in lights)
        {
            if (component.Type != LightType.Spot || component.Node is not { } lightNode)
            {
                continue;
            }

            if (spotIndex == LightingUbo.MaxSpotLights)
            {
                break;
            }

            var position = lightNode.GlobalTransform.Position;
            var forward = lightNode.GlobalTransform.Forward;
            var direction = forward.LengthSquared() > 1e-8f ? Vector3.Normalize(forward) : Vector3.UnitZ;
            var outer = Math.Clamp(component.OuterSpotAngle, 1f, 179f);
            var inner = Math.Clamp(component.InnerSpotAngle, 0f, outer);
            const float DegToHalfRad = MathF.PI / 360f;
            block.Spots[spotIndex++] = new SpotLightData
            {
                Position = new Vector4(position.X, position.Y, position.Z,
                    BitConverter.UInt32BitsToSingle(component.CullingMask.Value)),
                Direction = new Vector4(direction.X, direction.Y, direction.Z, MathF.Max(component.Range, 0.01f)),
                Color = new Vector4(component.Color.X, component.Color.Y, component.Color.Z, component.Intensity),
                Angles = new Vector4(MathF.Cos(inner * DegToHalfRad), MathF.Cos(outer * DegToHalfRad), 0f, 0f),
            };
        }
    }
}
