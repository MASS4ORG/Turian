namespace Turian.Editor.Core;

/// <summary>Fits a preview into an area without distorting it.</summary>
public static class PreviewFit
{
    /// <summary>The largest size with the content's aspect ratio that fits inside the area.</summary>
    /// <param name="areaWidth">Width of the area.</param>
    /// <param name="areaHeight">Height of the area.</param>
    /// <param name="width">Width of the content, above zero.</param>
    /// <param name="height">Height of the content, above zero.</param>
    /// <returns>The fitted width and height.</returns>
    public static (float Width, float Height) Contain(float areaWidth, float areaHeight, float width, float height)
    {
        var scale = MathF.Min(areaWidth / width, areaHeight / height);
        return (width * scale, height * scale);
    }
}
