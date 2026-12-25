using System.Numerics;

namespace Gaya.Ai;

/// <summary>What happened in the composer this frame.</summary>
/// <param name="Submit">The key that sends was pressed.</param>
/// <param name="Recall">Up in an empty composer.</param>
readonly record struct ComposerResult(bool Submit, bool Recall);

/// <summary>How the composer looks and reacts this frame.</summary>
/// <param name="Placeholder">Shown while it is empty.</param>
/// <param name="GrabFocus">Whether it takes the keyboard.</param>
/// <param name="EnterSends">Whether Enter alone sends; Ctrl or Cmd with Enter always does.</param>
/// <param name="Formatted">Whether Markdown is drawn formatted.</param>
/// <param name="Keys">Sees the keys first and takes one by returning true.</param>
readonly record struct ComposerOptions(string Placeholder, bool GrabFocus, bool EnterSends = false,
    bool Formatted = false, Func<Gui, TextEditState, bool>? Keys = null);

/// <summary>
/// The message box: wrapped lines, a few at first and growing up to a limit. The toolkit's text area neither wraps nor
/// lets a key submit.
/// </summary>
static class Composer
{
    const int MinLines = 3;
    const int MaxLines = 8;

    sealed class Layout
    {
        public float Width = 200f;
        public bool Formatted;
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Gui, Layout> Layouts = [];

    // The one layout everything measures and draws with, so that the caret fits the formatted text.
    static TextLayout Lay(Gui gui, string text, float width, float size) =>
        Layouts.GetOrCreateValue(gui).Formatted
            ? gui.LayoutText(MessageFormat.Of(text, ThemeTokens.Current, gui.Fonts.ResolveRole(FontRole.Code)), width,
                size)
            : gui.LayoutPlainText(text, width, size);

    /// <summary>Draws the box.</summary>
    public static ComposerResult Draw(Gui gui, string id, ref string text, ComposerOptions options)
    {
        var theme = ThemeTokens.Current;
        var size = theme.Text(theme.FontSize + 1f);
        var padding = theme.Scale(8f);
        var layout = Layouts.GetOrCreateValue(gui);
        layout.Formatted = options.Formatted;
        var shown = text.Length == 0 ? " " : text;
        var line = size * 1.2f;
        var height = MathF.Ceiling(Math.Max(line * MinLines, TextHeight(gui, shown, layout.Width, size)));
        var result = new ComposerResult();
        using (gui.Node(-1, Math.Min(height, line * MaxLines) + padding * 2, id).ExpandWidth().Padding(padding)
                   .Enter())
        {
            var focused = gui.HasFocus(id + "/text");
            if (gui.Pass == Pass.Pass2Render)
            {
                var rect = gui.CurrentNode.Rect;
                gui.DrawRect(rect, theme.Field, theme.Scale(theme.Radius));
                var border = focused ? theme.Accent : theme.Border;
                gui.DrawRectBorder(rect, border, theme.Scale(1f), theme.Scale(theme.Radius));
            }

            using (gui.Node(-1, -1, id + "/scroll").Expand().Enter())
            {
                gui.ScrollY();
                using (gui.Node(-1, height, id + "/text").ExpandWidth().Enter())
                {
                    var node = gui.CurrentNode;
                    node.Cursor(PointerCursor.Text);
                    gui.RegisterFocusable(canReceiveFocus: true, isInteractable: true);
                    gui.Focus.RegisterTextInput(node.Id);
                    var state = TextEditor.State(gui, node.Id, text);
                    state.IsFocused = gui.HasFocus();
                    if (gui.Pass == Pass.Pass2Render)
                    {
                        layout.Width = Math.Max(50f, node.Rect.W);
                        if (options.GrabFocus)
                        {
                            gui.RequestFocus();
                            state.MoveTo(state.Text.Length, extend: false);
                        }

                        result = Input(gui, state, size, options);
                        Paint(gui, state, text.Length == 0 ? options.Placeholder : null, size, layout.Width);
                    }

                    text = state.Text;
                    if (text.Length > 0 && gui.Pass == Pass.Pass2Render)
                    {
                        gui.DrawTextLayout(Lay(gui, text, layout.Width, size), new(node.Rect.X, node.Rect.Y),
                            theme.Ink);
                    }
                }
            }
        }

        return result;
    }

    static float TextHeight(Gui gui, string text, float width, float size)
    {
        var layout = Lay(gui, text, width, size);
        return Math.Max(layout.Height, layout.CaretBounds(new TextCaret(text.Length, false)).Y + size * 1.2f);
    }

    static ComposerResult Input(Gui gui, TextEditState state, float size, ComposerOptions options)
    {
        Pointer(gui, state, size);
        if (!state.IsFocused || options.Keys?.Invoke(gui, state) == true)
        {
            return default;
        }

        return Keys(gui, state, size, options.EnterSends);
    }

