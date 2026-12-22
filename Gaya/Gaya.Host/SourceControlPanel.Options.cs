using System.Numerics;

namespace Gaya.Host;

/// <summary>The settings menu in the header of the panel's tab.</summary>
public sealed partial class SourceControlPanel
{
    const float OptionsWidth = 320f;
    const float OptionsLabelWidth = 130f;

    bool optionsOpen;
    Vector2 optionsPosition;

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var size = new Vector2(Theme.Scale(OptionsWidth),
            gui.ControlStyle.FieldHeight * 3f + Theme.Scale(2f * Theme.Gap + 48f));
        optionsOpen |= TabMenu.Button(gui, PanelId + "/options", size, ref optionsPosition);
        gui.Popup(ref optionsOpen, () => Options(gui), title: T(L("Source Control")), position: optionsPosition)
            .Width(size.X).Height(size.Y);
    }

    void Options(Gui gui)
    {
        var (treeView, groupBy, doubleClick) = (settings.TreeView, settings.GroupBy, settings.DoubleClick);
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Enter())
        {
            gui.Checkbox(ref treeView, T(L("Tree view")), id: PanelId + "/options/tree");
            Choice(gui, L("Group by"), "group", ref groupBy, grouping => grouping switch
            {
                GitGrouping.Staging => T(L("Staged and unstaged")),
                GitGrouping.Tracking => T(L("Tracked and untracked")),
                _ => T(L("Nothing")),
            });
            Choice(gui, L("Double-click opens"), "doubleClick", ref doubleClick,
                opens => opens == GitDoubleClick.File ? T(L("File")) : T(L("Diff")));
        }

        if ((treeView, groupBy, doubleClick) == (settings.TreeView, settings.GroupBy, settings.DoubleClick))
        {
            return;
        }

        (settings.TreeView, settings.GroupBy, settings.DoubleClick) = (treeView, groupBy, doubleClick);
        store?.NotifyChanged(SourceControlSettings.PageId);
    }

    void Choice<T>(Gui gui, string label, string id, ref T value, Func<T, Content> display) where T : struct, Enum
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).AlignContentY(0.5f).Enter())
        {
            using (gui.Node(Theme.Scale(OptionsLabelWidth), gui.ControlStyle.FieldHeight).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(this.T(label), Theme.Text(12f), Theme.InkDim, centerInRect: false);
            }

            gui.EnumDropdown(ref value, display: display, id: $"{PanelId}/options/{id}").ExpandWidth();
        }
    }
}
