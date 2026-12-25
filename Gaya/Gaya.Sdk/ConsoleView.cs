using System.Numerics;
using static Gaya.ShellText;

namespace Gaya.Sdk;

/// <summary>
/// The retained state of a read-only console log: only the visible rows are drawn, the newest line is followed until
/// the user scrolls up, text is selected and copied with mouse and keyboard, and links are clicked.
/// </summary>
public sealed partial class ConsoleView
{
    bool followTail = true;
    bool menuOpen;
    float priorMax;
    ConsoleLink? menuLink;
    ConsoleLink? chosen;

    /// <summary>Translates the context menu's labels; null leaves them in English.</summary>
    public Func<string, string>? Translate { get; set; }

    /// <summary>Whether copying takes Ctrl+Shift+C, which leaves Ctrl+C to the owner.</summary>
    public bool CopyNeedsShift { get; init; }

    /// <summary>Adds the owner's items to the end of the context menu.</summary>
    public Action<ContextMenuBuilder>? Menu { get; set; }

    /// <summary>The grid of the last rendered frame.</summary>
    public ConsoleMetrics Metrics { get; private set; }

    string T(string source) => Translate?.Invoke(source) ?? source;

    /// <summary>Forgets the selection and follows the newest line again, for when the view shows another log.</summary>
    public void Reset()
    {
        followTail = true;
        priorMax = 0f;
        menuOpen = false;
        selection = null;
        pressedLink = null;
        selecting = false;
    }

    /// <summary>Draws the log filling the current node. Call in both passes with the same lines.</summary>
    /// <param name="gui">The GUI context.</param>
    /// <param name="id">The id of the scrolling node; its content is <c>{id}/content</c>.</param>
    /// <param name="lines">The lines, oldest first.</param>
    /// <param name="size">Logical font size, with the user's text scale already applied.</param>
    /// <param name="ink">The color of a line's unstyled text by index; null uses the theme's ink.</param>
    /// <param name="firstLineNumber">Lines dropped before the first one, so a selection stays on its text.</param>
    /// <returns>The link the user asked to open, or null.</returns>
    public ConsoleLink? Render(Gui gui, string id, IReadOnlyList<ConsoleLine> lines, float size,
        Func<int, Color>? ink = null, long firstLineNumber = 0)
    {
        ArgumentNullException.ThrowIfNull(gui);
        ArgumentNullException.ThrowIfNull(lines);

        chosen = null;
        if (gui.Pass == Pass.Pass1Build)
        {
            Keep(lines.Count, firstLineNumber);
        }

        using (gui.Node(-1, -1, id).Expand().Enter())
        {
            var viewport = gui.CurrentNode;
            gui.Scroll();
            var metrics = Metrics = ConsoleMetrics.From(gui, size);
            var columns = 0;
            for (var index = 0; index < lines.Count; index++)
            {
                columns = Math.Max(columns, lines[index].Text.Length);
            }

            var width = (Math.Min(columns, ConsoleRowPainter.MaxColumns) + 1) * metrics.CellWidth;
            using (gui.Node(width, lines.Count * metrics.RowHeight, id + "/content").Enter())
            {
                if (gui.Pass == Pass.Pass2Render)
                {
                    var content = gui.CurrentNode.Rect;
                    var hot = Interact(gui, viewport, content, id, lines, firstLineNumber);
                    Paint(gui, viewport.Rect, content, lines, ink, firstLineNumber, hot);
                }
            }

            if (gui.Pass == Pass.Pass2Render)
            {
                FollowTail(gui, id);
            }
        }

        gui.ContextMenu(ref menuOpen, menu => BuildMenu(gui, menu, lines, firstLineNumber), id: id + "/menu");
        return chosen;
    }

    void Paint(Gui gui, Rect viewport, Rect content, IReadOnlyList<ConsoleLine> lines, Func<int, Color>? ink,
        long firstLineNumber, ConsoleLink? hot)
    {
        var height = Metrics.RowHeight;
        var first = Math.Clamp((int)((viewport.Y - content.Y) / height), 0, lines.Count);
        var end = Math.Clamp(first + (int)(viewport.H / height) + 2, first, lines.Count);
        for (var index = first; index < end; index++)
        {
            ConsoleRowPainter.Paint(gui, lines[index], new Vector2(content.X, content.Y + index * height), Metrics,
                ink?.Invoke(index) ?? ThemeTokens.Current.Ink, hot,
                SelectedColumns(firstLineNumber + index, lines[index].Text.Length));
        }
    }

    // Keeps the view on the newest line until the user scrolls up, and resumes once they scroll back down.
    void FollowTail(Gui gui, string id)
    {
        if (gui.GetScrollState(id) is not { } state)
        {
            return;
        }

        var max = state.MaxScroll.Y;
        Follow(state.ScrollOffset.Y, max);
        if (followTail && !selecting)
        {
            var before = state.ScrollOffset.Y;
            gui.ScrollToBottom(id);
            if (MathF.Abs(before - state.ScrollOffset.Y) > 0.5f)
            {
                gui.RequestFrame();
            }
        }

        priorMax = max;
    }

    void Follow(float offset, float max)
    {
        if (max < 1f || MathF.Abs(offset - max) < 1f)
        {
            followTail = true;
        }
        else if (offset < priorMax - 1f)
        {
            followTail = false;
        }
    }

    void BuildMenu(Gui gui, ContextMenuBuilder menu, IReadOnlyList<ConsoleLine> lines, long firstLineNumber)
    {
        menu.Item(T(L("Copy")), () => Copy(gui, lines, firstLineNumber), selection is not null);
        menu.Item(T(L("Select All")), () => SelectAll(lines, firstLineNumber), lines.Count > 0);
        if (menuLink is { } link)
        {
            menu.Item(T(L("Open Link")), () =>
            {
                pending = link;
                gui.RequestFrame();
            });
        }

        Menu?.Invoke(menu);
    }
}
