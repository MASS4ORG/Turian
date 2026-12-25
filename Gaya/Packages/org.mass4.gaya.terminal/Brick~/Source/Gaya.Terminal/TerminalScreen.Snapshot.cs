using System.Text;

namespace Gaya.Terminal;

/// <summary>Copies the visible rows out of the render state, rebuilding only the ones that changed.</summary>
sealed unsafe partial class TerminalScreen
{
    const int RenderDirty = 3;
    const int RenderRowIterator = 4;
    const int RenderBackground = 5;
    const int RenderForeground = 6;
    const int RenderCursorColor = 7;
    const int RenderCursorColorSet = 8;
    const int RenderCursor = 18;
    const int RowDirty = 1;
    const int RowRaw = 2;
    const int RowCells = 3;
    const int RowSelection = 4;
    const int CellRaw = 1;
    const int CellStyle = 2;
    const int CellBackground = 5;
    const int CellForeground = 6;
    const int CellHasStyling = 8;
    const int CellUtf8 = 9;
    const int RawCellWide = 3;
    const int RawCellHasLink = 7;
    const int RawRowHasLink = 5;
    const int WideSpacerTail = 2;
    const int WideChar = 1;

    static readonly (int Bits, TerminalStyle Style)[] StyleBits =
    [
        (1, TerminalStyle.Bold),
        (2, TerminalStyle.Italic),
        (4, TerminalStyle.Faint),
        (16, TerminalStyle.Inverse),
        (32, TerminalStyle.Invisible),
        (64, TerminalStyle.Strike),
        (0x700, TerminalStyle.Underline),
    ];

    IntPtr _render;
    IntPtr _rowIterator;
    IntPtr _cells;
    TerminalRow[]? _cache;

