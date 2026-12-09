namespace Gaya.Plugin.Turian;

sealed partial class InspectorPanel
{
    /// <summary>
    /// A full-width rule with a margin above and below, drawn between one component section and the one before it.
    /// </summary>
    void RenderDivider(Gui gui, int index)
    {
        using (gui.Node(-1, Theme.Scale(1f), $"inspector/section{index}/divider").ExpandWidth()
                   .Margin(0f, Theme.Scale(6f)).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Divider);
            }
        }
    }
}
