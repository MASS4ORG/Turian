using System.Numerics;

namespace Gaya.Terminal;

/// <summary>Selection, wheel, links, the history's scrollbar and the pointer events a program asked for.</summary>
sealed partial class TerminalView
{
    const double ClickSeconds = 0.45;
    const int WheelLines = 3;

    static readonly (MouseButton Button, TerminalMouseButton Terminal)[] Buttons =
    [
        (MouseButton.Left, TerminalMouseButton.Left),
        (MouseButton.Right, TerminalMouseButton.Right),
        (MouseButton.Middle, TerminalMouseButton.Middle),
    ];

    readonly ScrollState _bar = new() { IsScrollingY = true, ShowScrollbarY = true };
    readonly List<(MouseButton Button, TerminalMouseButton Terminal)> _reported = [];
    ConsoleLink? _menuLink;
    (int Column, int Row) _pressed;
    (int Column, int Row) _dragged;
    double _pressedAt = double.MinValue;
    Vector2 _pointer;
    (TerminalFrame Frame, int Row, IReadOnlyList<TerminalRowLink> Links)? _links;
    int _clicks;
    bool _selecting;

    static float BarWidth => ThemeTokens.Current.RowHeight / 2f;

    // Handles the frame's pointer and returns the link under it.
    (TerminalRowLink Link, int Row)? Mouse(Gui gui, LayoutNode node, TerminalTab tab, TerminalFrame frame,
        ConsoleMetrics metrics)
    {
        var input = gui.Input;
        var mouse = node.ScreenToLocal(input.MousePosition);
        var hover = gui.GetInteractable(node).OnHover();
        var moved = mouse != _pointer;
        _pointer = mouse;
        var cell = CellAt(mouse, frame, metrics);

        TakeFocus(gui, hover);
        if (DragBar(gui, node, tab, frame, metrics, mouse, hover))
        {
            return null;
        }

        var modifiers = Modifiers(input);
        var tracking = Tracking(tab, modifiers);
        var hot = hover ? Hover(gui, tab, frame, cell, metrics, modifiers, tracking) : null;
        if (hot is { } link && ClicksLink(input, modifiers))
        {
            open(gui, link.Link.Link);
        }
        else if (tracking || _reported.Count > 0)
        {
            Report(input, tab, cell, metrics, modifiers, hover, moved);
        }
        else
        {
            Local(gui, node, tab, cell, mouse, hover, modifiers, hot?.Link.Link);
        }

        return hot;
    }

    static bool ClicksLink(IInputHandler input, TerminalModifiers modifiers) =>
        Follows(modifiers) && input.IsMouseButtonPressed(MouseButton.Left);

    // The pointer of a program that does not track it: selection and the context menu.
    void Local(Gui gui, LayoutNode node, TerminalTab tab, (int Column, int Row) cell, Vector2 mouse, bool hover,
        TerminalModifiers modifiers, ConsoleLink? link)
    {
        Select(gui, node, tab, cell, mouse, hover, modifiers.HasFlag(TerminalModifiers.Shift));
        if (hover && gui.Input.IsMouseButtonPressed(MouseButton.Right))
        {
            OpenMenu(gui, link);
        }
    }

    // Ctrl, or Command on macOS, turns a click into following the link.
    static bool Follows(TerminalModifiers modifiers) =>
        modifiers.HasFlag(Mac ? TerminalModifiers.Super : TerminalModifiers.Control);

    // What the pointer does over the grid without a button: scrolling, and pointing at a link.
    (TerminalRowLink Link, int Row)? Hover(Gui gui, TerminalTab tab, TerminalFrame frame, (int Column, int Row) cell,
        ConsoleMetrics metrics, TerminalModifiers modifiers, bool tracking)
    {
        if (gui.Input.MouseWheelDelta != 0f)
        {
            Wheel(gui, tab, cell, metrics, modifiers, tracking);
        }

        var hot = LinkAt(tab, frame, cell);
        Point(gui, hot?.Link, Follows(modifiers), tracking);
        return hot;
    }

    // Any button pressed over the grid gives the terminal the keyboard.
    static void TakeFocus(Gui gui, bool hover)
    {
        if (hover && Buttons.Any(button => gui.Input.IsMouseButtonPressed(button.Button)))
        {
            gui.RequestFocus(Id, FocusReason.Mouse);
        }
    }

    (int Column, int Row) CellAt(Vector2 mouse, TerminalFrame frame, ConsoleMetrics metrics) => (
        Math.Clamp((int)MathF.Floor((mouse.X - Origin.X) / metrics.CellWidth), 0, frame.Columns - 1),
        Math.Clamp((int)MathF.Floor((mouse.Y - Origin.Y) / metrics.RowHeight), 0, frame.RowCount - 1));

    // Shift takes the pointer back from a program that tracks it.
    static bool Tracking(TerminalTab tab, TerminalModifiers modifiers) => tab.Session.IsRunning
        && tab.Session.Screen.MouseTracking && !modifiers.HasFlag(TerminalModifiers.Shift);

