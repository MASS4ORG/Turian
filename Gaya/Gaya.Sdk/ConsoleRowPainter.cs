using System.Numerics;

namespace Gaya.Sdk;

/// <summary>Turns terminal colors into the theme's colors.</summary>
public static class ConsolePalette
{
    // Used for the entries a theme does not define.
    static readonly int[] Fallback =
    [
        0x3B3B3B, 0xCD5C5C, 0x6FBF73, 0xD7B65C, 0x5C8FD6, 0xB672C2, 0x4FB3BF, 0xC8C8C8,
        0x767676, 0xF07878, 0x8FD694, 0xF2D479, 0x7FAEF0, 0xD292DE, 0x72D0DB, 0xF2F2F2,
    ];

    static readonly byte[] CubeLevels = [0, 95, 135, 175, 215, 255];

    /// <summary>The color to paint a terminal color with.</summary>
    /// <param name="ink">The color the program named.</param>
    /// <param name="fallback">Returned when it named none.</param>
    /// <returns>The theme's color for the first sixteen, else the standard xterm color.</returns>
    public static Color Resolve(ConsoleInk ink, Color fallback)
    {
        if (ink.Channels is var (r, g, b))
        {
            return Color.FromArgb(255, r, g, b);
        }

        if (ink.Index is not { } index)
        {
            return fallback;
        }

        if (index < 16)
        {
            var theme = ThemeTokens.Current.Ansi;
            return index < theme.Count && !theme[index].IsEmpty
                ? theme[index]
                : Color.FromArgb(255, Color.FromArgb(Fallback[index]));
        }

        if (index < 232)
        {
            var cube = index - 16;
            return Color.FromArgb(255, CubeLevels[cube / 36], CubeLevels[cube / 6 % 6], CubeLevels[cube % 6]);
        }

        var gray = 8 + (index - 232) * 10;
        return Color.FromArgb(255, gray, gray, gray);
    }
}

/// <summary>The size of the monospaced grid console text is drawn in.</summary>
/// <param name="CellWidth">Width of one column.</param>
/// <param name="RowHeight">Height of one line.</param>
/// <param name="FontSize">Logical font size.</param>
/// <param name="Font">The regular face, owned by the font registry or shared; never dispose it.</param>
public readonly record struct ConsoleMetrics(float CellWidth, float RowHeight, float FontSize, Font Font)
{
    static Font? shared;

    /// <summary>Measures the grid of the code font; call inside a node.</summary>
    /// <param name="gui">The GUI context.</param>
    /// <param name="size">Logical font size, with the user's text scale already applied.</param>
    /// <returns>The metrics.</returns>
    public static ConsoleMetrics From(Gui gui, float size)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var font = Face(gui, size, 400) ?? (shared ??= Font.FromFamilyName("monospace"));
        var probe = gui.LayoutPlainText("0000000000", 0, size, font);
        var height = MathF.Max(probe.Height, ThemeTokens.Current.Scale(size * 1.3f));
        return new ConsoleMetrics(probe.Width / 10f, height, size, font);
    }

    // The registry caches what it resolves, so asking every frame creates nothing.
    internal static Font? Face(Gui gui, float size, int weight) =>
        gui.Fonts.ResolveRole(FontRole.Code, size, weight) ?? gui.Fonts.Resolve("monospace", size, weight);
}

/// <summary>Draws console lines column by column, so they stay aligned whatever font a glyph comes from.</summary>
public static class ConsoleRowPainter
{
    /// <summary>The columns of a line that are drawn; the rest is only selectable and copyable.</summary>
    public const int MaxColumns = 4096;

    /// <summary>Draws one line into the current node; only the render pass draws.</summary>
    /// <param name="gui">The GUI context.</param>
    /// <param name="line">The line.</param>
    /// <param name="origin">Top-left of the row.</param>
    /// <param name="metrics">The grid.</param>
    /// <param name="ink">The color of text the line gives none.</param>
    /// <param name="hot">The link under the pointer, or null.</param>
    /// <param name="selection">The selected columns, or null; an end past the text marks a selected line break.</param>
    public static void Paint(Gui gui, ConsoleLine line, Vector2 origin, ConsoleMetrics metrics, Color ink,
        ConsoleLink? hot, (int Start, int End)? selection)
    {
        ArgumentNullException.ThrowIfNull(gui);
        ArgumentNullException.ThrowIfNull(line);
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        var length = Math.Min(line.Text.Length, MaxColumns);
        Backgrounds(gui, line, origin, metrics, ink, length);
        if (selection is var (from, to) && to > from)
        {
            Fill(gui, origin, metrics, from, to, ThemeTokens.Current.Selection);
        }

        var spanIndex = 0;
        var linkIndex = 0;
        for (var start = 0; start < length;)
        {
            var (span, spanEnd) = SpanAt(line.Spans, ref spanIndex, start, length);
            var (link, linkEnd) = LinkAt(line.Links, ref linkIndex, start, length);
            var end = Math.Min(spanEnd, linkEnd);
            end = start + RunLength(line.Text.AsSpan(start, end - start));
            Run(gui, line.Text, start, end, origin, metrics, span, ink, link, link is not null && link == hot);
            start = end;
        }
    }

