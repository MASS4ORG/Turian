namespace Turian.Engine.Core;

/// <summary>A rasterized text distance field and its em-relative dimensions.</summary>
/// <param name="Width">Image width in pixels.</param>
/// <param name="Height">Image height in pixels.</param>
/// <param name="Rgba">White pixels whose alpha is the signed distance to the glyph edges.</param>
/// <param name="EmSize">The image's size in units of the font's em height.</param>
public sealed record TextDistanceField(int Width, int Height, byte[] Rgba, Vector2 EmSize);

/// <summary>Turns the text of a <see cref="WorldTextComponent"/> into an image; a brick provides the font engine.</summary>
public interface ITextRasterizer
{
    /// <summary>Draws text into a distance field.</summary>
    /// <param name="text">The text; newline separates lines.</param>
    /// <param name="fontReference">A font family, project font path or asset:// font identifier.</param>
    /// <param name="assets">Where project fonts are read from.</param>
    TextDistanceField Rasterize(string text, string fontReference, AssetDatabase assets);
}

/// <summary>Identifies the text rasterizer provided by a loaded brick.</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class TextRasterizerAttribute(Type rasterizerType) : Attribute
{
    /// <summary>The rasterizer type, with a public parameterless constructor.</summary>
    public Type RasterizerType { get; } = rasterizerType;
}

/// <summary>Finds a text rasterizer in the bricks the host has loaded.</summary>
public static class TextRasterizers
{
    /// <summary>The embedded brick that provides the engine's own rasterizer.</summary>
    public const string Brick = "org.mass4.turian.text";

    /// <summary>Returns the first declared rasterizer, or null when no text brick is loaded.</summary>
    public static ITextRasterizer? Find()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && assembly.GetCustomAttribute<TextRasterizerAttribute>() is { } attribute)
            {
                return (ITextRasterizer)Activator.CreateInstance(attribute.RasterizerType)!;
            }
        }
        return null;
    }
}
