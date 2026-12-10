using System.IO.Compression;

namespace Gaya.Plugin.Turian;

/// <summary>
/// The one place Studio adds fallback font families to a GUI. A fallback follows the UI face in the glyph chain, so
/// text the Latin face cannot draw (CJK today, language-pack fonts later) resolves to it instead of a missing-glyph box.
/// </summary>
[PublicAPI]
public sealed class StudioFonts
{
    /// <summary>The family of the embedded CJK subset; it must match <c>FontOutputs</c> in <c>tools/FontSubset</c>.</summary>
    public const string CjkFamily = "Studio CJK";

    const string CjkResource = "Gaya.Plugin.Turian.fonts.studio-cjk-ja-zh-Hans.otf.br";

    readonly Gui gui;
    readonly List<string> families;

    /// <summary>Starts from the GUI's current UI font, which must already be configured.</summary>
    /// <param name="gui">The GUI whose UI text gains fallbacks.</param>
    public StudioFonts(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        this.gui = gui;
        families = [gui.Fonts.ResolveRole(FontRole.Ui)?.FamilyName
                    ?? throw new InvalidOperationException("The GUI has no UI font to add fallbacks to.")];
    }

    /// <summary>Registers a font and puts its family after every family already in the UI chain.</summary>
    /// <param name="family">The family name; adding the same name again replaces its font without repeating it.</param>
    /// <param name="font">The font file, read from its current position and left open.</param>
    public void AddFallback(string family, Stream font)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        ArgumentNullException.ThrowIfNull(font);
        if (family.Contains('"', StringComparison.Ordinal))
        {
            throw new ArgumentException("A family name cannot contain a quote.", nameof(family));
        }

        gui.Fonts.RegisterStream(family, font);
        if (!families.Contains(family, StringComparer.OrdinalIgnoreCase))
        {
            families.Add(family);
        }

        gui.Fonts.SetRole(FontRole.Ui, string.Join(", ", families.Select(static name => $"\"{name}\"")));
    }

    /// <summary>Adds the Japanese and Simplified Chinese subset the build embeds (see <c>tools/FontSubset</c>).</summary>
    public void AddEmbeddedCjk()
    {
        using var font = ReadEmbeddedCjk();
        AddFallback(CjkFamily, font);
    }

    /// <summary>The decompressed font file of the embedded CJK subset, positioned at its start.</summary>
    internal static MemoryStream ReadEmbeddedCjk()
    {
        using var compressed = typeof(StudioFonts).Assembly.GetManifestResourceStream(CjkResource)
            ?? throw new InvalidOperationException($"Missing font resource {CjkResource}.");
        using var brotli = new BrotliStream(compressed, CompressionMode.Decompress);
        var font = new MemoryStream();
        brotli.CopyTo(font);
        font.Position = 0;
        return font;
    }
}
