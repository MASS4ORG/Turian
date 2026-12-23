namespace Gaya.Sdk;

/// <summary>The attributes a terminal can give a run of characters.</summary>
[Flags]
public enum ConsoleStyle : byte
{
    /// <summary>Plain text.</summary>
    None = 0,
    /// <summary>Heavier weight.</summary>
    Bold = 1,
    /// <summary>Ink blended towards the background.</summary>
    Faint = 2,
    /// <summary>Slanted.</summary>
    Italic = 4,
    /// <summary>A line under the text.</summary>
    Underline = 8,
    /// <summary>A line through the text.</summary>
    Strikethrough = 16,
    /// <summary>Reverse video: the painter swaps foreground and background, theme defaults included.</summary>
    Inverse = 32,
}

/// <summary>
/// A terminal color as the program named it, resolved against the theme only when painted. The default value means
/// "the theme's default".
/// </summary>
public readonly record struct ConsoleInk
{
    const uint PaletteKind = 1u << 24;
    const uint RgbKind = 2u << 24;

    readonly uint value;

    ConsoleInk(uint value) => this.value = value;

    /// <summary>Whether no color was named.</summary>
    public bool IsDefault => value == 0;

    /// <summary>The index in the 256 color palette, or null for any other color.</summary>
    public byte? Index => (value & 0xFF000000) == PaletteKind ? (byte)value : null;

    /// <summary>The direct color, or null for any other color.</summary>
    public (byte R, byte G, byte B)? Channels =>
        (value & 0xFF000000) == RgbKind ? ((byte)(value >> 16), (byte)(value >> 8), (byte)value) : null;

    /// <summary>A color of the 256 color palette.</summary>
    /// <param name="index">The palette index.</param>
    /// <returns>The color.</returns>
    public static ConsoleInk Palette(byte index) => new(PaletteKind | index);

    /// <summary>A direct 24 bit color.</summary>
    /// <param name="r">Red.</param>
    /// <param name="g">Green.</param>
    /// <param name="b">Blue.</param>
    /// <returns>The color.</returns>
    public static ConsoleInk Rgb(byte r, byte g, byte b) => new(RgbKind | (uint)(r << 16 | g << 8 | b));
}

/// <summary>A styled range of a console line.</summary>
/// <param name="Start">Index of the first character.</param>
/// <param name="Length">Number of characters.</param>
/// <param name="Foreground">The text color.</param>
/// <param name="Background">The color behind the text.</param>
/// <param name="Style">The attributes.</param>
public readonly record struct ConsoleSpan(int Start, int Length, ConsoleInk Foreground, ConsoleInk Background,
    ConsoleStyle Style);

/// <summary>A clickable place named in a console line: a file, a folder or a web address.</summary>
/// <param name="Start">Index of the first character of the link in the line.</param>
/// <param name="Length">Number of characters the link covers.</param>
/// <param name="Target">An absolute file or folder path, or an absolute URL.</param>
/// <param name="Line">The 1-based line, or 0 when none is named.</param>
/// <param name="Column">The 1-based column, or 0 when none is named.</param>
public sealed record ConsoleLink(int Start, int Length, string Target, int Line, int Column)
{
    /// <summary>Whether the target is a web address rather than a path.</summary>
    public bool IsUrl => Target.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || Target.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
}

/// <summary>One display line: its text without escapes, its styled ranges and the places it points at.</summary>
/// <param name="Text">The text.</param>
/// <param name="Spans">The styled ranges, ordered and not overlapping; unstyled text has none.</param>
/// <param name="Links">The links, ordered and not overlapping.</param>
public sealed record ConsoleLine(string Text, IReadOnlyList<ConsoleSpan> Spans, IReadOnlyList<ConsoleLink> Links);
