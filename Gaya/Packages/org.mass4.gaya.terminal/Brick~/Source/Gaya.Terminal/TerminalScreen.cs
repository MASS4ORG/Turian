namespace Gaya.Terminal;

/// <summary>
/// The state of one terminal: screen, scrollback, modes and selection, held by libghostty-vt.
/// Every member is thread safe; events are raised outside the lock, on the thread that caused them.
/// </summary>
sealed unsafe partial class TerminalScreen : IDisposable
{
    const int OptColorForeground = 12;
    const int OptColorBackground = 13;
    const int OptColorCursor = 14;
    const int OptColorPalette = 15;
    const int OptKittyImageLimit = 16;
    const int OptScrollbackBytes = 28;
    const int OptScrollbackLines = 29;
    const int OptResizePullScrollback = 41;
    const int DataActiveScreen = 6;
    const int DataScrollbar = 9;
    const int DataMouseTracking = 11;
    const int DataMode = 37;
    const int DataVtGround = 38;
    const int ScrollBottom = 1;
    const int ScrollDelta = 2;
    const int ScrollRow = 3;

    /// <summary>Bounds the memory of the scrollback whatever the line limit asks for.</summary>
    const nuint MaxScrollbackBytes = 64 * 1024 * 1024;

    readonly Lock _gate = new();
    IntPtr _terminal;
    int _columns;
    int _rows;
    uint _cellWidth = 8;
    uint _cellHeight = 16;

    public TerminalScreen(int columns, int rows, int scrollbackLines, TerminalColors colors)
    {
        if (NativeResolver.UnavailableReason is { } reason)
        {
            throw new TerminalUnavailableException(reason);
        }

        _columns = Math.Clamp(columns, 2, ushort.MaxValue);
        _rows = Math.Clamp(rows, 1, ushort.MaxValue);
        try
        {
            Check(Native.ghostty_terminal_new(IntPtr.Zero, out _terminal, (ushort)_columns, (ushort)_rows));
            CreateHelpers();
        }
        catch
        {
            Dispose();
            throw;
        }

        InstallCallbacks();

        var bytes = MaxScrollbackBytes;
        var lines = (nuint)Math.Max(scrollbackLines, 0);
        ulong noImages = 0;
        _ = Native.ghostty_terminal_set(_terminal, OptScrollbackBytes, &bytes);
        _ = Native.ghostty_terminal_set(_terminal, OptScrollbackLines, &lines);
        _ = Native.ghostty_terminal_set(_terminal, OptKittyImageLimit, &noImages);

        // ConPTY keeps no scrollback, so a resize must not pull rows out of it (option 41).
        var pullScrollback = (byte)(OperatingSystem.IsWindows() ? 0 : 1);
        _ = Native.ghostty_terminal_set(_terminal, OptResizePullScrollback, &pullScrollback);
        SetColors(colors);
    }

    public bool MouseTracking
    {
        get
        {
            lock (_gate)
            {
                return _terminal != 0 && GetByte(DataMouseTracking) != 0;
            }
        }
    }

    public bool AlternateScreen
    {
        get
        {
            lock (_gate)
            {
                return _terminal != 0 && ActiveScreen() == 1;
            }
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        Effects effects;
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            fixed (byte* pointer = data)
            {
                Native.ghostty_terminal_vt_write(_terminal, pointer, (nuint)data.Length);
            }

            effects = TakeEffects();
        }

        Raise(effects);
    }

    public void Resize(int columns, int rows, int cellWidthPx, int cellHeightPx)
    {
        Effects effects;
        lock (_gate)
        {
            if (_terminal == 0 || columns < 2 || rows < 1)
            {
                return;
            }

            _columns = Math.Min(columns, ushort.MaxValue);
            _rows = Math.Min(rows, ushort.MaxValue);
            _cellWidth = (uint)Math.Max(cellWidthPx, 1);
            _cellHeight = (uint)Math.Max(cellHeightPx, 1);
            Check(Native.ghostty_terminal_resize(
                _terminal, (ushort)_columns, (ushort)_rows, _cellWidth, _cellHeight));
            effects = TakeEffects();
        }

        Raise(effects);
    }

    public void Scroll(int deltaRows) => ScrollViewport(ScrollDelta, deltaRows);

    public void ScrollToBottom() => ScrollViewport(ScrollBottom, 0);

    public void ScrollTo(long row) => ScrollViewport(ScrollRow, (nint)Math.Max(row, 0));

    public TerminalScrollbar Scrollbar
    {
        get
        {
            lock (_gate)
            {
                return _terminal == 0 ? default : ReadScrollbar();
            }
        }
    }

    /// <summary>Erases the scrollback and the screen but keeps the cursor's line, moved to the top.</summary>
    public void Clear()
    {
        string sequence;
        lock (_gate)
        {
            if (_terminal == 0 || ActiveScreen() != 0 || GetByte(DataVtGround) == 0)
            {
                return;
            }

            ushort x = 0, y = 0;
            _ = Native.ghostty_terminal_get(_terminal, 3, &x);
            _ = Native.ghostty_terminal_get(_terminal, 4, &y);
            var up = y > 0 ? $"\e[{y}S" : "";
            sequence = $"{up}\e[1;{x + 1}H\e[3J";
        }

        Write(System.Text.Encoding.ASCII.GetBytes(sequence));
        ScrollToBottom();
    }

    public void SetColors(TerminalColors colors)
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            var foreground = colors.Foreground;
            var background = colors.Background;
            var cursor = colors.Cursor;
            var palette = stackalloc Rgb[256];
            Native.ghostty_color_palette_default(palette);
            for (var i = 0; i < Math.Min(colors.Palette.Count, 16); i++)
            {
                palette[i] = colors.Palette[i];
            }

            _ = Native.ghostty_terminal_set(_terminal, OptColorForeground, &foreground);
            _ = Native.ghostty_terminal_set(_terminal, OptColorBackground, &background);
            _ = Native.ghostty_terminal_set(_terminal, OptColorCursor, &cursor);
            _ = Native.ghostty_terminal_set(_terminal, OptColorPalette, palette);
            _cache = null;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            FreeHelpers();
            Native.ghostty_terminal_free(_terminal);
            _terminal = 0;
            if (_self.IsAllocated)
            {
                _self.Free();
            }
        }
    }

    static void Check(int result)
    {
        if (result != 0)
        {
            throw new TerminalUnavailableException($"libghostty-vt failed with result {result}.");
        }
    }

    void ScrollViewport(int tag, nint delta)
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return;
            }

            var behavior = new GScrollViewport { Tag = tag, Delta = delta };
            _ = Native.ghostty_terminal_scroll_viewport(_terminal, behavior);
        }
    }

    TerminalScrollbar ReadScrollbar()
    {
        GScrollbar bar = default;
        _ = Native.ghostty_terminal_get(_terminal, DataScrollbar, &bar);
        return new TerminalScrollbar((long)bar.Total, (long)bar.Offset, (long)bar.Len);
    }

    int ActiveScreen()
    {
        var screen = 0;
        _ = Native.ghostty_terminal_get(_terminal, DataActiveScreen, &screen);
        return screen;
    }

    byte GetByte(int data)
    {
        byte value = 0;
        _ = Native.ghostty_terminal_get(_terminal, data, &value);
        return value;
    }

    /// <summary>Reads a DEC private mode; call under the lock.</summary>
    bool Mode(ushort number)
    {
        var mode = new GMode { Mode = number };
        _ = Native.ghostty_terminal_get(_terminal, DataMode, &mode);
        return mode.Value != 0;
    }
}