    // The cursor's shape and, over a link whose text hides it, the target.
    static void Point(Gui gui, TerminalRowLink? hot, bool follow, bool tracking)
    {
        var plain = tracking ? PointerCursor.Default : PointerCursor.Text;
        gui.RequestCursor(hot is not null && follow ? PointerCursor.Hand : plain);
        if (hot is { Named: true })
        {
            gui.Tooltip(hot.Link.Target, id: Id + "/link", maxWidth: ThemeTokens.Current.DialogWidth);
        }
    }

    void OpenMenu(Gui gui, ConsoleLink? link)
    {
        _menuLink = link;
        _menuOpen = true;
        gui.RequestFrame();
    }

    void Select(Gui gui, LayoutNode node, TerminalTab tab, (int Column, int Row) cell, Vector2 mouse, bool hover,
        bool shift)
    {
        var input = gui.Input;
        if (hover && input.IsMouseButtonPressed(MouseButton.Left))
        {
            Press(gui, tab, cell, shift);
        }
        else if (_selecting && input.IsMouseButtonDown(MouseButton.Left))
        {
            Drag(gui, node.Rect, tab, cell, mouse.Y);
        }
        else
        {
            _selecting = false;
        }
    }

    // One press starts a selection, a second takes the word and a third the line.
    void Press(Gui gui, TerminalTab tab, (int Column, int Row) cell, bool shift)
    {
        var screen = tab.Session.Screen;
        var again = gui.Clock.Elapsed - _pressedAt < ClickSeconds && cell == _pressed;
        _clicks = again ? _clicks % 3 + 1 : 1;
        _pressedAt = gui.Clock.Elapsed;
        _pressed = _dragged = cell;
        _selecting = _clicks == 1;
        if (_clicks == 2)
        {
            screen.SelectWord(cell.Column, cell.Row);
        }
        else if (_clicks == 3)
        {
            screen.SelectLine(cell.Column, cell.Row);
        }
        else if (shift && screen.HasSelection)
        {
            screen.ExtendSelection(cell.Column, cell.Row);
        }
        else
        {
            screen.BeginSelection(cell.Column, cell.Row);
        }

        Changed(gui, tab);
    }

    // Outside the grid the history scrolls under the pointer.
    void Drag(Gui gui, Rect grid, TerminalTab tab, (int Column, int Row) cell, float y)
    {
        var screen = tab.Session.Screen;
        var beyond = y < grid.Y ? -1 : y > grid.Y + grid.H ? 1 : 0;
        if (beyond != 0)
        {
            screen.Scroll(beyond);
            gui.RequestFrameIn(0.05);
        }

        if (cell != _dragged || beyond != 0)
        {
            _dragged = cell;
            screen.ExtendSelection(cell.Column, cell.Row);
            Changed(gui, tab);
        }
    }

    // Sends the pointer to a program that tracks it, releases included even outside the panel.
    void Report(IInputHandler input, TerminalTab tab, (int Column, int Row) cell, ConsoleMetrics metrics,
        TerminalModifiers modifiers, bool hover, bool moved)
    {
        foreach (var button in Buttons)
        {
            ReportButton(input, tab, button, cell, metrics, modifiers, hover);
        }

        if (moved && (hover || _reported.Count > 0))
        {
            var held = _reported.Count > 0 ? _reported[0].Terminal : TerminalMouseButton.None;
            Send(tab, TerminalMouseAction.Motion, held, cell, metrics, modifiers);
        }
    }

    void ReportButton(IInputHandler input, TerminalTab tab, (MouseButton Button, TerminalMouseButton Terminal) button,
        (int Column, int Row) cell, ConsoleMetrics metrics, TerminalModifiers modifiers, bool hover)
    {
        if (hover && input.IsMouseButtonPressed(button.Button))
        {
            _reported.Add(button);
            Send(tab, TerminalMouseAction.Press, button.Terminal, cell, metrics, modifiers);
        }
        else if (_reported.Contains(button) && !input.IsMouseButtonDown(button.Button))
        {
            _reported.Remove(button);
            Send(tab, TerminalMouseAction.Release, button.Terminal, cell, metrics, modifiers);
        }
    }

    void Send(TerminalTab tab, TerminalMouseAction action, TerminalMouseButton button, (int Column, int Row) cell,
        ConsoleMetrics metrics, TerminalModifiers modifiers)
    {
        // The encoder counts whole pixels, so the middle of the cell avoids drift from a fractional cell width.
        var x = (cell.Column + 0.5f) * CellPixels(metrics.CellWidth);
        var y = (cell.Row + 0.5f) * CellPixels(metrics.RowHeight);
        tab.Session.Send(tab.Session.Screen.EncodeMouse(action, button, modifiers, x, y, _reported.Count > 0));
    }

