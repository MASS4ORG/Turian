using System.Globalization;
using System.Numerics;

namespace Gaya.Terminal;

/// <summary>Draws a frame on a fixed grid, column by column so a fallback glyph cannot shift its neighbors.</summary>
static class TerminalPainter
{
    public static void Paint(Gui gui, TerminalFrame frame, Vector2 origin, ConsoleMetrics metrics)
    {
        var foreground = TerminalTheme.ToColor(frame.Foreground);
        var background = TerminalTheme.ToColor(frame.Background);
        var selection = ThemeTokens.Current.Selection;
        for (var y = 0; y < frame.Rows.Length; y++)
        {
            var row = frame.Rows[y];
            var top = origin.Y + y * metrics.RowHeight;
            foreach (var run in row.Runs)
            {
                var (_, back) = Colors(run.Foreground, run.Background, run.Style, foreground, background);
                if (back is { } fill)
                {
                    Fill(gui, metrics, origin.X, top, run.Column, run.Columns, fill);
                }
            }

            if (row.Selection is { } selected)
            {
                Fill(gui, metrics, origin.X, top, selected.Start, selected.End - selected.Start + 1, selection);
            }

            foreach (var run in row.Runs)
            {
                var (ink, _) = Colors(run.Foreground, run.Background, run.Style, foreground, background);
                Run(gui, metrics, run, new Vector2(origin.X, top), ink);
            }
        }
    }

    /// <summary>The cursor: a block with the glyph under it, a bar, an underline, or hollow when unfocused.</summary>
    public static void Cursor(Gui gui, TerminalFrame frame, Vector2 origin, ConsoleMetrics metrics, bool focused)
    {
        var cursor = frame.Cursor;
        if (!cursor.Visible || cursor.Y >= frame.Rows.Length)
        {
            return;
        }

        var run = frame.Rows[cursor.Y].Runs.FirstOrDefault(
            found => cursor.X >= found.Column && cursor.X < found.Column + found.Columns);
        var (column, width) = Span(run, cursor.X);
        var color = TerminalTheme.ToColor(frame.CursorColor ?? TerminalTheme.Colors().Cursor);
        var rect = new Rect(origin.X + column * metrics.CellWidth, origin.Y + cursor.Y * metrics.RowHeight,
            metrics.CellWidth * width, metrics.RowHeight);
        if (focused && cursor.Style == TerminalCursorStyle.Block)
        {
            Block(gui, frame, metrics, run, column, rect, color);
        }
        else
        {
            Shape(gui, focused ? cursor.Style : TerminalCursorStyle.HollowBlock, rect, color);
        }
    }

    // A cursor on either half of a wide character covers both.
    static (int Column, int Width) Span(TerminalRun? run, int column) =>
        run is { Columns: 2 } && Elements(run.Text) == 1 ? (run.Column, 2) : (column, 1);

    // The glyph under a block cursor is drawn again in the background's color.
    static void Block(
        Gui gui, TerminalFrame frame, ConsoleMetrics metrics, TerminalRun? run, int column, Rect rect, Color color)
    {
        gui.DrawRect(rect, color);
        var text = Glyph(run, column);
        if (text.Length > 0)
        {
            Text(gui, metrics, text, run!.Style, new Vector2(rect.X, rect.Y),
                TerminalTheme.ToColor(frame.Background));
        }
    }

    static void Shape(Gui gui, TerminalCursorStyle style, Rect rect, Color color)
    {
        var stroke = MathF.Max(1f, ThemeTokens.Current.FocusRingWidth);
        if (style == TerminalCursorStyle.Bar)
        {
            gui.DrawRect(new Rect(rect.X, rect.Y, stroke, rect.H), color);
        }
        else if (style == TerminalCursorStyle.Underline)
        {
            gui.DrawRect(new Rect(rect.X, rect.Y + rect.H - stroke, rect.W, stroke), color);
        }
        else
        {
            gui.DrawRectBorder(rect, color);
        }
    }

