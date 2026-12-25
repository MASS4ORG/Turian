namespace Gaya.TextEditor.Lsp;

/// <summary>Converts between the protocol's positions (a zero-based line and a UTF-16 character) and offsets of an
/// <see cref="ITextBuffer"/>, using only its line lookups. A buffer's line breaks are <c>\n</c> alone and its offsets
/// count the same UTF-16 units as the protocol, so a surrogate pair is two characters on both sides.</summary>
public static class LspPositions
{
    /// <summary>The position of an offset, clamped into the buffer; an offset on a line break is the end of its
    /// line.</summary>
    public static LspPosition ToPosition(ITextBuffer buffer, int offset)
    {
        offset = Math.Clamp(offset, 0, buffer.Length);
        var line = buffer.LineOf(offset);
        return new LspPosition(line, offset - buffer.LineStart(line));
    }

    /// <summary>The offset of a position: a character past the end of its line is the end of the line's content, and a
    /// line past the end of the buffer is the end of the buffer.</summary>
    public static int ToOffset(ITextBuffer buffer, LspPosition position)
    {
        if (position.Line < 0)
        {
            return 0;
        }
        if (position.Line >= buffer.LineCount)
        {
            return buffer.Length;
        }
        return buffer.LineStart(position.Line) + Math.Clamp(position.Character, 0, buffer.LineLength(position.Line));
    }

    /// <summary>The offsets a range covers, its start first even when the range was given reversed.</summary>
    public static (int Start, int End) ToOffsets(ITextBuffer buffer, LspRange range)
    {
        var start = ToOffset(buffer, range.Start);
        var end = ToOffset(buffer, range.End);
        return start <= end ? (start, end) : (end, start);
    }

    /// <summary>Whether both ends of a range lie inside the buffer's text, which a range of an older version may
    /// not.</summary>
    public static bool Fits(ITextBuffer buffer, LspRange range) =>
        FitsPosition(buffer, range.Start) && FitsPosition(buffer, range.End);

    static bool FitsPosition(ITextBuffer buffer, LspPosition position) =>
        position.Line >= 0 && position.Line < buffer.LineCount && position.Character >= 0
        && position.Character <= buffer.LineLength(position.Line);
}
