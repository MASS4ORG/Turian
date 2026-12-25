using System.Text;

namespace Gaya.Terminal;

/// <summary>Turns keys, mouse, paste and focus into the bytes the program expects in its current modes.</summary>
sealed unsafe partial class TerminalScreen
{
    const int MouseSize = 3;
    const int MouseAnyButton = 4;
    const int MouseTrackLastCell = 5;
    const ushort ModeFocusEvents = 1004;
    const ushort ModeBracketedPaste = 2004;

    // GHOSTTY_KEY_ENCODER_OPT_MACOS_OPTION_AS_ALT; only macOS reads it, and TRUE makes Option send Alt there.
    const int KeyEncoderMacosOptionAsAlt = 7;
    const int OptionAsAltTrue = 1;

    IntPtr _keyEncoder;
    IntPtr _keyEvent;
    IntPtr _mouseEncoder;
    IntPtr _mouseEvent;

    /// <summary>A key press; leave the text out for control combinations and function keys.</summary>
    public byte[] EncodeKey(
        TerminalKey key,
        TerminalModifiers modifiers,
        string? text = null,
        TerminalKeyAction action = TerminalKeyAction.Press)
    {
        // Control characters are the encoder's to produce, not the key's text.
        var typed = text is { Length: > 0 } && !char.IsControl(text[0]) ? Encoding.UTF8.GetBytes(text) : [];
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return [];
            }

            PrepareKey(key, modifiers, typed.Length > 0, action);
            fixed (byte* pointer = typed)
            {
                var utf8 = new GString { Ptr = pointer, Len = (nuint)typed.Length };
                _ = Native.ghostty_key_event_set_utf8(_keyEvent, utf8);
                var buffer = stackalloc byte[128];
                var result = Native.ghostty_key_encoder_encode(_keyEncoder, _keyEvent, buffer, 128, out var written);
                var encoded = result == 0 ? new ReadOnlySpan<byte>(buffer, (int)written).ToArray() : [];
                _ = Native.ghostty_key_event_set_utf8(_keyEvent, default);
                return encoded;
            }
        }
    }

    // Call with the lock held.
    void PrepareKey(TerminalKey key, TerminalModifiers modifiers, bool typed, TerminalKeyAction action)
    {
        _ = Native.ghostty_key_encoder_set_from_terminal(_keyEncoder, _terminal);
        var optionAsAlt = OptionAsAltTrue;
        _ = Native.ghostty_key_encoder_set(_keyEncoder, KeyEncoderMacosOptionAsAlt, &optionAsAlt);
        _ = Native.ghostty_key_event_set_action(_keyEvent, (int)action);
        _ = Native.ghostty_key_event_set_key(_keyEvent, (int)key);
        _ = Native.ghostty_key_event_set_mods(_keyEvent, (ushort)modifiers);

        // Shift is used up by typing the text it produced.
        var consumed = typed ? modifiers & TerminalModifiers.Shift : TerminalModifiers.None;
        _ = Native.ghostty_key_event_set_consumed_mods(_keyEvent, (ushort)consumed);
        _ = Native.ghostty_key_event_set_unshifted_codepoint(_keyEvent, Unshifted(key));
    }

    /// <summary>A pointer event at a pixel position within the grid; empty unless the program tracks it.</summary>
    public byte[] EncodeMouse(
        TerminalMouseAction action,
        TerminalMouseButton button,
        TerminalModifiers modifiers,
        float x,
        float y,
        bool anyButtonPressed)
    {
        lock (_gate)
        {
            if (_terminal == 0)
            {
                return [];
            }

            _ = Native.ghostty_mouse_encoder_set_from_terminal(_mouseEncoder, _terminal);
            var size = new GMouseSize
            {
                Size = (nuint)sizeof(GMouseSize),
                ScreenWidth = (uint)_columns * _cellWidth,
                ScreenHeight = (uint)_rows * _cellHeight,
                CellWidth = _cellWidth,
                CellHeight = _cellHeight,
            };
            var any = (byte)(anyButtonPressed ? 1 : 0);
            byte track = 1;
            _ = Native.ghostty_mouse_encoder_set(_mouseEncoder, MouseSize, &size);
            _ = Native.ghostty_mouse_encoder_set(_mouseEncoder, MouseAnyButton, &any);
            _ = Native.ghostty_mouse_encoder_set(_mouseEncoder, MouseTrackLastCell, &track);

            _ = Native.ghostty_mouse_event_set_action(_mouseEvent, (int)action);
            _ = button == TerminalMouseButton.None
                ? Native.ghostty_mouse_event_clear_button(_mouseEvent)
                : Native.ghostty_mouse_event_set_button(_mouseEvent, (int)button);
            _ = Native.ghostty_mouse_event_set_mods(_mouseEvent, (ushort)modifiers);
            _ = Native.ghostty_mouse_event_set_position(_mouseEvent, new GMousePosition { X = x, Y = y });

            var buffer = stackalloc byte[128];
            var result = Native.ghostty_mouse_encoder_encode(_mouseEncoder, _mouseEvent, buffer, 128, out var written);
            return result == 0 ? new ReadOnlySpan<byte>(buffer, (int)written).ToArray() : [];
        }
    }

    /// <summary>Clipboard text with unsafe control characters blanked, bracketed if the program asks.</summary>
    public byte[] EncodePaste(string text)
    {
        var data = Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"));
        lock (_gate)
        {
            if (_terminal == 0 || data.Length == 0)
            {
                return [];
            }

            var output = new byte[data.Length + 16];
            fixed (byte* input = data)
            fixed (byte* buffer = output)
            {
                var result = Native.ghostty_paste_encode(input, (nuint)data.Length,
                    Mode(ModeBracketedPaste) ? (byte)1 : (byte)0, buffer, (nuint)output.Length, out var written);
                return result == 0 ? output[..(int)written] : [];
            }
        }
    }

    /// <summary>A focus change; empty unless the program asked to hear of them.</summary>
    public byte[] EncodeFocus(bool focused)
    {
        lock (_gate)
        {
            if (_terminal == 0 || !Mode(ModeFocusEvents))
            {
                return [];
            }

            var buffer = stackalloc byte[8];
            return Native.ghostty_focus_encode(focused ? 0 : 1, buffer, 8, out var written) == 0
                ? new ReadOnlySpan<byte>(buffer, (int)written).ToArray()
                : [];
        }
    }

    /// <summary>The character a key types on a US layout without modifiers, or zero.</summary>
    static uint Unshifted(TerminalKey key) => TerminalKeys.Character(key, false) is { } text ? text[0] : 0u;
}
