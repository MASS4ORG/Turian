namespace Gaya.Terminal;

/// <summary>Sends each keystroke once: as the text it typed, or as the key when it typed none.</summary>
sealed partial class TerminalView
{
    void Keys(Gui gui, TerminalTab tab)
    {
        var input = gui.Input;
        var modifiers = Modifiers(input);
        var typed = input.GetTypedCharacters();
        var text = typed.Any(char.IsControl) ? new string([.. typed.Where(static c => !char.IsControl(c))]) : typed;
        if (text.Length > 0)
        {
            Typing(gui, tab);
            tab.Session.SendText(text);
        }

        foreach (var (key, terminal) in TerminalKeys.Pressed(input))
        {
            if (!Reserved(key, modifiers) && !Command(gui, tab, terminal, modifiers))
            {
                SendKey(gui, tab, terminal, modifiers, text.Length > 0);
            }
        }
    }

    // A typing key already arrived as text, unless Control or Alt kept it from typing.
    void SendKey(Gui gui, TerminalTab tab, TerminalKey key, TerminalModifiers modifiers, bool typed)
    {
        string? character = null;
        if (TerminalKeys.Types(key))
        {
            var control = modifiers.HasFlag(TerminalModifiers.Control);
            var alt = modifiers.HasFlag(TerminalModifiers.Alt) && !typed;
            if (AltGr(gui.Input, control, typed) || !(alt || control))
            {
                return;
            }

            character = control ? null : TerminalKeys.Character(key, modifiers.HasFlag(TerminalModifiers.Shift));
        }

        var bytes = tab.Session.Screen.EncodeKey(key, modifiers, character);
        if (bytes.Length > 0)
        {
            Typing(gui, tab);
            tab.Session.Send(bytes);
        }
    }

    // AltGr reads as the right Alt, with Control too on Windows, and its character arrived as text.
    static bool AltGr(IInputHandler input, bool control, bool typed) =>
        input.IsKeyDown(KeyboardKey.RightAlt) && (typed || control);

    // A shortcut the studio keeps even while a terminal has the keyboard.
    bool Reserved(KeyboardKey key, TerminalModifiers modifiers)
    {
        var stroke = new KeyStroke(key,
            (modifiers.HasFlag(TerminalModifiers.Control) ? KeyModifiers.Ctrl : KeyModifiers.None)
            | (modifiers.HasFlag(TerminalModifiers.Shift) ? KeyModifiers.Shift : KeyModifiers.None)
            | (modifiers.HasFlag(TerminalModifiers.Alt) ? KeyModifiers.Alt : KeyModifiers.None));
        return shortcuts?.Entries.Any(entry => entry.Default.WorksInRawInput && entry.Effective?.Stroke == stroke)
            == true;
    }

    // The terminal's own keys: copy, paste and paging through the history.
    bool Command(Gui gui, TerminalTab tab, TerminalKey key, TerminalModifiers modifiers)
    {
        var shift = modifiers.HasFlag(TerminalModifiers.Shift);
        var control = modifiers.HasFlag(TerminalModifiers.Control);
        var command = Mac && modifiers.HasFlag(TerminalModifiers.Super);
        if (IsCopy(key, control, shift, command))
        {
            Copy(gui, tab);
        }
        else if (IsPaste(key, control, shift, command))
        {
            Paste(gui, tab);
        }
        else if (IsPaging(key, control, shift) && !tab.Session.Screen.AlternateScreen)
        {
            var page = Math.Max(1, service.Size.Rows - 1);
            tab.Session.Screen.Scroll(key == TerminalKey.PageUp ? -page : page);
            Changed(gui, tab);
        }
        else
        {
            // Command combinations of macOS are never the program's.
            return command;
        }

        return true;
    }

    static bool IsCopy(TerminalKey key, bool control, bool shift, bool command) =>
        (key == TerminalKey.C && ((control && shift) || command)) || (key == TerminalKey.Insert && control);

    static bool IsPaste(TerminalKey key, bool control, bool shift, bool command) =>
        (key == TerminalKey.V && ((control && shift) || command))
        || (key == TerminalKey.Insert && shift && !control);

    static bool IsPaging(TerminalKey key, bool control, bool shift) =>
        shift && !control && key is TerminalKey.PageUp or TerminalKey.PageDown;

    // Typing returns to the live screen and drops the selection.
    void Typing(Gui gui, TerminalTab tab)
    {
        var screen = tab.Session.Screen;
        var scroll = screen.Scrollbar;
        if (screen.HasSelection || scroll.Offset + scroll.Visible < scroll.Total)
        {
            screen.ClearSelection();
            screen.ScrollToBottom();
            Changed(gui, tab);
        }

        Blink(gui);
    }

    static readonly (KeyboardKey Left, KeyboardKey Right, TerminalModifiers Modifier)[] ModifierKeys =
    [
        (KeyboardKey.LeftShift, KeyboardKey.RightShift, TerminalModifiers.Shift),
        (KeyboardKey.LeftControl, KeyboardKey.RightControl, TerminalModifiers.Control),
        (KeyboardKey.LeftAlt, KeyboardKey.RightAlt, TerminalModifiers.Alt),
        (KeyboardKey.LeftSuper, KeyboardKey.RightSuper, TerminalModifiers.Super),
    ];

    static TerminalModifiers Modifiers(IInputHandler input)
    {
        var modifiers = TerminalModifiers.None;
        foreach (var (left, right, modifier) in ModifierKeys)
        {
            if (input.IsKeyDown(left) || input.IsKeyDown(right))
            {
                modifiers |= modifier;
            }
        }

        return modifiers;
    }
}
