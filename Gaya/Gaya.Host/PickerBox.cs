namespace Gaya.Host;

/// <summary>
/// A dialog with a query field over a filtered list, shared by the command palette and Go to File. The arrow and page
/// keys move the highlight, Enter or a click accepts a row, and Escape or a press outside closes the box.
/// </summary>
/// <param name="id">The dialog's node id, which prefixes the ids inside it.</param>
sealed class PickerBox(string id)
{
    const float DialogWidth = 560f;
    const float ListHeight = 320f;
    const int PageRows = 10;

    readonly TreeViewState list = new();
    IReadOnlyList<TreeItem> rows = [];
    string query = string.Empty;
    string? shownQuery;
    string? previousFocus;
    Action? accepted;
    bool drawn;
    bool restoreFocus;
    int selected;

    /// <summary>Whether the box is showing or about to.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Shows the box with an empty query, or closes it when it is showing.</summary>
    public void Toggle()
    {
        if (IsOpen)
        {
            Close();
        }
        else
        {
            Open();
        }
    }

    /// <summary>Shows the box with an empty query.</summary>
    public void Open()
    {
        IsOpen = true;
        query = string.Empty;
        shownQuery = null;
        accepted = null;
    }

    /// <summary>Hides the box.</summary>
    public void Close() => IsOpen = false;

    /// <summary>Draws the box while it is open; call it in both passes of every frame.</summary>
    /// <param name="gui">The GUI being drawn.</param>
    /// <param name="title">The dialog's title, already translated.</param>
    /// <param name="placeholder">The hint of the empty query field, already translated.</param>
    /// <param name="filter">The rows of a query; asked once a frame, so it has to cache.</param>
    /// <param name="accept">Runs the chosen row, a frame after the box closed and focus went back.</param>
    public void Render(Gui gui, string title, string placeholder, Func<string, IReadOnlyList<TreeItem>> filter,
        Action<TreeItem> accept)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(gui, filter);
        }
        else if (!drawn)
        {
            Settle(gui);
        }

        if (!drawn)
        {
            // Opened since the frame was built, so the box shows on the next one.
            if (IsOpen)
            {
                gui.RequestFrame();
            }

            return;
        }

        var open = true;
        gui.Dialog(ref open, title, () => Body(gui, placeholder, accept), id: id, closeOnClickOutside: true)
            .Width(ThemeTokens.Current.Scale(DialogWidth));
        if (!open)
        {
            Close();
        }

        if (!IsOpen)
        {
            gui.RequestFrame();
        }
    }

    // Decided once a frame so that both passes build the same nodes.
    void Prepare(Gui gui, Func<string, IReadOnlyList<TreeItem>> filter)
    {
        if (IsOpen && !drawn)
        {
            previousFocus = gui.Focus.CurrentFocusedId;
        }

        restoreFocus |= drawn && !IsOpen;
        drawn = IsOpen;
        if (!drawn)
        {
            return;
        }

        rows = filter(query);
        if (!string.Equals(query, shownQuery, StringComparison.Ordinal))
        {
            shownQuery = query;
            selected = 0;
            list.Reveal();
        }

        selected = Math.Clamp(selected, 0, Math.Max(0, rows.Count - 1));
    }

    // The frame after the box closed gives focus back; the one after that runs what was chosen, so it sees that focus.
    void Settle(Gui gui)
    {
        if (restoreFocus)
        {
            restoreFocus = false;
            if (previousFocus is { } previous)
            {
                gui.Focus.RequestFocus(previous);
            }
            else
            {
                gui.Focus.ClearFocus();
            }

            gui.RequestFrame();
        }
        else if (accepted is { } run)
        {
            accepted = null;
            run();
            gui.RequestFrame();
        }
    }

    void Body(Gui gui, string placeholder, Action<TreeItem> accept)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap)).Enter())
        {
            var field = gui.TextInput(ref query, placeholder, grabFocus: true, id: id + "/query");
            field.Width(Size.Expand());
            if (field.Changed)
            {
                gui.RequestFrame();
            }

            if (gui.Pass == Pass.Pass2Render && gui.HasFocus(field.Id))
            {
                Keys(gui, field.Submitted, accept);
            }

            using (gui.Node(Size.Expand(), theme.Scale(ListHeight)).Enter())
            {
                list.SelectedId = selected < rows.Count ? rows[selected].Id : null;
                gui.TreeView(list, rows, click =>
                {
                    if (click.Button == MouseButton.Left)
                    {
                        Accept(gui, click.Item, accept);
                    }
                }, id: id + "/list");
            }
        }
    }

    void Keys(Gui gui, bool submitted, Action<TreeItem> accept)
    {
        var step = Step(gui.Input);
        if (step != 0)
        {
            selected = Math.Clamp(selected + step, 0, Math.Max(0, rows.Count - 1));
            list.Reveal();
            gui.RequestFrame();
        }
        else if (submitted && selected < rows.Count)
        {
            Accept(gui, rows[selected], accept);
        }
    }

    static int Step(IInputHandler input) =>
        input.IsKeyPressed(KeyboardKey.Down) ? 1
        : input.IsKeyPressed(KeyboardKey.Up) ? -1
        : input.IsKeyPressed(KeyboardKey.PageDown) ? PageRows
        : input.IsKeyPressed(KeyboardKey.PageUp) ? -PageRows
        : 0;

    void Accept(Gui gui, TreeItem item, Action<TreeItem> accept)
    {
        accepted = () => accept(item);
        Close();
        gui.RequestFrame();
    }
}
