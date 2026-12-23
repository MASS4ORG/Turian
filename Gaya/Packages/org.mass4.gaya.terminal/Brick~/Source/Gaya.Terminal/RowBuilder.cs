using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Gaya.Terminal;

/// <summary>Merges the cells of one row into runs; a wide character keeps a run of its own.</summary>
sealed class RowBuilder
{
    readonly List<TerminalRun> _runs = [];
    readonly StringBuilder _row = new();
    readonly StringBuilder _run = new();
    TerminalRun? _open;

    /// <summary>Row text length and run count up to the last cell worth drawing.</summary>
    int _length;

    int _runCount;
    int _runLength;
    int _runColumns;

    /// <summary>The column after the last cell added.</summary>
    int _end;

    public void Add(
        int column, int columns, string text, Rgb? foreground, Rgb? background, TerminalStyle style, string? link)
    {
        if (!Continues(columns, foreground, background, style, link))
        {
            Close();
            _open = new TerminalRun(column, columns, "", foreground, background, style, link);
        }

        _end = column + columns;
        _run.Append(text);
        _row.Append(text);

        if (text == " " && !Decorated(background, style, link))
        {
            return;
        }

        _length = _row.Length;
        _runCount = _runs.Count + 1;
        _runLength = _run.Length;
        _runColumns = column + columns - _open.Column;
    }

    [MemberNotNullWhen(true, nameof(_open))]
    bool Continues(int columns, Rgb? foreground, Rgb? background, TerminalStyle style, string? link) =>
        columns == 1 && _open is { Columns: 1 } open
        && open == open with { Foreground = foreground, Background = background, Style = style, Link = link };

    // A blank cell still shows when something is painted on it.
    static bool Decorated(Rgb? background, TerminalStyle style, string? link) => background is not null
        || link is not null
        || (style & (TerminalStyle.Underline | TerminalStyle.Strike | TerminalStyle.Inverse)) != 0;

    public TerminalRow Build(TerminalSpan? selection)
    {
        Close();
        if (_runs.Count > _runCount)
        {
            _runs.RemoveRange(_runCount, _runs.Count - _runCount);
        }

        if (_runCount > 0)
        {
            var last = _runs[^1];
            _runs[^1] = last with { Text = last.Text[.._runLength], Columns = _runColumns };
        }

        return new TerminalRow(_row.ToString(0, _length), [.. _runs], selection);
    }

    void Close()
    {
        if (_open is null)
        {
            return;
        }

        _runs.Add(_open with { Text = _run.ToString(), Columns = _end - _open.Column });
        _run.Clear();
        _open = null;
    }
}
