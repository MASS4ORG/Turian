namespace Turian.Engine.Core;

/// <summary>
/// Reusable light behavior that can be attached to any <see cref="Node"/>.
/// </summary>
[DisallowMultipleComponent]
[ComponentContextMenu("Rendering/Light")]
[TypeId("4d08c521-7f64-5859-9b98-e8f5e418f0be")]
public class LightComponent : Component
{
    /// <summary>The rendering layers receiving illumination from this light.</summary>
    public LayerMask CullingMask { get; set; } = LayerMask.Everything;

    /// <summary>
    /// Gets or sets how the light emits. A <see cref="LightType.Directional"/> light ignores the
    /// node's position and shines along its forward axis.
    /// </summary>
    public LightType Type { get; set; } = LightType.Point;

    /// <summary>
    /// Gets or sets the intensity of the light. A point light's contribution falls off with
    /// distance squared, so a scene lit from d units away needs roughly d² here; a directional
    /// light does not attenuate, so useful values are near 1.
    /// </summary>
    public float Intensity { get; set; } = 1f;

    /// <summary>
    /// Gets or sets the color of the light as RGBA.
    /// </summary>
    [ColorUsage]
    public Vector4 Color { get; set; } = new(1f);

    /// <summary>
    /// Gets or sets the maximum illumination range of a spot light, in metres.
    /// </summary>
    [ShowIf(nameof(IsSpot)), Range(0.01f, 1000f)]
    public float Range
    {
        get;
        set => field = float.IsFinite(value) ? MathF.Max(value, 0.01f) : 10f;
    } = 10f;

    /// <summary>
    /// Gets or sets the full inner cone angle of a spot light, in degrees, within which intensity is unattenuated.
    /// </summary>
    [ShowIf(nameof(IsSpot)), Range(0f, 179f)]
    public float InnerSpotAngle
    {
        get;
        set => field = float.IsFinite(value) ? Math.Clamp(value, 0f, 179f) : 25f;
    } = 25f;

    /// <summary>
    /// Gets or sets the full outer cone angle of a spot light, in degrees, beyond which no light is emitted.
    /// </summary>
    [ShowIf(nameof(IsSpot)), Range(1f, 179f)]
    public float OuterSpotAngle
    {
        get;
        set => field = float.IsFinite(value) ? Math.Clamp(value, 1f, 179f) : 45f;
    } = 45f;

    /// <summary>Gets or sets whether the scene's geometry blocks this light.</summary>
    public bool CastShadows { get; set; } = true;

    /// <summary>Gets or sets how far, in shadow map texels, a surface is moved along its normal to avoid self-shadowing.</summary>
    public float ShadowBias { get; set; } = 1.5f;

    /// <summary>
    /// Gets or sets the size of the emitter, which softens shadow edges: a radius in metres for a point light, an
    /// angular diameter in degrees for a directional one.
    /// </summary>
    public float SourceSize { get; set; } = 0.5f;

    /// <summary>
    /// Gets or sets the pixels along a side of this light's shadow maps, within what the device supports. Point lights
    /// share one size, the largest any of them asks for, up to <see cref="ShadowResolution.High"/>.
    /// </summary>
    [ShowIf(nameof(CastShadows))]
    public ShadowResolution ShadowResolution { get; set; } = ShadowResolution.Automatic;

    /// <summary>
    /// Gets or sets how many maps a directional light splits the shadow distance into: more stay sharper near the
    /// camera and cost more to draw.
    /// </summary>
    [Range(1, 4)]
    [ShowIf(nameof(ShowsCascades))]
    public int ShadowCascades
    {
        get;
        set => field = Math.Clamp(value, 1, 4);
    } = 4;

    bool ShowsCascades => CastShadows && Type == LightType.Directional;

    bool IsSpot => Type == LightType.Spot;

    /// <summary>
    /// Creates a configured point light component.
    /// </summary>
    /// <param name="intensity">The light intensity.</param>
    /// <param name="color">The light color.</param>
    /// <returns>A configured <see cref="LightComponent"/>.</returns>
    public static LightComponent CreatePointLight(float intensity, Vector4 color)
    {
        return new LightComponent
        {
            Type = LightType.Point,
            Intensity = intensity,
            Color = color
        };
    }

    /// <summary>
    /// Creates a configured directional light, for a sun or a moon. The direction comes from the
    /// node's orientation, so rotate the node to aim it.
    /// </summary>
    /// <param name="intensity">The light intensity. Directional light does not attenuate.</param>
    /// <param name="color">The light color.</param>
    /// <returns>A configured <see cref="LightComponent"/>.</returns>
    public static LightComponent CreateDirectionalLight(float intensity, Vector4 color)
    {
        return new LightComponent
        {
            Type = LightType.Directional,
            Intensity = intensity,
            Color = color
        };
    }

    /// <summary>
    /// Creates a configured spot light component aimed along the node's forward axis.
    /// </summary>
    public static LightComponent CreateSpotLight(float intensity, Vector4 color,
        float innerSpotAngle = 25f, float outerSpotAngle = 45f, float range = 10f)
    {
        return new LightComponent
        {
            Type = LightType.Spot,
            Intensity = intensity,
            Color = color,
            InnerSpotAngle = innerSpotAngle,
            OuterSpotAngle = outerSpotAngle,
            Range = range,
        };
    }
}