    void Wheel(Gui gui, TerminalTab tab, (int Column, int Row) cell, ConsoleMetrics metrics,
        TerminalModifiers modifiers, bool tracking)
    {
        var delta = gui.Input.MouseWheelDelta;
        var notches = Math.Max(1, (int)MathF.Round(MathF.Abs(delta)));
        var up = delta > 0f;
        if (tracking)
        {
            for (var i = 0; i < notches; i++)
            {
                Send(tab, TerminalMouseAction.Press,
                    up ? TerminalMouseButton.WheelUp : TerminalMouseButton.WheelDown, cell, metrics, modifiers);
            }
        }
        else if (tab.Session.Screen.AlternateScreen)
        {
            var arrow = tab.Session.Screen.EncodeKey(
                up ? TerminalKey.ArrowUp : TerminalKey.ArrowDown, TerminalModifiers.None);
            for (var i = 0; i < notches * WheelLines; i++)
            {
                tab.Session.Send(arrow);
            }
        }
        else
        {
            tab.Session.Screen.Scroll((up ? -1 : 1) * notches * WheelLines);
            Changed(gui, tab);
        }
    }

    // Links are only searched for in the row under the pointer, once per frame content.
    (TerminalRowLink Link, int Row)? LinkAt(TerminalTab tab, TerminalFrame frame, (int Column, int Row) cell)
    {
        if (_links is not { } found || found.Frame != frame || found.Row != cell.Row)
        {
            _links = found = (frame, cell.Row,
                TerminalLinks.Find(frame.Rows[cell.Row], tab.Session.WorkingDirectory));
        }

        var link = found.Links.FirstOrDefault(at => cell.Column >= at.Start && cell.Column < at.End);
        return link is null ? null : (link, cell.Row);
    }

    void Underline(Gui gui, (TerminalRowLink Link, int Row) hot, ConsoleMetrics metrics) =>
        gui.DrawRect(new Rect(Origin.X + hot.Link.Start * metrics.CellWidth,
            Origin.Y + (hot.Row + 1) * metrics.RowHeight - 2f,
            (hot.Link.End - hot.Link.Start) * metrics.CellWidth, 1f), ThemeTokens.Current.Link);

    bool Describe(TerminalFrame frame, ConsoleMetrics metrics)
    {
        var scroll = frame.Scrollbar;
        _bar.ScrollbarThickness = BarWidth;
        _bar.ContentSize = new Vector2(0f, scroll.Total * metrics.RowHeight);
        _bar.ViewportSize = new Vector2(0f, scroll.Visible * metrics.RowHeight);
        if (!_bar.IsDraggingScrollbarY)
        {
            _bar.ScrollOffset = new Vector2(0f, scroll.Offset * metrics.RowHeight);
        }

        return scroll.Total > scroll.Visible;
    }

    bool DragBar(Gui gui, LayoutNode node, TerminalTab tab, TerminalFrame frame, ConsoleMetrics metrics, Vector2 mouse,
        bool hover)
    {
        if (!Describe(frame, metrics))
        {
            _bar.IsDraggingScrollbarY = _bar.IsVerticalScrollbarHovered = false;
            return false;
        }

        var (track, thumb) = _bar.CalculateVerticalScrollbar(node.Rect);
        var over = hover && track.Contains(mouse);
        _bar.IsVerticalScrollbarHovered = over && thumb.Contains(mouse);
        if (over && gui.Input.IsMouseButtonPressed(MouseButton.Left))
        {
            GrabBar(gui, tab, frame, thumb, mouse);
        }

        if (!_bar.IsDraggingScrollbarY)
        {
            return over;
        }

        DragThumb(gui, node, tab, metrics, mouse);
        return true;
    }

    // A press on the thumb drags it; one beside it pages towards the pointer.
    void GrabBar(Gui gui, TerminalTab tab, TerminalFrame frame, Rect thumb, Vector2 mouse)
    {
        if (thumb.Contains(mouse))
        {
            _bar.IsDraggingScrollbarY = true;
            _bar.DragStartMousePos = mouse;
            _bar.DragStartScrollOffset = _bar.ScrollOffset;
        }
        else
        {
            var page = (int)frame.Scrollbar.Visible;
            tab.Session.Screen.Scroll(mouse.Y < thumb.Y ? -page : page);
            Changed(gui, tab);
        }
    }

    void DragThumb(Gui gui, LayoutNode node, TerminalTab tab, ConsoleMetrics metrics, Vector2 mouse)
    {
        _bar.IsDraggingScrollbarY = gui.Input.IsMouseButtonDown(MouseButton.Left);
        if (_bar.IsDraggingScrollbarY)
        {
            _bar.HandleVerticalScrollbarDrag(mouse, node.Rect);
            tab.Session.Screen.ScrollTo((long)MathF.Round(_bar.ScrollOffset.Y / metrics.RowHeight));
            Changed(gui, tab);
        }
    }

    void Scrollbar(Gui gui, LayoutNode node, TerminalFrame frame, ConsoleMetrics metrics)
    {
        if (!Describe(frame, metrics))
        {
            return;
        }

        var (track, thumb) = _bar.CalculateVerticalScrollbar(node.Rect);
        var state = _bar.IsDraggingScrollbarY ? StyleState.Active
            : _bar.IsVerticalScrollbarHovered ? StyleState.Hover : StyleState.None;
        if (gui.ScrollbarRenderer?.Draw(gui, node, Axis.Vertical, track, thumb, state) != true)
        {
            gui.DrawRect(thumb, ThemeTokens.Current.Selection, 3f);
        }
    }
}
