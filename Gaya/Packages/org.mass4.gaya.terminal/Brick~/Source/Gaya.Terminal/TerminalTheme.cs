namespace Gaya.Terminal;

/// <summary>The terminal colors of the current theme.</summary>
static class TerminalTheme
{
    public static TerminalColors Colors()
    {
        var theme = ThemeTokens.Current;
        var palette = new Rgb[16];
        for (byte i = 0; i < palette.Length; i++)
        {
            palette[i] = ToRgb(ConsolePalette.Resolve(ConsoleInk.Palette(i), theme.Ink));
        }

        return new TerminalColors(ToRgb(theme.Ink), ToRgb(theme.Panel), ToRgb(theme.Ink), palette);
    }

    public static Color ToColor(Rgb color) => Color.FromArgb(255, color.R, color.G, color.B);

    static Rgb ToRgb(Color color) => new(color.R, color.G, color.B);
}