    static int Elements(string text) => new StringInfo(text).LengthInTextElements;

    // The text of the cell at a column of a run.
    static string Glyph(TerminalRun? run, int column)
    {
        if (run is null)
        {
            return "";
        }

        if (run.Column == column && Elements(run.Text) == 1)
        {
            return run.Text;
        }

        var elements = StringInfo.GetTextElementEnumerator(run.Text);
        for (var index = run.Column; elements.MoveNext(); index++)
        {
            if (index == column)
            {
                return elements.GetTextElement();
            }
        }

        return "";
    }

    static (Color Ink, Color? Back) Colors(
        Rgb? foreground, Rgb? background, TerminalStyle style, Color ink, Color behind)
    {
        var text = foreground is { } named ? TerminalTheme.ToColor(named) : ink;
        Color? back = background is { } fill ? TerminalTheme.ToColor(fill) : null;
        if (style.HasFlag(TerminalStyle.Inverse))
        {
            (text, back) = (back ?? behind, text);
        }

        if (style.HasFlag(TerminalStyle.Faint))
        {
            var under = back ?? behind;
            text = Color.FromArgb(255, (text.R + under.R) / 2, (text.G + under.G) / 2, (text.B + under.B) / 2);
        }

        return (text, back);
    }

    static void Run(Gui gui, ConsoleMetrics metrics, TerminalRun run, Vector2 origin, Color ink)
    {
        var x = origin.X + run.Column * metrics.CellWidth;
        if (!run.Style.HasFlag(TerminalStyle.Invisible) && !string.IsNullOrWhiteSpace(run.Text))
        {
            // ASCII is one column a character and drawn at once.
            if (run.Text.AsSpan().IndexOfAnyExceptInRange(' ', '~') < 0)
            {
                Text(gui, metrics, run.Text, run.Style, new Vector2(x, origin.Y), ink);
            }
            else
            {
                var elements = StringInfo.GetTextElementEnumerator(run.Text);
                for (var column = 0; elements.MoveNext(); column++)
                {
                    Text(gui, metrics, elements.GetTextElement(), run.Style,
                        new Vector2(x + column * metrics.CellWidth, origin.Y), ink);
                }
            }
        }

        var width = run.Columns * metrics.CellWidth;
        if (run.Style.HasFlag(TerminalStyle.Underline))
        {
            gui.DrawRect(new Rect(x, origin.Y + metrics.RowHeight - 2f, width, 1f), ink);
        }

        if (run.Style.HasFlag(TerminalStyle.Strike))
        {
            gui.DrawRect(new Rect(x, origin.Y + metrics.RowHeight / 2f, width, 1f), ink);
        }
    }

    static void Text(Gui gui, ConsoleMetrics metrics, string text, TerminalStyle style, Vector2 at, Color ink)
    {
        if (string.IsNullOrWhiteSpace(text)
            || (text.Length == 1
                && TerminalBoxes.Draw(gui, new Rect(at.X, at.Y, metrics.CellWidth, metrics.RowHeight), text[0], ink)))
        {
            return;
        }

        var bold = style.HasFlag(TerminalStyle.Bold);
        var italic = style.HasFlag(TerminalStyle.Italic);
        var font = metrics.Font;
        if (bold || italic)
        {
            var weight = bold ? 700 : 400;
            font = gui.Fonts.ResolveRole(FontRole.Code, metrics.FontSize, weight, italic)
                ?? gui.Fonts.Resolve("monospace", metrics.FontSize, weight, italic) ?? font;
        }

        var layout = gui.LayoutPlainText(text, 0, metrics.FontSize, font);
        gui.DrawTextLayout(layout, new Vector2(at.X, at.Y + (metrics.RowHeight - layout.Height) / 2f), ink);
    }

    static void Fill(Gui gui, ConsoleMetrics metrics, float left, float top, int column, int columns, Color color) =>
        gui.DrawRect(new Rect(left + column * metrics.CellWidth, top, columns * metrics.CellWidth, metrics.RowHeight),
            color);
}
