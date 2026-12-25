namespace Gaya.Terminal;

/// <summary>The selection, formatter and input encoding functions of libghostty-vt.</summary>
static unsafe partial class Native
{
    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_select_word(
        IntPtr terminal, GSelectWord* options, GSelection* selection);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_select_line(
        IntPtr terminal, GSelectLine* options, GSelection* selection);

    [LibraryImport(Lib)]
    public static partial int ghostty_terminal_select_all(IntPtr terminal, GSelection* selection);

    [LibraryImport(Lib)]
    public static partial int ghostty_formatter_terminal_new(IntPtr allocator, out IntPtr formatter, IntPtr terminal);

    [LibraryImport(Lib)]
    public static partial int ghostty_formatter_set(IntPtr formatter, int option, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_formatter_format_buf(
        IntPtr formatter, byte* buffer, nuint length, out nuint written);

    [LibraryImport(Lib)]
    public static partial void ghostty_formatter_free(IntPtr formatter);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_encoder_new(IntPtr allocator, out IntPtr encoder);

    [LibraryImport(Lib)]
    public static partial void ghostty_key_encoder_free(IntPtr encoder);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_encoder_set_from_terminal(IntPtr encoder, IntPtr terminal);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_encoder_set(IntPtr encoder, int option, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_encoder_encode(
        IntPtr encoder, IntPtr keyEvent, byte* buffer, nuint length, out nuint written);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_new(IntPtr allocator, out IntPtr keyEvent);

    [LibraryImport(Lib)]
    public static partial void ghostty_key_event_free(IntPtr keyEvent);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_set_action(IntPtr keyEvent, int action);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_set_key(IntPtr keyEvent, int key);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_set_mods(IntPtr keyEvent, ushort mods);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_set_consumed_mods(IntPtr keyEvent, ushort mods);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_set_utf8(IntPtr keyEvent, GString text);

    [LibraryImport(Lib)]
    public static partial int ghostty_key_event_set_unshifted_codepoint(IntPtr keyEvent, uint codepoint);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_encoder_new(IntPtr allocator, out IntPtr encoder);

    [LibraryImport(Lib)]
    public static partial void ghostty_mouse_encoder_free(IntPtr encoder);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_encoder_set(IntPtr encoder, int option, void* value);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_encoder_set_from_terminal(IntPtr encoder, IntPtr terminal);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_encoder_encode(
        IntPtr encoder, IntPtr mouseEvent, byte* buffer, nuint length, out nuint written);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_event_new(IntPtr allocator, out IntPtr mouseEvent);

    [LibraryImport(Lib)]
    public static partial void ghostty_mouse_event_free(IntPtr mouseEvent);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_event_set_action(IntPtr mouseEvent, int action);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_event_set_button(IntPtr mouseEvent, int button);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_event_clear_button(IntPtr mouseEvent);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_event_set_mods(IntPtr mouseEvent, ushort mods);

    [LibraryImport(Lib)]
    public static partial int ghostty_mouse_event_set_position(IntPtr mouseEvent, GMousePosition position);

    [LibraryImport(Lib)]
    public static partial int ghostty_paste_encode(
        byte* data, nuint dataLength, byte bracketed, byte* buffer, nuint length, out nuint written);

    [LibraryImport(Lib)]
    public static partial int ghostty_focus_encode(int focusEvent, byte* buffer, nuint length, out nuint written);
}
