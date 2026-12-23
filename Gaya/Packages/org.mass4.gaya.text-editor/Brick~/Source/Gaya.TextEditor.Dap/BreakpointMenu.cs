namespace Gaya.TextEditor.Dap;

/// <summary>What about a breakpoint the user edits in the box.</summary>
public enum BreakpointEdit
{
    /// <summary>The expression that must be true to stop.</summary>
    Condition,

    /// <summary>The expression on the hit count that must be true to stop.</summary>
    HitCount,

    /// <summary>The message to log instead of stopping.</summary>
    LogMessage,
}

/// <summary>
/// The menu of a line's breakpoint, opened by a secondary press on the editor's gutter, and the box that edits a breakpoint's
/// condition, hit count or log message. It draws in the workbench overlay slot.
/// </summary>
/// <param name="store">The breakpoints the menu and the box change.</param>
public sealed class BreakpointMenu(BreakpointStore store) : IChromeItem
{
    const string DialogId = "gaya.debug.breakpointEdit";
    const string MenuId = "gaya.debug.breakpointMenu";
    const float DialogWidth = 520f;

    string path = string.Empty;
    int line;
    bool menuOpen;
    bool editing;
    int? editedId;
    BreakpointEdit kind;
    string text = string.Empty;
    bool focus;

    /// <summary>Whether the menu of a line is open.</summary>
    public bool IsMenuOpen => menuOpen;

    /// <summary>The file and one-based line the menu or the box is about.</summary>
    public (string Path, int Line) Target => (path, line);

    /// <summary>Whether the box is showing.</summary>
    public bool IsEditing => editing;

    /// <summary>What the box edits; meaningful while <see cref="IsEditing"/>.</summary>
    public BreakpointEdit EditKind => kind;

    /// <summary>The text in the box.</summary>
    public string Text
    {
        get => text;
        set => text = value;
    }

    /// <summary>Opens the menu of a line.</summary>
    /// <param name="file">The file.</param>
    /// <param name="oneBasedLine">The line.</param>
    public void Request(string file, int oneBasedLine)
    {
        path = file;
        line = oneBasedLine;
        menuOpen = true;
    }

    /// <summary>Opens the box on a line's breakpoint, which is added with the value the user types when the line has none.</summary>
    /// <param name="file">The file.</param>
    /// <param name="oneBasedLine">The line.</param>
    /// <param name="what">What to edit.</param>
    public void Edit(string file, int oneBasedLine, BreakpointEdit what)
    {
        path = file;
        line = oneBasedLine;
        kind = what;
        var existing = Existing();
        editedId = existing?.Id;
        text = existing is null ? string.Empty : what switch
        {
            BreakpointEdit.Condition => existing.Condition ?? string.Empty,
            BreakpointEdit.HitCount => existing.HitCondition ?? string.Empty,
            _ => existing.LogMessage ?? string.Empty,
        };
        editing = true;
        focus = true;
    }

    /// <summary>Applies the box's text to the breakpoint and closes the box.</summary>
    public void Apply()
    {
        var value = text.Trim();
        var current = editedId is { } id ? store.Find(id) : null;
        if (current is null)
        {
            store.Add(path, line,
                condition: kind == BreakpointEdit.Condition ? Blank(value) : null,
                hitCondition: kind == BreakpointEdit.HitCount ? Blank(value) : null,
                logMessage: kind == BreakpointEdit.LogMessage ? Blank(value) : null);
        }
        else
        {
            store.SetConditions(current.Id,
                kind == BreakpointEdit.Condition ? Blank(value) : current.Condition,
                kind == BreakpointEdit.HitCount ? Blank(value) : current.HitCondition,
                kind == BreakpointEdit.LogMessage ? Blank(value) : current.LogMessage);
        }

        editing = false;
    }

    /// <summary>Closes the box without changing anything.</summary>
    public void Cancel() => editing = false;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        gui.ContextMenu(ref menuOpen, Build, id: MenuId);
        if (!editing)
        {
            return;
        }

        var open = true;
        gui.Dialog(ref open, Title(), () => Body(gui), id: DialogId).Width(ThemeTokens.Current.Scale(DialogWidth));
        if (!open)
        {
            editing = false;
        }
    }

    void Build(ContextMenuBuilder menu)
    {
        var existing = Existing();
        if (existing is null)
        {
            menu.Item("Add Breakpoint", () => store.Add(path, line));
            menu.Item("Add Conditional Breakpoint...", () => Edit(path, line, BreakpointEdit.Condition));
            menu.Item("Add Logpoint...", () => Edit(path, line, BreakpointEdit.LogMessage));
            return;
        }

        menu.Item("Remove Breakpoint", () => store.Remove(existing.Id));
        menu.Item(existing.Enabled ? "Disable Breakpoint" : "Enable Breakpoint",
            () => store.SetEnabled(existing.Id, !existing.Enabled));
        menu.Separator();
        menu.Item("Edit Condition...", () => Edit(path, line, BreakpointEdit.Condition));
        menu.Item("Edit Hit Count...", () => Edit(path, line, BreakpointEdit.HitCount));
        menu.Item("Edit Log Message...", () => Edit(path, line, BreakpointEdit.LogMessage));
    }

    void Body(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(theme.Scale(theme.Gap)).Enter())
        {
            gui.Label($"{Path.GetFileName(path)}, line {line}", id: DialogId + "/where");
            var value = text;
            var field = gui.TextInput(ref value, Hint(), grabFocus: focus, id: DialogId + "/text");
            field.Width(Size.Expand());
            text = value;
            var ok = false;
            var cancel = false;
            using (gui.Node(Size.Expand(), Size.FitContent()).Direction(Axis.Horizontal).Gap(theme.Scale(theme.Gap))
                       .Enter())
            {
                ok = gui.Button("OK", classes: ["primary"], id: DialogId + "/ok");
                cancel = gui.Button("Cancel", id: DialogId + "/cancel");
            }

            if (gui.Pass != Pass.Pass2Render)
            {
                return;
            }

            focus = false;
            if (ok || field.Submitted)
            {
                Apply();
            }
            else if (cancel || (gui.HasFocus(field.Id) && gui.Input.IsKeyPressed(KeyboardKey.Escape)))
            {
                Cancel();
            }
        }
    }

    string Title() => kind switch
    {
        BreakpointEdit.Condition => "Breakpoint Condition",
        BreakpointEdit.HitCount => "Breakpoint Hit Count",
        _ => "Logpoint Message",
    };

    string Hint() => kind switch
    {
        BreakpointEdit.Condition => "Expression that must be true to stop, such as count > 3",
        BreakpointEdit.HitCount => "Hit count expression, such as 5 or > 10",
        _ => "Message to log, with {expressions} in braces; leave empty to stop",
    };

    SourceBreakpoint? Existing() => store.Get(path).FirstOrDefault(breakpoint => breakpoint.Line == line);

    static string? Blank(string value) => value.Length == 0 ? null : value;
}
