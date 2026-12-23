namespace Gaya.TextEditor;

/// <summary>Finds out how a text is indented, and indents it in another style.</summary>
static class Indentation
{
    const int LinesRead = 2_000;
    const int WidestStep = 8;

    /// <summary>
    /// How most indented lines of a text start: with tabs or spaces, and the number of spaces of one level. A part the
    /// text does not tell is null.
    /// </summary>
    public static (bool? Spaces, int? Size) Of(string text)
    {
        var steps = new int[WidestStep + 1];
        var (tabbed, spaced, previous, read) = (0, 0, 0, 0);
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            if (++read > LinesRead)
            {
                break;
            }

            // A line of a block comment starts one column further than the code.
            var content = line.TrimStart();
            if (content.IsEmpty || content[0] == '*')
            {
                continue;
            }

            var width = line.Length - content.Length;
            if (line[0] == '\t')
            {
                tabbed++;
                continue;
            }

            spaced += width > 1 ? 1 : 0;
            var step = Math.Abs(width - previous);
            previous = width;
            if (step is > 0 and <= WidestStep && step % 2 == 0)
            {
                steps[step]++;
            }
        }

        if (tabbed + spaced == 0)
        {
            return (null, null);
        }

        var most = steps.Max();
        return tabbed >= spaced ? (false, null) : (true, most > 0 ? Array.IndexOf(steps, most) : null);
    }

    /// <summary>The edits that write the indentation of every line in a style, each line keeping its column.</summary>
    public static IReadOnlyList<TextEdit> Convert(ITextBuffer buffer, TextEditorSettings style)
    {
        List<TextEdit> edits = [];
        for (var index = 0; index < buffer.LineCount; index++)
        {
            var line = buffer.Line(index);
            var (length, column) = (0, 0);
            for (; length < line.Length && line[length] is ' ' or '\t'; length++)
            {
                column += line[length] == '\t' ? style.TabSize - (column % style.TabSize) : 1;
            }

            var wanted = style.InsertSpaces
                ? new string(' ', column)
                : new string('\t', column / style.TabSize) + new string(' ', column % style.TabSize);
            if (!line.AsSpan(0, length).SequenceEqual(wanted))
            {
                edits.Add(new TextEdit(buffer.LineStart(index), length, wanted));
            }
        }

        return edits;
    }
}
