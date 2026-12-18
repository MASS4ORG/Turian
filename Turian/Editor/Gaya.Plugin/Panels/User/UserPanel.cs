namespace Gaya.Plugin.Turian;

/// <summary>
/// Draws a user-code <c>[Panel]</c> object the way the Settings panel draws a settings page: its
/// public members reflected into a form, its <c>[Button]</c> methods drawn as actions below them. A
/// panel author writes a plain class, not a Guinevere control.
/// </summary>
sealed class UserPanel(UserPanelPage page) : IPanel
{
    readonly FormRenderContext context = new()
    {
        Drawers = TurianForms.Drawers,
        CanInline = TurianForms.CanInline,
    };

    FormModel? model;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(ThemeTokens.Current.Scale(8f))
                   .Padding(ThemeTokens.Current.Scale(12f)).Enter())
        {
            TurianForms.ApplyStyle(gui);
            gui.ScrollY();

            model ??= InspectorForms.Build(page.Target);
            for (var i = 0; i < model.Sections.Count; i++)
            {
                gui.FormBody(model.Sections[i], $"userpanel/{page.Id}/section{i}", context);
            }
        }
    }
}
