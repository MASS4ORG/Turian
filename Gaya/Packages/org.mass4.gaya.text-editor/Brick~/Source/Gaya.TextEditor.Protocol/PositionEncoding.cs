namespace Gaya.TextEditor.Protocol;

/// <summary>Converts between the protocol's positions (a zero-based line and a UTF-16 character) and absolute offsets into a string,
/// which counts the same UTF-16 units. A line ends at <c>\n</c>, <c>\r\n</c> or a lone <c>\r</c>; as the protocol says, a character
/// past the end of a line means the end of its content, and a line past the end means the end of the text.</summary>
public static class PositionEncoding
{
    /// <summary>The offset where each line starts: the first is 0, and each next one follows a line break.</summary>
    public static int[] LineStarts(string text)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n' || (text[i] == '\r' && (i + 1 >= text.Length || text[i + 1] != '\n')))
            {
                starts.Add(i + 1);
            }
            else if (text[i] == '\r')
            {
                i++;
                starts.Add(i + 1);
            }
        }
        return [.. starts];
    }

    /// <summary>The offset of a position, clamped into the text; scans the text for its line starts.</summary>
    public static int ToOffset(string text, LspPosition position) => ToOffset(text, LineStarts(text), position);

    /// <summary>The offset of a position, clamped into the text, given the text's <see cref="LineStarts"/>.</summary>
    public static int ToOffset(string text, ReadOnlySpan<int> lineStarts, LspPosition position)
    {
        if (position.Line >= lineStarts.Length)
        {
            return text.Length;
        }
        var line = Math.Max(position.Line, 0);
        var start = lineStarts[line];
        return start + Math.Clamp(position.Character, 0, ContentLength(text, lineStarts, line));
    }

    /// <summary>The position of an offset, clamped into the text; scans the text for its line starts.</summary>
    public static LspPosition ToPosition(string text, int offset) => ToPosition(text, LineStarts(text), offset);

    /// <summary>The position of an offset, clamped into the text, given the text's <see cref="LineStarts"/>; an offset inside a line
    /// break is the end of the line's content.</summary>
    public static LspPosition ToPosition(string text, ReadOnlySpan<int> lineStarts, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var line = lineStarts.BinarySearch(offset);
        if (line < 0)
        {
            line = ~line - 1;
        }
        return new LspPosition(line, Math.Min(offset - lineStarts[line], ContentLength(text, lineStarts, line)));
    }

    /// <summary>The offsets a range covers, its start and its end, in order even when the range was given reversed.</summary>
    public static (int Start, int End) ToOffsets(string text, ReadOnlySpan<int> lineStarts, LspRange range)
    {
        var start = ToOffset(text, lineStarts, range.Start);
        var end = ToOffset(text, lineStarts, range.End);
        return start <= end ? (start, end) : (end, start);
    }

    /// <summary>How many characters a line holds without its line break.</summary>
    static int ContentLength(string text, ReadOnlySpan<int> lineStarts, int line)
    {
        var start = lineStarts[line];
        if (line + 1 >= lineStarts.Length)
        {
            return text.Length - start;
        }
        var next = lineStarts[line + 1];
        var breakLength = next - 2 >= start && text[next - 2] == '\r' && text[next - 1] == '\n' ? 2 : 1;
        return next - start - breakLength;
    }
}
