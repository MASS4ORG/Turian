using System.Numerics;
using System.Text;

namespace Gaya.Sdk;

/// <summary>Pointer and keyboard selection of <see cref="ConsoleView"/>.</summary>
public sealed partial class ConsoleView
{
    const float DragThreshold = 4f;
    const string WordPunctuation = "_-./\\:~$@+%#=?&";

    // Lines are counted from the first ever shown, so a selection stays on its text while old lines are dropped.
    ((long Line, int Column) Anchor, (long Line, int Column) Caret)? selection;
    (long Line, int Column) anchor;
    ConsoleLink? pressedLink;
    ConsoleLink? pending;
    Vector2 pressedAt;
    bool selecting;

    ((long Line, int Column) Start, (long Line, int Column) End)? Ordered =>
        selection is var (from, to)
            ? Comparer<(long, int)>.Default.Compare(from, to) <= 0 ? (from, to) : (to, from)
            : null;

    // Drops what fell off the front of the log, or all of it once the log was replaced.
    void Keep(int count, long firstLineNumber)
    {
        if (selection is null)
        {
            return;
        }

        var (start, end) = Ordered!.Value;
        if (end.Line < firstLineNumber || end.Line >= firstLineNumber + count)
        {
            selection = null;
            selecting = false;
        }
        else if (start.Line < firstLineNumber)
        {
            selection = ((firstLineNumber, 0), end);
            anchor = (firstLineNumber, 0);
        }
    }

    (int Start, int End)? SelectedColumns(long line, int length)
    {
        if (Ordered is not var (start, end) || line < start.Line || line > end.Line)
        {
            return null;
        }

        return (line == start.Line ? Math.Min(start.Column, length) : 0,
            line == end.Line ? Math.Min(end.Column, length) : length + 1);
    }

    void Select((long Line, int Column) from, (long Line, int Column) to) =>
        selection = from == to ? null : (from, to);

    void SelectAll(IReadOnlyList<ConsoleLine> lines, long firstLineNumber)
    {
        if (lines.Count > 0)
        {
            Select((firstLineNumber, 0), (firstLineNumber + lines.Count - 1, lines[^1].Text.Length));
        }
    }

    void Copy(Gui gui, IReadOnlyList<ConsoleLine> lines, long firstLineNumber)
    {
        if (Ordered is not var (start, end) || !gui.Platform.TryGet<IClipboard>(out var clipboard) || clipboard is null)
        {
            return;
        }

        var copied = new StringBuilder();
        var first = (int)Math.Max(0, start.Line - firstLineNumber);
        var last = (int)Math.Min(lines.Count - 1, end.Line - firstLineNumber);
        for (var index = first; index <= last; index++)
        {
            var text = lines[index].Text;
            var (from, to) = SelectedColumns(firstLineNumber + index, text.Length) ?? default;
            copied.Append(text, from, Math.Min(to, text.Length) - from);
            if (index < last)
            {
                copied.Append('\n');
            }
        }

        clipboard.SetClipboardText(copied.ToString());
    }

    // Handles the frame's pointer and keys and returns the link under the pointer.
    ConsoleLink? Interact(Gui gui, LayoutNode viewport, Rect content, string id, IReadOnlyList<ConsoleLine> lines,
        long firstLineNumber)
    {
        gui.Focus.RegisterFocusableControl(id, viewport.Parent?.Id, true, true, viewport.Center);
        var interactable = gui.GetInteractable(viewport);
        var mouse = viewport.ScreenToLocal(gui.Input.MousePosition);
        var hot = interactable.OnHover() ? LinkAt(content, mouse, lines) : null;
        if (interactable.OnHover())
        {
            gui.RequestCursor(hot is null ? PointerCursor.Text : PointerCursor.Hand);
        }

        LeftButton(gui, interactable, content, mouse, id, viewport.Rect, lines, firstLineNumber, hot);
        if (interactable.OnClick(MouseButton.Right))
        {
            OpenMenu(gui, id, hot);
        }

        if (gui.HasFocus(id))
        {
            Keys(gui, lines, firstLineNumber);
        }

        chosen ??= pending;
        pending = null;
        return hot;
    }

    // A press selects, holding it drags, and letting go opens the pressed link.
    void LeftButton(Gui gui, InteractableElement interactable, Rect content, Vector2 mouse, string id, Rect viewport,
        IReadOnlyList<ConsoleLine> lines, long firstLineNumber, ConsoleLink? hot)
    {
        if (!selecting && OnScrollbar(gui.GetScrollState(id)))
        {
            pressedLink = null;
        }
        else if (interactable.OnHold())
        {
            if (interactable.OnClick(out var clicks))
            {
                gui.RequestFocus(id, FocusReason.Mouse);
                Press(gui, content, mouse, lines, firstLineNumber, clicks, hot);
            }
            else if (selecting)
            {
                Drag(gui, viewport, content, id, mouse, lines, firstLineNumber);
            }
        }
        else if (!gui.Input.IsMouseButtonDown(MouseButton.Left))
        {
            Release();
        }
    }

