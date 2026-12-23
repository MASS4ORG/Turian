namespace Gaya.Terminal;

/// <summary>Names the keyboard's keys as the terminal's encoder does.</summary>
static class TerminalKeys
{
    static readonly Dictionary<KeyboardKey, TerminalKey> Keys = Build();

    static readonly KeyboardKey[] All = [.. Keys.Keys];

    /// <summary>The keys pressed this frame, repeats included.</summary>
    public static IEnumerable<(KeyboardKey Key, TerminalKey Terminal)> Pressed(IInputHandler input) =>
        All.Where(input.IsKeyPressed).Select(static key => (key, Keys[key]));

    // The other typing keys of a US layout: what each gives alone and with Shift.
    static readonly Dictionary<TerminalKey, (char Plain, char Shifted)> Punctuation = new()
    {
        [TerminalKey.Backquote] = ('`', '~'),
        [TerminalKey.Backslash] = ('\\', '|'),
        [TerminalKey.BracketLeft] = ('[', '{'),
        [TerminalKey.BracketRight] = (']', '}'),
        [TerminalKey.Comma] = (',', '<'),
        [TerminalKey.Equal] = ('=', '+'),
        [TerminalKey.Minus] = ('-', '_'),
        [TerminalKey.Period] = ('.', '>'),
        [TerminalKey.Quote] = ('\'', '"'),
        [TerminalKey.Semicolon] = (';', ':'),
        [TerminalKey.Slash] = ('/', '?'),
        [TerminalKey.Space] = (' ', ' '),
    };

    static readonly TerminalKey[] NumpadSigns =
    [
        TerminalKey.NumpadAdd, TerminalKey.NumpadDecimal, TerminalKey.NumpadDivide,
        TerminalKey.NumpadEqual, TerminalKey.NumpadMultiply, TerminalKey.NumpadSubtract,
    ];

    /// <summary>Whether a key types a character, which then arrives as text.</summary>
    public static bool Types(TerminalKey key) =>
        key is >= TerminalKey.Backquote and <= TerminalKey.Slash or TerminalKey.Space || TypesOnNumpad(key);

    static bool TypesOnNumpad(TerminalKey key) =>
        key is >= TerminalKey.Numpad0 and <= TerminalKey.Numpad9 || NumpadSigns.Contains(key);

    /// <summary>The character a key types on a US layout, which Alt combinations send after an escape.</summary>
    public static string? Character(TerminalKey key, bool shift) => key switch
    {
        >= TerminalKey.A and <= TerminalKey.Z => ((char)((shift ? 'A' : 'a') + (key - TerminalKey.A))).ToString(),
        >= TerminalKey.Digit0 and <= TerminalKey.Digit9 => Digit(key - TerminalKey.Digit0, shift),
        _ => Punctuation.TryGetValue(key, out var pair) ? (shift ? pair.Shifted : pair.Plain).ToString() : null,
    };

    static string Digit(int number, bool shift) => (shift ? ")!@#$%^&*("[number] : (char)('0' + number)).ToString();

    static Dictionary<KeyboardKey, TerminalKey> Build()
    {
        var keys = new Dictionary<KeyboardKey, TerminalKey>
        {
            [KeyboardKey.Space] = TerminalKey.Space,
            [KeyboardKey.Apostrophe] = TerminalKey.Quote,
            [KeyboardKey.Comma] = TerminalKey.Comma,
            [KeyboardKey.Minus] = TerminalKey.Minus,
            [KeyboardKey.Period] = TerminalKey.Period,
            [KeyboardKey.Slash] = TerminalKey.Slash,
            [KeyboardKey.Semicolon] = TerminalKey.Semicolon,
            [KeyboardKey.Equal] = TerminalKey.Equal,
            [KeyboardKey.LeftBracket] = TerminalKey.BracketLeft,
            [KeyboardKey.Backslash] = TerminalKey.Backslash,
            [KeyboardKey.RightBracket] = TerminalKey.BracketRight,
            [KeyboardKey.GraveAccent] = TerminalKey.Backquote,
            [KeyboardKey.Escape] = TerminalKey.Escape,
            [KeyboardKey.Enter] = TerminalKey.Enter,
            [KeyboardKey.Tab] = TerminalKey.Tab,
            [KeyboardKey.Backspace] = TerminalKey.Backspace,
            [KeyboardKey.Insert] = TerminalKey.Insert,
            [KeyboardKey.Delete] = TerminalKey.Delete,
            [KeyboardKey.Right] = TerminalKey.ArrowRight,
            [KeyboardKey.Left] = TerminalKey.ArrowLeft,
            [KeyboardKey.Down] = TerminalKey.ArrowDown,
            [KeyboardKey.Up] = TerminalKey.ArrowUp,
            [KeyboardKey.PageUp] = TerminalKey.PageUp,
            [KeyboardKey.PageDown] = TerminalKey.PageDown,
            [KeyboardKey.Home] = TerminalKey.Home,
            [KeyboardKey.End] = TerminalKey.End,
            [KeyboardKey.Menu] = TerminalKey.ContextMenu,
            [KeyboardKey.KeyPadDecimal] = TerminalKey.NumpadDecimal,
            [KeyboardKey.KeyPadDivide] = TerminalKey.NumpadDivide,
            [KeyboardKey.KeyPadMultiply] = TerminalKey.NumpadMultiply,
            [KeyboardKey.KeyPadSubtract] = TerminalKey.NumpadSubtract,
            [KeyboardKey.KeyPadAdd] = TerminalKey.NumpadAdd,
            [KeyboardKey.KeyPadEnter] = TerminalKey.NumpadEnter,
            [KeyboardKey.KeyPadEqual] = TerminalKey.NumpadEqual,
        };
        for (var i = 0; i < 26; i++)
        {
            keys[KeyboardKey.A + i] = TerminalKey.A + i;
        }

        for (var i = 0; i < 10; i++)
        {
            keys[KeyboardKey.D0 + i] = TerminalKey.Digit0 + i;
            keys[KeyboardKey.KeyPad0 + i] = TerminalKey.Numpad0 + i;
        }

        for (var i = 0; i < 12; i++)
        {
            keys[KeyboardKey.F1 + i] = TerminalKey.F1 + i;
        }

        return keys;
    }
}