    /// <summary>Whether Ctrl, or Cmd, is held.</summary>
    public static bool Command(IInputHandler input) =>
        input.IsKeyDown(KeyboardKey.LeftControl) || input.IsKeyDown(KeyboardKey.RightControl)
        || input.IsKeyDown(KeyboardKey.LeftSuper) || input.IsKeyDown(KeyboardKey.RightSuper);

    static ComposerResult Keys(Gui gui, TextEditState state, float size, bool enterSends)
    {
        var input = gui.Input;
        var shift = input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift);
        if (input.IsKeyPressed(KeyboardKey.Enter))
        {
            return Enter(gui, state, Command(input) || (enterSends && !shift));
        }

        if (input.IsKeyPressed(KeyboardKey.Up) && state.Text.Length == 0)
        {
            return new(false, true);
        }

        Edit(gui, state, size, shift);
        return default;
    }

    static ComposerResult Enter(Gui gui, TextEditState state, bool sends)
    {
        if (sends)
        {
            return new(true, false);
        }

        state.Insert("\n");
        gui.RequestFrame();
        return default;
    }

    static void Edit(Gui gui, TextEditState state, float size, bool shift)
    {
        var input = gui.Input;
        var before = state.CursorPosition;
        var vertical = input.IsKeyPressed(KeyboardKey.Up) ? -1 : input.IsKeyPressed(KeyboardKey.Down) ? 1 : 0;
        var was = state.Text;
        TextEditor.ProcessKeyboard(gui, state, multiline: true);
        if (vertical != 0 && state.Text.Length > 0)
        {
            MoveLine(gui, state, size, before, vertical, shift);
        }

        if (state.Text != was || state.CursorPosition != before)
        {
            gui.RequestFrame();
        }
    }

    // The editor moves by logical line; wrapped text needs the line on screen.
    static void MoveLine(Gui gui, TextEditState state, float size, int before, int vertical, bool shift)
    {
        var width = Layouts.GetOrCreateValue(gui).Width;
        var wrapped = Lay(gui, state.Text, width, size);
        var caret = wrapped.CaretBounds(new TextCaret(before, false));
        var y = caret.Y + caret.H / 2 + vertical * caret.H;
        var target = y < 0 ? 0 : y > wrapped.Height ? state.Text.Length : wrapped.CaretAt(new(caret.X, y)).Offset;
        state.MoveTo(target, extend: shift);
    }

    static void Pointer(Gui gui, TextEditState state, float size)
    {
        var interactable = gui.GetInteractable();
        var pressed = interactable.OnClick();
        if (pressed)
        {
            gui.RequestFocus(FocusReason.Mouse);
            state.IsSelecting = true;
        }

        if (state.IsSelecting && state.Text.Length > 0)
        {
            Drag(gui, state, size, pressed);
        }
    }

    // Places the caret at the press and selects while the button is held.
    static void Drag(Gui gui, TextEditState state, float size, bool pressed)
    {
        if (!pressed && !gui.Input.IsMouseButtonDown(MouseButton.Left))
        {
            state.IsSelecting = false;
            return;
        }

        var rect = gui.CurrentNode.Rect;
        var point = gui.LocalMousePosition - new Vector2(rect.X, rect.Y);
        var extend = !pressed || gui.Input.IsKeyDown(KeyboardKey.LeftShift);
        state.MoveTo(Lay(gui, state.Text, Math.Max(50f, rect.W), size).CaretAt(point).Offset, extend);
    }

    static void Selection(Gui gui, TextEditState state, TextLayout layout)
    {
        if (!state.IsFocused || !state.HasSelection || state.Text.Length == 0)
        {
            return;
        }

        var rect = gui.CurrentNode.Rect;
        foreach (var run in layout.RangeBounds(state.SelectionStart, state.SelectionEnd))
        {
            gui.DrawRect(new Rect(rect.X + run.X, rect.Y + run.Y, run.W, run.H), ThemeTokens.Current.Selection);
        }
    }

    // Selection, placeholder and caret; the text itself is its own node.
    static void Paint(Gui gui, TextEditState state, string? placeholder, float size, float width)
    {
        var theme = ThemeTokens.Current;
        var rect = gui.CurrentNode.Rect;
        var layout = Lay(gui, state.Text.Length == 0 ? " " : state.Text, width, size);
        Selection(gui, state, layout);
        if (placeholder is not null && state.Text.Length == 0)
        {
            var hint = gui.LayoutPlainText(placeholder, width, size);
            gui.DrawTextLayout(hint, new Vector2(rect.X, rect.Y), theme.InkFaint);
        }

        if (state.IsFocused)
        {
            var caret = layout.CaretBounds(new TextCaret(Math.Min(state.CursorPosition, state.Text.Length), false));
            gui.DrawRect(new Rect(rect.X + caret.X, rect.Y + caret.Y, theme.Scale(1.5f), caret.H), theme.Ink);
        }
    }
}
