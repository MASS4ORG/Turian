namespace Gaya.Plugin.Turian;

sealed partial class InspectorPanel
{

    bool headerMenuOpen;
    Vector2 headerMenuPosition;

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        var theme = ThemeTokens.Current;
        var panelId = context.PanelId;

        using (gui.Node(-1, -1, $"{panelId}/tabMenu").ExpandHeight().Direction(Axis.Horizontal)
                   .Gap(2f).Enter())
        {
            HeaderLockButton(gui, theme, panelId);
            headerMenuOpen |= TabMenu.Button(gui, $"{panelId}/settings",
                new Vector2(theme.FieldWidth, theme.RowHeight + theme.RowHeight * 2f), ref headerMenuPosition);
        }

        gui.Popup(ref headerMenuOpen,
            () => HeaderPreferences(gui, settings, context.Services.GetRequiredService<IEditorSettings>()),
            title: T("Inspector"), position: headerMenuPosition)
            .Width(theme.FieldWidth).Height(theme.RowHeight + theme.Gap + gui.ControlStyle.FieldHeight - 2f);
    }

    void HeaderLockButton(Gui gui, ThemeTokens theme, string panelId)
    {
        using (gui.Node(theme.HeaderHeight, -1, $"{panelId}/lock")
                   .ExpandHeight().AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();

            if (gui.Pass == Pass.Pass2Render && hot)
            {
                gui.DrawBackgroundRect(theme.Hover);
            }

            gui.ThemedIcon(Locked ? Icons.Lock : Icons.Unlock, theme.FontSizeLarge, Locked || hot ? 1f : 0.7f,
                Locked ? theme.Accent : null);

            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
            {
                Locked = !Locked;
            }
        }
    }

    void HeaderPreferences(Gui gui, InspectorSettings settings, IEditorSettings editorSettings)
    {
        var theme = ThemeTokens.Current;
        var value = settings.AutoExpandComponents;

        using (gui.Node(-1, theme.RowHeight, "inspector/preferences").ExpandWidth().Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Enter())
        {
            gui.Checkbox(ref value, T("Auto-Expand Components"));

            if (value != settings.AutoExpandComponents)
            {
                settings.AutoExpandComponents = value;
                editorSettings.NotifyChanged("gaya.turian.inspector");
            }
        }
    }
}