    public TerminalFrame Snapshot()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_terminal == 0, this);
            Check(Native.ghostty_render_state_update(_render, _terminal));

            var rows = RefreshRows();
            GCursor cursor = new() { Size = (nuint)sizeof(GCursor) };
            _ = Native.ghostty_render_state_get(_render, RenderCursor, &cursor);
            Rgb foreground = default, background = default, cursorColor = default;
            _ = Native.ghostty_render_state_get(_render, RenderForeground, &foreground);
            _ = Native.ghostty_render_state_get(_render, RenderBackground, &background);
            byte hasCursorColor = 0;
            _ = Native.ghostty_render_state_get(_render, RenderCursorColorSet, &hasCursorColor);
            if (hasCursorColor != 0)
            {
                _ = Native.ghostty_render_state_get(_render, RenderCursorColor, &cursorColor);
            }

            _ = Native.ghostty_render_state_clean(_render);

            var visible = cursor.ViewportHasValue != 0;
            return new TerminalFrame(
                _columns,
                rows.Length,
                new TerminalCursor(
                    visible ? cursor.ViewportX : 0,
                    visible ? cursor.ViewportY : 0,
                    visible && cursor.Visible != 0,
                    cursor.Blinking != 0,
                    (TerminalCursorStyle)cursor.VisualStyle),
                foreground,
                background,
                hasCursorColor != 0 ? cursorColor : null,
                [.. rows],
                ReadScrollbar());
        }
    }

    /// <summary>The text of a visible row, for finding links in it.</summary>
    public string RowText(int viewportRow)
    {
        var rows = Snapshot().Rows;
        return (uint)viewportRow < (uint)rows.Length ? rows[viewportRow].Text : "";
    }

    void CreateHelpers()
    {
        Check(Native.ghostty_render_state_new(IntPtr.Zero, out _render));
        Check(Native.ghostty_render_state_row_iterator_new(IntPtr.Zero, out _rowIterator));
        Check(Native.ghostty_render_state_row_cells_new(IntPtr.Zero, out _cells));
        Check(Native.ghostty_key_encoder_new(IntPtr.Zero, out _keyEncoder));
        Check(Native.ghostty_key_event_new(IntPtr.Zero, out _keyEvent));
        Check(Native.ghostty_mouse_encoder_new(IntPtr.Zero, out _mouseEncoder));
        Check(Native.ghostty_mouse_event_new(IntPtr.Zero, out _mouseEvent));
    }

    void FreeHelpers()
    {
        FreeAnchor();
        Native.ghostty_mouse_event_free(_mouseEvent);
        Native.ghostty_mouse_encoder_free(_mouseEncoder);
        Native.ghostty_key_event_free(_keyEvent);
        Native.ghostty_key_encoder_free(_keyEncoder);
        Native.ghostty_render_state_row_cells_free(_cells);
        Native.ghostty_render_state_row_iterator_free(_rowIterator);
        Native.ghostty_render_state_free(_render);
    }

    TerminalRow[] RefreshRows()
    {
        var dirty = 0;
        _ = Native.ghostty_render_state_get(_render, RenderDirty, &dirty);
        if (dirty == 0 && _cache is { } unchanged && unchanged.Length == _rows)
        {
            return unchanged;
        }

        var full = dirty == 2 || _cache is null || _cache.Length != _rows;
        if (full)
        {
            _cache = new TerminalRow[_rows];
        }

        ReadDirtyRows(full);
        return FillMissingRows(_cache!);
    }

    static TerminalRow[] FillMissingRows(TerminalRow[] rows)
    {
        for (var y = 0; y < rows.Length; y++)
        {
            rows[y] ??= new TerminalRow("", [], null);
        }

        return rows;
    }

    void ReadDirtyRows(bool full)
    {
        var iterator = _rowIterator;
        _ = Native.ghostty_render_state_get(_render, RenderRowIterator, &iterator);
        for (var y = 0; y < _rows && Native.ghostty_render_state_row_iterator_next(iterator); y++)
        {
            byte rowDirty = 0;
            _ = Native.ghostty_render_state_row_get(iterator, RowDirty, &rowDirty);
            if (full || rowDirty != 0)
            {
                _cache![y] = ReadRow(y);
            }
        }
    }

    TerminalRow ReadRow(int y)
    {
        ulong rawRow = 0;
        byte rowHasLink = 0;
        _ = Native.ghostty_render_state_row_get(_rowIterator, RowRaw, &rawRow);
        _ = Native.ghostty_row_get(rawRow, RawRowHasLink, &rowHasLink);
        var cells = _cells;
        _ = Native.ghostty_render_state_row_get(_rowIterator, RowCells, &cells);

        var row = new RowBuilder();
        var utf8 = stackalloc byte[64];
        for (var x = 0; Native.ghostty_render_state_row_cells_next(cells); x++)
        {
            ulong raw = 0;
            var wide = 0;
            _ = Native.ghostty_render_state_row_cells_get(cells, CellRaw, &raw);
            _ = Native.ghostty_cell_get(raw, RawCellWide, &wide);
            if (wide == WideSpacerTail)
            {
                continue;
            }

            var text = ReadText(cells, utf8, 64);
            Rgb color;
            Rgb? foreground = Native.ghostty_render_state_row_cells_get(cells, CellForeground, &color) == 0
                ? color
                : null;
            Rgb? background = Native.ghostty_render_state_row_cells_get(cells, CellBackground, &color) == 0
                ? color
                : null;

            row.Add(x, wide == WideChar ? 2 : 1, text, foreground, background, ReadStyle(cells),
                rowHasLink != 0 ? ReadLink(raw, x, y) : null);
        }

        GRowSelection selection = new() { Size = (nuint)sizeof(GRowSelection) };
        var selected = Native.ghostty_render_state_row_get(_rowIterator, RowSelection, &selection) == 0;
        return row.Build(selected ? new TerminalSpan(selection.StartX, selection.EndX) : null);
    }

    static string ReadText(IntPtr cells, byte* buffer, int capacity)
    {
        var target = new GBuffer { Ptr = buffer, Cap = (nuint)capacity };
        var result = Native.ghostty_render_state_row_cells_get(cells, CellUtf8, &target);
        if (result == 0)
        {
            return target.Len == 0 ? " " : Encoding.UTF8.GetString(buffer, (int)target.Len);
        }

        var larger = new byte[(int)target.Len + 1];
        fixed (byte* pointer = larger)
        {
            target = new GBuffer { Ptr = pointer, Cap = (nuint)larger.Length };
            return Native.ghostty_render_state_row_cells_get(cells, CellUtf8, &target) == 0
                ? Encoding.UTF8.GetString(pointer, (int)target.Len)
                : " ";
        }
    }

    static TerminalStyle ReadStyle(IntPtr cells)
    {
        byte styled = 0;
        _ = Native.ghostty_render_state_row_cells_get(cells, CellHasStyling, &styled);
        if (styled == 0)
        {
            return TerminalStyle.None;
        }

        GStyle style = default;
        _ = Native.ghostty_render_state_row_cells_get(cells, CellStyle, &style);
        int flags = style.Flags;
        var result = TerminalStyle.None;
        foreach (var (bits, flag) in StyleBits)
        {
            if ((flags & bits) != 0)
            {
                result |= flag;
            }
        }

        return result;
    }

    string? ReadLink(ulong raw, int x, int y)
    {
        byte hasLink = 0;
        _ = Native.ghostty_cell_get(raw, RawCellHasLink, &hasLink);
        if (hasLink == 0 || !TryGridRef(x, y, out var reference))
        {
            return null;
        }

        var buffer = stackalloc byte[2048];
        return Native.ghostty_grid_ref_hyperlink_uri(&reference, buffer, 2048, out var written) == 0 && written > 0
            ? Encoding.UTF8.GetString(buffer, (int)written)
            : null;
    }
}
