namespace Gaya.Terminal;

/// <summary>
/// Draws box lines and block elements as rectangles filling the cell, since font glyphs leave gaps between rows.
/// </summary>
static class TerminalBoxes
{
    // Light lines, the rounded corners drawn square, then the heavy lines.
    const string Lines = "─│┌┐└┘├┤┬┴┼╭╮╰╯━┃┏┓┗┛┣┫┳┻╋";
    const int FirstHeavy = 15;

    const int Left = 1;
    const int Right = 2;
    const int Up = 4;
    const int Down = 8;

    // The arms each of the lines has, in their order.
    static ReadOnlySpan<byte> Arms =>
        [3, 12, 10, 9, 6, 5, 14, 13, 11, 7, 15, 10, 9, 6, 5, 3, 12, 10, 9, 6, 5, 14, 13, 11, 7, 15];

    public static bool Draw(Gui gui, Rect cell, char glyph, Color ink)
    {
        if (glyph is >= '▀' and <= '▐')
        {
            gui.DrawRect(Block(cell, glyph), ink);
            return true;
        }

        var index = Lines.IndexOf(glyph, StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }

        Line(gui, cell, Arms[index], MathF.Max(1f, MathF.Round(cell.W / (index >= FirstHeavy ? 4f : 8f))), ink);
        return true;
    }

    static void Line(Gui gui, Rect cell, int arms, float stroke, Color ink)
    {
        var x = MathF.Floor(cell.X + (cell.W - stroke) / 2f);
        var y = MathF.Floor(cell.Y + (cell.H - stroke) / 2f);
        if ((arms & (Left | Right)) != 0)
        {
            var from = (arms & Left) != 0 ? cell.X : x;
            var to = (arms & Right) != 0 ? cell.X + cell.W : x + stroke;
            gui.DrawRect(new Rect(from, y, to - from, stroke), ink);
        }

        if ((arms & (Up | Down)) != 0)
        {
            var from = (arms & Up) != 0 ? cell.Y : y;
            var to = (arms & Down) != 0 ? cell.Y + cell.H : y + stroke;
            gui.DrawRect(new Rect(x, from, stroke, to - from), ink);
        }
    }

    // U+2580 upper half, U+2581..2588 lower eighths, U+2589..258F left eighths, U+2590 right half.
    static Rect Block(Rect cell, char glyph)
    {
        if (glyph == '▀')
        {
            return new Rect(cell.X, cell.Y, cell.W, cell.H / 2f);
        }

        if (glyph == '▐')
        {
            return new Rect(cell.X + cell.W / 2f, cell.Y, cell.W / 2f, cell.H);
        }

        if (glyph <= '█')
        {
            var height = cell.H * (glyph - '▀') / 8f;
            return new Rect(cell.X, cell.Y + cell.H - height, cell.W, height);
        }

        return new Rect(cell.X, cell.Y, cell.W * ('▐' - glyph) / 8f, cell.H);
    }
}