    static bool OnScrollbar(ScrollState? scroll) => scroll is not null && (scroll.IsDraggingScrollbarX
        || scroll.IsDraggingScrollbarY || scroll.IsVerticalScrollbarHovered || scroll.IsHorizontalScrollbarHovered);

    void Release()
    {
        chosen = pressedLink;
        pressedLink = null;
        selecting = false;
    }

    void OpenMenu(Gui gui, string id, ConsoleLink? hot)
    {
        gui.RequestFocus(id, FocusReason.Mouse);
        menuLink = hot;
        menuOpen = true;
        gui.RequestFrame();
    }

    void Press(Gui gui, Rect content, Vector2 mouse, IReadOnlyList<ConsoleLine> lines, long firstLineNumber,
        int clicks, ConsoleLink? hot)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var (row, column) = CaretAt(content, mouse, lines);
        var line = firstLineNumber + row;
        var text = lines[row].Text;
        var extend = Shift(gui.Input);
        // The click counter only watches time; a click elsewhere starts over.
        clicks = Vector2.Distance(mouse, pressedAt) > DragThreshold ? 1 : clicks;
        pressedAt = mouse;
        pressedLink = clicks == 1 && !extend ? hot : null;
        selecting = clicks == 1;
        SelectByClicks(clicks, line, text, column, extend);
        gui.RequestFrame();
    }

    // One click places the caret, a second takes the word and a third the line.
    void SelectByClicks(int clicks, long line, string text, int column, bool extend)
    {
        if (clicks >= 3)
        {
            Select((line, 0), (line, text.Length));
        }
        else if (clicks == 2)
        {
            SelectWord(line, text, column);
        }
        else
        {
            anchor = extend && selection is { } current ? current.Anchor : (line, column);
            Select(anchor, (line, column));
        }
    }

    static bool Shift(IInputHandler input) =>
        input.IsKeyDown(KeyboardKey.LeftShift) || input.IsKeyDown(KeyboardKey.RightShift);

    void SelectWord(long line, string text, int column)
    {
        var start = Math.Min(column, text.Length);
        var end = start;
        while (start > 0 && IsWord(text[start - 1]))
        {
            start--;
        }

        while (end < text.Length && IsWord(text[end]))
        {
            end++;
        }

        Select((line, start), (line, end));
    }

    void Drag(Gui gui, Rect viewport, Rect content, string id, Vector2 mouse, IReadOnlyList<ConsoleLine> lines,
        long firstLineNumber)
    {
        if (lines.Count == 0 || (pressedLink is not null && Vector2.Distance(mouse, pressedAt) <= DragThreshold))
        {
            return;
        }

        pressedLink = null;
        var (row, column) = CaretAt(content, mouse, lines);
        Select(anchor, (firstLineNumber + row, column));

        var step = new Vector2(
            Beyond(mouse.X, viewport.X, viewport.W, Metrics.CellWidth * 3f),
            Beyond(mouse.Y, viewport.Y, viewport.H, Metrics.RowHeight));
        if (step != Vector2.Zero)
        {
            gui.ScrollBy(id, step);
        }

        gui.RequestFrame();
    }

    // How far to scroll on one axis while a drag is outside the viewport.
    static float Beyond(float pointer, float start, float length, float step) =>
        pointer < start ? -step : pointer > start + length ? step : 0f;

    void Keys(Gui gui, IReadOnlyList<ConsoleLine> lines, long firstLineNumber)
    {
        if (gui.Input.IsKeyPressed(KeyboardKey.Escape))
        {
            selection = null;
            return;
        }

        if (!gui.Input.IsKeyDown(KeyboardKey.LeftControl) && !gui.Input.IsKeyDown(KeyboardKey.RightControl))
        {
            return;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.A))
        {
            SelectAll(lines, firstLineNumber);
            gui.RequestFrame();
        }
        else if (gui.Input.IsKeyPressed(KeyboardKey.C) && (!CopyNeedsShift || Shift(gui.Input)))
        {
            Copy(gui, lines, firstLineNumber);
        }
    }

    static bool IsWord(char character) => char.IsLetterOrDigit(character) || WordPunctuation.Contains(character);

    // The insertion point nearest the pointer; above the first line is its start, below the last its end.
    (int Row, int Column) CaretAt(Rect content, Vector2 mouse, IReadOnlyList<ConsoleLine> lines)
    {
        var row = (int)MathF.Floor((mouse.Y - content.Y) / Metrics.RowHeight);
        if (row < 0)
        {
            return (0, 0);
        }

        if (row >= lines.Count)
        {
            return (lines.Count - 1, lines[^1].Text.Length);
        }

        var column = (int)MathF.Round((mouse.X - content.X) / Metrics.CellWidth);
        return (row, Math.Clamp(column, 0, lines[row].Text.Length));
    }

    ConsoleLink? LinkAt(Rect content, Vector2 mouse, IReadOnlyList<ConsoleLine> lines)
    {
        var row = (int)MathF.Floor((mouse.Y - content.Y) / Metrics.RowHeight);
        var column = (int)MathF.Floor((mouse.X - content.X) / Metrics.CellWidth);
        return row < 0 || row >= lines.Count
            ? null
            : lines[row].Links.FirstOrDefault(link => column >= link.Start && column < link.Start + link.Length);
    }
}