    static void Backgrounds(Gui gui, ConsoleLine line, Vector2 origin, ConsoleMetrics metrics, Color ink, int length)
    {
        foreach (var span in line.Spans)
        {
            var (_, background) = Colors(span, ink);
            if (background is { } fill && span.Start < length)
            {
                Fill(gui, origin, metrics, span.Start, Math.Min(span.Start + span.Length, length), fill);
            }
        }
    }

    // The span covering a column, default when none does, and the column where that changes.
    static (ConsoleSpan Span, int End) SpanAt(IReadOnlyList<ConsoleSpan> spans, ref int index, int column, int length)
    {
        while (index < spans.Count && spans[index].Start + spans[index].Length <= column)
        {
            index++;
        }

        if (index == spans.Count)
        {
            return (default, length);
        }

        var next = spans[index];
        return next.Start <= column
            ? (next, Math.Min(length, next.Start + next.Length))
            : (default, Math.Min(length, next.Start));
    }

    static (ConsoleLink? Link, int End) LinkAt(IReadOnlyList<ConsoleLink> links, ref int index, int column, int length)
    {
        while (index < links.Count && links[index].Start + links[index].Length <= column)
        {
            index++;
        }

        if (index == links.Count)
        {
            return (null, length);
        }

        var next = links[index];
        return next.Start <= column
            ? (next, Math.Min(length, next.Start + next.Length))
            : (null, Math.Min(length, next.Start));
    }

    // ASCII runs are drawn together; any other character alone, so a fallback glyph cannot shift its neighbors.
    static int RunLength(ReadOnlySpan<char> text)
    {
        var other = text.IndexOfAnyExceptInRange(' ', '~');
        if (other < 0)
        {
            return text.Length;
        }

        if (other > 0)
        {
            return other;
        }

        return text.Length > 1 && char.IsSurrogatePair(text[0], text[1]) ? 2 : 1;
    }

    static void Run(Gui gui, string text, int start, int end, Vector2 origin, ConsoleMetrics metrics, ConsoleSpan span,
        Color ink, ConsoleLink? link, bool hot)
    {
        var theme = ThemeTokens.Current;
        var (color, _) = Colors(span, ink);
        if (link is not null && span.Foreground.IsDefault)
        {
            color = hot ? theme.AccentHover : theme.Link;
        }

        var x = origin.X + start * metrics.CellWidth;
        var font = span.Style.HasFlag(ConsoleStyle.Bold)
            ? ConsoleMetrics.Face(gui, metrics.FontSize, 700) ?? metrics.Font
            : metrics.Font;
        if (!text.AsSpan(start, end - start).IsWhiteSpace())
        {
            var layout = gui.LayoutPlainText(text.AsSpan(start, end - start), 0, metrics.FontSize, font);
            gui.DrawTextLayout(layout, new Vector2(x, origin.Y + (metrics.RowHeight - layout.Height) / 2f), color);
        }

        var line = new Rect(x, origin.Y, (end - start) * metrics.CellWidth, metrics.RowHeight);
        Decorate(gui, line, span.Style, link is not null, color);
    }

    static void Decorate(Gui gui, Rect cells, ConsoleStyle style, bool linked, Color color)
    {
        if (linked || style.HasFlag(ConsoleStyle.Underline))
        {
            gui.DrawRect(new Rect(cells.X, cells.Y + cells.H - 2f, cells.W, 1f), color);
        }

        if (style.HasFlag(ConsoleStyle.Strikethrough))
        {
            gui.DrawRect(new Rect(cells.X, cells.Y + cells.H / 2f, cells.W, 1f), color);
        }
    }

    static (Color Foreground, Color? Background) Colors(ConsoleSpan span, Color ink)
    {
        var panel = ThemeTokens.Current.Panel;
        var foreground = ConsolePalette.Resolve(span.Foreground, ink);
        Color? background = span.Background.IsDefault ? null : ConsolePalette.Resolve(span.Background, panel);
        if (span.Style.HasFlag(ConsoleStyle.Inverse))
        {
            (foreground, background) = (background ?? panel, foreground);
        }

        if (span.Style.HasFlag(ConsoleStyle.Faint))
        {
            var behind = background ?? panel;
            foreground = Color.FromArgb(foreground.A, (foreground.R + behind.R) / 2, (foreground.G + behind.G) / 2,
                (foreground.B + behind.B) / 2);
        }

        return (foreground, background);
    }

    static void Fill(Gui gui, Vector2 origin, ConsoleMetrics metrics, int from, int to, Color color) =>
        gui.DrawRect(new Rect(origin.X + from * metrics.CellWidth, origin.Y, (to - from) * metrics.CellWidth,
            metrics.RowHeight), color);
}
