namespace Gaya.Terminal;

/// <summary>An opaque color, laid out as the native library reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
readonly record struct Rgb(byte R, byte G, byte B);

/// <summary>The theme colors of a terminal; <paramref name="Palette"/> holds the 16 named ANSI colors.</summary>
sealed record TerminalColors(Rgb Foreground, Rgb Background, Rgb Cursor, IReadOnlyList<Rgb> Palette);

/// <summary>How a run of cells is decorated.</summary>
[Flags]
enum TerminalStyle
{
    None = 0,
    Bold = 1,
    Faint = 2,
    Italic = 4,
    Underline = 8,
    Strike = 16,
    Inverse = 32,
    Invisible = 64,
}

/// <summary>Adjacent cells drawn alike; a null color means the frame default.</summary>
sealed record TerminalRun(
    int Column, int Columns, string Text, Rgb? Foreground, Rgb? Background, TerminalStyle Style, string? Link);

/// <summary>The selected columns of a row, both inclusive.</summary>
readonly record struct TerminalSpan(int Start, int End);

/// <summary>One visible row; trailing undecorated blanks are left out.</summary>
sealed record TerminalRow(string Text, TerminalRun[] Runs, TerminalSpan? Selection);

/// <summary>Cursor shapes, numbered as GhosttyCursorStyle.</summary>
enum TerminalCursorStyle
{
    Bar,
    Block,
    Underline,
    HollowBlock,
}

/// <summary>The cursor in viewport cells; <paramref name="Visible"/> is false when hidden or scrolled away.</summary>
readonly record struct TerminalCursor(int X, int Y, bool Visible, bool Blinking, TerminalCursorStyle Style);

/// <summary>Scrollable rows, the first visible one and how many are visible.</summary>
readonly record struct TerminalScrollbar(long Total, long Offset, long Visible);

/// <summary>A managed copy of everything needed to draw the terminal once.</summary>
sealed record TerminalFrame(
    int Columns,
    int RowCount,
    TerminalCursor Cursor,
    Rgb Foreground,
    Rgb Background,
    Rgb? CursorColor,
    TerminalRow[] Rows,
    TerminalScrollbar Scrollbar);

/// <summary>Modifier keys, numbered as GHOSTTY_MODS.</summary>
[Flags]
enum TerminalModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Super = 8,
}

/// <summary>What a key did, numbered as GhosttyKeyAction.</summary>
enum TerminalKeyAction
{
    Release,
    Press,
    Repeat,
}

/// <summary>Physical keys, numbered as GhosttyKey (the W3C key codes).</summary>
enum TerminalKey
{
    Unidentified, Backquote, Backslash, BracketLeft, BracketRight, Comma,
    Digit0, Digit1, Digit2, Digit3, Digit4, Digit5, Digit6, Digit7, Digit8, Digit9,
    Equal, IntlBackslash, IntlRo, IntlYen,
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    Minus, Period, Quote, Semicolon, Slash,
    AltLeft, AltRight, Backspace, CapsLock, ContextMenu, ControlLeft, ControlRight, Enter,
    MetaLeft, MetaRight, ShiftLeft, ShiftRight, Space, Tab,
    Delete = 68, End, Help, Home, Insert, PageDown, PageUp, ArrowDown, ArrowLeft, ArrowRight, ArrowUp,
    NumLock, Numpad0, Numpad1, Numpad2, Numpad3, Numpad4, Numpad5, Numpad6, Numpad7, Numpad8, Numpad9,
    NumpadAdd, NumpadDecimal = 95, NumpadDivide, NumpadEnter, NumpadEqual, NumpadMultiply = 104,
    NumpadSubtract = 107,
    Escape = 120, F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
}

/// <summary>What the pointer did, numbered as GhosttyMouseAction.</summary>
enum TerminalMouseAction
{
    Press,
    Release,
    Motion,
}

/// <summary>Mouse buttons, numbered as GhosttyMouseButton; the wheel is four (up) to seven (right).</summary>
enum TerminalMouseButton
{
    None,
    Left,
    Right,
    Middle,
    WheelUp,
    WheelDown,
    WheelLeft,
    WheelRight,
}
