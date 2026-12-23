using System.Text;

namespace Gaya.Terminal;

/// <summary>
/// The selection, held by the terminal so that it follows its text through scrolling and output.
/// Positions are viewport cells.
/// </summary>
sealed unsafe partial class TerminalScreen
{
    const int OptSelection = 22;
    const int DataSelection = 31;
    const int PointViewport = 1;
    const int FormatterEmit = 1;
    const int FormatterUnwrap = 2;
    const int FormatterTrim = 3;
    const int FormatterSelection = 4;

    /// <summary>Where the running drag started, tracked by the library.</summary>
    IntPtr _anchor;

    public bool HasSelection
    {
        get
        {
            lock (_gate)
            {
                return _terminal != 0 && TryGetSelection(out _);
            }
        }
    }

    /// <summary>Drops the selection and remembers where the next drag starts.</summary>
    public void BeginSelection(int column, int row)
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            SetSelection(null);
            FreeAnchor();
            if (Native.ghostty_terminal_grid_ref_track(_terminal, ViewportPoint(column, row), out var anchor) == 0)
            {
                _anchor = anchor;
            }
        }
    }

    /// <summary>Selects from the start of the drag, or of the current selection, to a cell.</summary>
    public void ExtendSelection(int column, int row)
    {
        lock (_gate)
        {
            if (_terminal == 0 || !TryGridRef(column, row, out var end))
            {
                return;
            }

            GGridRef start = default;
            if (_anchor != 0)
            {
                if (Native.ghostty_tracked_grid_ref_snapshot(_anchor, &start) != 0)
                {
                    return;
                }
            }
            else if (TryGetSelection(out var current))
            {
                start = current.Start;
            }
            else
            {
                return;
            }

            var selection = new GSelection { Start = start, End = end };
            SetSelection(&selection);
        }
    }

    public void SelectWord(int column, int row)
    {
        lock (_gate)
        {
            if (_terminal == 0 || !TryGridRef(column, row, out var reference))
            {
                return;
            }

            var options = new GSelectWord { Size = (nuint)sizeof(GSelectWord), Ref = reference };
            GSelection selection = default;
            var found = Native.ghostty_terminal_select_word(_terminal, &options, &selection) == 0;
            FreeAnchor();
            SetSelection(found ? &selection : null);
        }
    }

    public void SelectLine(int column, int row)
    {
        lock (_gate)
        {
            if (_terminal == 0 || !TryGridRef(column, row, out var reference))
            {
                return;
            }

            var options = new GSelectLine { Size = (nuint)sizeof(GSelectLine), Ref = reference };
            GSelection selection = default;
            var found = Native.ghostty_terminal_select_line(_terminal, &options, &selection) == 0;
            FreeAnchor();
            SetSelection(found ? &selection : null);
        }
    }

    public void SelectAll()
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            GSelection selection = default;
            var found = Native.ghostty_terminal_select_all(_terminal, &selection) == 0;
            FreeAnchor();
            SetSelection(found ? &selection : null);
        }
    }

    public void ClearSelection()
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            FreeAnchor();
            SetSelection(null);
        }
    }

    /// <summary>The selected text with soft-wrapped lines joined and trailing blanks trimmed.</summary>
    public string SelectedText()
    {
        lock (_gate)
        {
            if (_terminal == 0 || !TryGetSelection(out var selection))
            {
                return "";
            }

            if (Native.ghostty_formatter_terminal_new(IntPtr.Zero, out var formatter, _terminal) != 0)
            {
                return "";
            }

            try
            {
                var plain = 0;
                byte yes = 1;
                _ = Native.ghostty_formatter_set(formatter, FormatterEmit, &plain);
                _ = Native.ghostty_formatter_set(formatter, FormatterUnwrap, &yes);
                _ = Native.ghostty_formatter_set(formatter, FormatterTrim, &yes);
                _ = Native.ghostty_formatter_set(formatter, FormatterSelection, &selection);

                _ = Native.ghostty_formatter_format_buf(formatter, null, 0, out var needed);
                if (needed == 0)
                {
                    return "";
                }

                var buffer = new byte[(int)needed];
                fixed (byte* pointer = buffer)
                {
                    return Native.ghostty_formatter_format_buf(formatter, pointer, needed, out var written) == 0
                        ? Encoding.UTF8.GetString(pointer, (int)written)
                        : "";
                }
            }
            finally
            {
                Native.ghostty_formatter_free(formatter);
            }
        }
    }

    GPoint ViewportPoint(int column, int row) => new()
    {
        Tag = PointViewport,
        X = (ushort)Math.Clamp(column, 0, _columns - 1),
        Y = (uint)Math.Clamp(row, 0, _rows - 1),
    };

    bool TryGridRef(int column, int row, out GGridRef reference)
    {
        GGridRef found = default;
        var ok = Native.ghostty_terminal_grid_ref(_terminal, ViewportPoint(column, row), &found) == 0;
        reference = found;
        return ok;
    }

    bool TryGetSelection(out GSelection selection)
    {
        GSelection found = default;
        var ok = Native.ghostty_terminal_get(_terminal, DataSelection, &found) == 0;
        selection = found;
        return ok;
    }

    void SetSelection(GSelection* selection) =>
        _ = Native.ghostty_terminal_set(_terminal, OptSelection, selection);

    void FreeAnchor()
    {
        if (_anchor == 0)
        {
            return;
        }

        Native.ghostty_tracked_grid_ref_free(_anchor);
        _anchor = 0;
    }
}
