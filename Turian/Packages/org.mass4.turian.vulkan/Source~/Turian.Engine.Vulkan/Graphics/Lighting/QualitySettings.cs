namespace Turian.Engine.Core;

/// <summary>The graphics settings one frame renders with, after the platform's limits.</summary>
readonly record struct QualitySettings(
    RenderQuality Shadows,
    RenderQuality AmbientOcclusion,
    RenderQuality Reflections,
    RenderQuality GlobalIllumination,
    Tonemapper Tonemapper,
    float Exposure,
    float ShadowDistance)
{
    static readonly GraphicsSettings Defaults = new();

    // Phones throttle long before they run out of features, so every quality stops at Low there.
    static readonly RenderQuality Highest = OperatingSystem.IsAndroid() ? RenderQuality.Low : RenderQuality.High;

    /// <summary>Resolves the project's settings, or the defaults when there are none.</summary>
    public static QualitySettings From(GraphicsSettings? settings)
    {
        var source = settings ?? Defaults;
        return new QualitySettings(Cap(source.ShadowQuality), Cap(source.AmbientOcclusion),
            Cap(source.ScreenSpaceReflections), Cap(source.GlobalIllumination), source.Tonemapper, source.Exposure,
            source.ShadowDistance);
    }

    static RenderQuality Cap(RenderQuality quality) => quality > Highest ? Highest : quality;
}
