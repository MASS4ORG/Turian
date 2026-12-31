namespace Gaya.Plugin.Turian;

/// <summary>
/// The keybindings editor: every command that has a shortcut, grouped by the context it fires in,
/// with a filter box, in-place rebinding and a reset. Clicking a row's chord listens for the next key
/// sequence; a second stroke pressed within the arming window makes it a chord.
/// </summary>
/// <remarks>
/// Rebinding never refuses a sequence. A clash is reported on the row and in the footer instead, the
/// way an IDE does it, because the user often means to take a shortcut away from something else.
/// </remarks>
sealed class ShortcutsPanel(IShortcutService shortcuts, ICommandCatalog commands,
    IPanelAccessor panels, StudioLocalization? localization = null) : IPanel
{

    string filter = "";
    readonly StudioLocalization text = localization ?? new StudioLocalization();
    string? capturing;
    KeyStroke first = KeyStroke.None;

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(Theme.Gap).Padding(10f, 8f).Enter())
        {
            Header(gui);

            using (gui.Node().Expand().Direction(Axis.Vertical).Gap(2f).Enter())
            {
                gui.ScrollY();
                Rows(gui);
            }

            Footer(gui);
        }
    }

    void Header(Gui gui)
    {
        var height = Theme.RowHeight + Theme.Spacing;

        using (gui.Node(-1, height, "shortcuts/header").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Gap).Enter())
        {
            using (gui.Node(-1, height, "shortcuts/header/filter").Expand().Enter())
            {
                gui.TextInput(ref filter, placeholder: T("Search commands"),
                    id: "shortcuts/filter").ExpandWidth().Height(height).Padding(5);
            }

            if (StudioControls.SmallTextButton(gui, T("Reset All"), "shortcuts/resetAll"))
            {
                shortcuts.ResetAll();
                Cancel();
            }
        }
    }

    /// <summary>One group per context, global first, each headed by the panel the shortcuts belong to.</summary>
    void Rows(Gui gui)
    {
        var visible = shortcuts.Entries
            .GroupBy(entry => (entry.Context, entry.CommandId))
            .Where(command => command.Any(entry => Matches(entry, Title(entry.CommandId))))
            .GroupBy(command => command.Key.Context, StringComparer.Ordinal)
            .OrderBy(group => ShortcutContexts.IsGlobal(group.Key) ? 0 : 1)
            .ThenBy(group => group.Key, StringComparer.Ordinal);

        foreach (var group in visible)
        {
            GroupHeader(gui, ShortcutContexts.IsGlobal(group.Key) ? T("Global") : T(panels.Title(group.Key)));

            foreach (var command in group)
            {
                Row(gui, [.. command]);
            }
        }
    }

    static void GroupHeader(Gui gui, string label)
    {
        using (gui.Node(-1, Theme.HeaderHeight, $"shortcuts/group/{label}").ExpandWidth()
                   .AlignContentY(0.5f).Margin(0f, Theme.Gap, 0f, 0f).Enter())
        {
            gui.DrawText(label.ToUpperInvariant(), Theme.FontSizeTiny, Theme.InkDim, centerInRect: false);
        }
    }

    void Row(Gui gui, IReadOnlyList<ShortcutEntry> strokes)
    {
        var entry = strokes[0];
        var display = string.Join(" / ", strokes.Select(static s => s.Display).Where(static d => d.Length > 0));
        var id = $"shortcuts/row/{entry.CommandId}";
        var height = Theme.HeaderHeight;
        var clashes = shortcuts.Conflicts.Any(conflict => conflict.CommandIds.Contains(entry.CommandId));

        using (gui.Node(-1, height, id).ExpandWidth().Direction(Axis.Horizontal).Gap(6f)
                   .AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render && gui.GetInteractable().OnHover())
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            using (gui.Node(-1, height, $"{id}/label").Expand().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(Title(entry.CommandId),
                    color: clashes ? Theme.Error : Theme.Ink, centerInRect: false);
            }

            Chord(gui, entry.CommandId, display, $"{id}/chord", height);

            if (strokes.Any(static s => s.IsModified) && StudioControls.SmallTextButton(gui, T("Reset"), $"{id}/reset"))
            {
                shortcuts.Reset(entry.CommandId);
                Cancel();
            }
        }
    }

    /// <summary>
    /// The chord cell. While it is the capturing row it reads the keyboard directly: Escape cancels,
    /// Backspace clears the binding, and anything else is taken as the sequence.
    /// </summary>
    void Chord(Gui gui, string commandId, string display, string id, float height)
    {
        var listening = capturing == commandId;

        using (gui.Node(Theme.FieldWidth, height, id).BlockInput().AlignContentY(0.5f)
                   .AlignContentX(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();

            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(listening ? Theme.Accent : hot ? Theme.Border : Theme.Chrome, 3f);

                if (hot && interactable.OnClick())
                {
                    Begin(commandId);
                }

                if (listening)
                {
                    Capture(gui, commandId);
                }
            }

            gui.DrawText(Label(display, listening),
                color: listening ? Theme.Background : Theme.Ink);
        }
    }

    string Label(string display, bool listening)
    {
        if (!listening)
        {
            return display.Length > 0 ? display : "—";
        }

        return first.IsNone ? T("Press a key…") : text.T("{0}, …", first.ToString());
    }

    void Capture(Gui gui, string commandId)
    {
        if (gui.Input.IsKeyPressed(KeyboardKey.Escape))
        {
            Cancel();
            return;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.Backspace) && first.IsNone)
        {
            shortcuts.Rebind(commandId, KeyStroke.None);
            Cancel();
            return;
        }

        if (KeyStroke.Read(gui.Input) is not { } stroke)
        {
            return;
        }

        BindStroke(commandId, stroke);
    }

    void BindStroke(string commandId, KeyStroke stroke)
    {
        if (shortcuts.Entries.Any(entry => entry.CommandId == commandId && entry.Default.IsContinuous))
        {
            shortcuts.Rebind(commandId, stroke);
            Cancel();
            return;
        }

        // A stroke that is only modifiers arms nothing; a second stroke completes the chord the first
        // one started, which is how Ctrl+K Ctrl+S is entered.
        if (first.IsNone && stroke.Modifiers != KeyModifiers.None && shortcuts.Entries
                .Any(entry => entry.Effective is { Second: not null } binding && binding.Stroke == stroke))
        {
            first = stroke;
            return;
        }

        if (first.IsNone)
        {
            shortcuts.Rebind(commandId, stroke);
        }
        else
        {
            shortcuts.Rebind(commandId, first, stroke);
        }

        Cancel();
    }

    /// <summary>The clashes the whole list has, so the user sees a rebinding's cost without hunting.</summary>
    void Footer(Gui gui)
    {
        var conflicts = shortcuts.Conflicts;
        if (conflicts.Count == 0)
        {
            return;
        }

        using (gui.Node(-1, Theme.HeaderHeight, "shortcuts/conflicts").ExpandWidth()
                   .AlignContentY(0.5f).Enter())
        {
            gui.DrawText(
                text.T("{0, plural, one {# conflict} other {# conflicts}}: {1}", conflicts.Count,
                    string.Join(", ", conflicts.Take(3).Select(Describe))),
                Theme.FontSizeSmall, Theme.Error, centerInRect: false);
        }
    }

    string Describe(ShortcutConflict conflict) =>
        $"{conflict.Display} → {string.Join(" / ", conflict.CommandIds.Select(Title))}";

    void Begin(string commandId)
    {
        capturing = commandId;
        first = KeyStroke.None;
        shortcuts.IsCapturing = true;
    }

    void Cancel()
    {
        capturing = null;
        first = KeyStroke.None;
        shortcuts.IsCapturing = false;
    }

    string Title(string commandId) =>
        commands.Find(commandId) is { } command ? text.CommandTitle(command.Title) : commandId;

    string T(string source) => text.T(source);

    bool Matches(ShortcutEntry entry, string title) =>
        filter.Length == 0
        || title.Contains(filter, StringComparison.OrdinalIgnoreCase)
        || entry.Display.Contains(filter, StringComparison.OrdinalIgnoreCase);
}
