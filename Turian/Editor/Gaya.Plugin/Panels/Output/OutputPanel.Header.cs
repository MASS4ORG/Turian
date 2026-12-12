namespace Gaya.Plugin.Turian;

sealed partial class OutputPanel
{
    const float headerMenuWidth = 210f;

    bool headerMenuOpen;
    Vector2 headerMenuPosition;

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        var theme = ThemeTokens.Current;
        var contentHeight = theme.Scale(11 * theme.RowHeight + 6f + 16f);
        var titleBar = theme.Scale(24f);

        using (gui.Node(theme.Scale(theme.HeaderHeight), -1, $"{context.PanelId}/tabMenu")
                   .ExpandHeight().AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            gui.RegisterFocusable();
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();

            if (gui.Pass == Pass.Pass2Render && hot)
            {
                gui.DrawBackgroundRect(theme.Hover);
            }

            TabMenu.DrawMenuIcon(gui, theme);

            var anchor = gui.CurrentNode.Rect;
            var focused = gui.HasFocus();
            if (gui.Pass == Pass.Pass2Render && focused)
            {
                gui.DrawRectBorder(anchor, theme.AccentFill);
            }

            var keyboardOpen = focused && (gui.Input.IsKeyPressed(KeyboardKey.Enter)
                || gui.Input.IsKeyPressed(KeyboardKey.Space));
            if (gui.Pass == Pass.Pass2Render && (interactable.OnClick() || keyboardOpen))
            {
                headerMenuPosition = TabMenu.Clamp(
                    new Vector2(anchor.X, anchor.Y + anchor.H),
                    theme.Scale(headerMenuWidth), contentHeight + titleBar, gui.RootNode!.Rect);
                headerMenuOpen = true;
            }
        }

        Action? export = null;
        gui.Popup(ref headerMenuOpen,
            () => export = HeaderPreferences(gui, context.Services.GetRequiredService<IEditorSettings>()),
            title: localization.T("Output"), position: headerMenuPosition)
            .Width(theme.Scale(headerMenuWidth)).Height(contentHeight + titleBar);
        if (export is not null)
        {
            headerMenuOpen = false;
            export();
        }
    }

    /// <summary>
    /// The preference rows themselves: the display toggles, the "clear on …" behaviors and the entry
    /// lines stepper. An edit writes into the settings object and reports the page so the value settles
    /// into the user's settings file — the same page the panel reads back.
    /// </summary>
    Action? HeaderPreferences(Gui gui, IEditorSettings editorSettings)
    {
        var theme = ThemeTokens.Current;
        var entryHeight = theme.Scale(theme.RowHeight);
        var size = theme.Text(11f);
        var changed = false;
        Action? export = null;

        using (gui.Node().Direction(Axis.Vertical).Gap(theme.Scale(2f)).Enter())
        {
            changed |= Toggle(gui, "showTimestamp", localization.T("Show Timestamp"), entryHeight,
                () => settings.ShowTimestamp, value => settings.ShowTimestamp = value);
            changed |= Toggle(gui, "monospace", localization.T("Monospace"), entryHeight,
                () => settings.Monospace, value => settings.Monospace = value);
            changed |= Toggle(gui, "showStudio", localization.T("Show Engine Logs"), entryHeight,
                () => settings.ShowEngineLogs, value => settings.ShowEngineLogs = value);
            var autoFollow = settings.AutoFollow;
            if (gui.Toggle(ref autoFollow, localization.T("Follow"), id: "output/preferences/autoFollow").Changed)
            {
                settings.AutoFollow = autoFollow;
                changed = true;
                followTail = settings.AutoFollow;
            }
            changed |= Toggle(gui, "clearOnPlay", localization.T("Clear on Play"), entryHeight,
                () => settings.ClearOnPlay, value => settings.ClearOnPlay = value);
            changed |= Toggle(gui, "clearOnBuild", localization.T("Clear on Build"), entryHeight,
                () => settings.ClearOnBuild, value => settings.ClearOnBuild = value);
            changed |= Toggle(gui, "clearOnRecompile", localization.T("Clear on Recompile"), entryHeight,
                () => settings.ClearOnRecompile, value => settings.ClearOnRecompile = value);

            using (gui.Node(-1, entryHeight + theme.Scale(6f), "gaya.turian.output/tabMenu/textSize")
                       .Direction(Axis.Horizontal).Gap(theme.Scale(6f)).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(localization.T("Text size"), size, theme.InkDim);
                if (StudioControls.SmallTextButton(gui, "−", "gaya.turian.output/tabMenu/textSizeMinus", theme.Scale(20f)))
                {
                    changed |= StepTextSize(settings, settings.TextSize - 1);
                }

                gui.DrawText(settings.TextSize.ToString(CultureInfo.InvariantCulture), size, theme.Ink);
                if (StudioControls.SmallTextButton(gui, "+", "gaya.turian.output/tabMenu/textSizePlus", theme.Scale(20f)))
                {
                    changed |= StepTextSize(settings, settings.TextSize + 1);
                }
            }

            using (gui.Node(-1, entryHeight + theme.Scale(6f), "gaya.turian.output/tabMenu/entry")
                       .Direction(Axis.Horizontal).Gap(theme.Scale(6f)).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(localization.T("Entry lines"), size, theme.InkDim);
                if (StudioControls.SmallTextButton(gui, "−", "gaya.turian.output/tabMenu/minus", theme.Scale(20f)))
                {
                    changed |= StepEntryLines(settings, settings.EntryLines - 1);
                }

                gui.DrawText(settings.EntryLines.ToString(CultureInfo.InvariantCulture), size, theme.Ink);
                if (StudioControls.SmallTextButton(gui, "+", "gaya.turian.output/tabMenu/plus", theme.Scale(20f)))
                {
                    changed |= StepEntryLines(settings, settings.EntryLines + 1);
                }
            }

            using (gui.Node().Direction(Axis.Horizontal).Gap(theme.Scale(4f)).Enter())
            {
                var enabled = fileDialogs is not null && rows.Count > 0;
                if (gui.Button(localization.T("Export text"), enabled: enabled).Clicked)
                {
                    export = ExportText;
                }

                if (gui.Button(localization.T("Export JSON"), enabled: enabled).Clicked)
                {
                    export = ExportStructured;
                }
            }
        }

        if (changed)
        {
            editorSettings.NotifyChanged(OutputPanelSettings.PageId);
        }

        return export;
    }

    /// <summary>Draws one checkbox for a settings member and reports whether the click changed it.</summary>
    static bool Toggle(Gui gui, string id, string label, float height,
        Func<bool> get, Action<bool> set)
    {
        using (gui.Node(-1, height, $"output/preferences/{id}").ExpandWidth().Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Enter())
        {
            var value = get();
            gui.Checkbox(ref value, label);
            if (value == get())
            {
                return false;
            }

            set(value);
        }

        return true;
    }

    static bool StepEntryLines(OutputPanelSettings settings, int value)
    {
        if (value == settings.EntryLines)
        {
            return false;
        }

        settings.EntryLines = value;
        return true;
    }

    static bool StepTextSize(OutputPanelSettings settings, int value)
    {
        if (value == settings.TextSize)
        {
            return false;
        }

        settings.TextSize = value;
        return true;
    }
}
