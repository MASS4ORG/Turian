using System.Diagnostics;

namespace Gaya.TextEditor;

/// <summary>The context menu, the clipboard keys and the settings menu in the header of the panel's tab.</summary>
public sealed partial class ProblemsPanel
{
    const float OptionsWidth = 300f;

    bool menuOpen;
    bool optionsOpen;
    Vector2 optionsPosition;

    /// <inheritdoc />
    public void RenderHeader(Gui gui, PanelHeaderContext context)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var size = new Vector2(Theme.Scale(OptionsWidth),
            gui.ControlStyle.FieldHeight * 5f + Theme.Scale(4f * Theme.Gap + 48f));
        optionsOpen |= TabMenu.Button(gui, PanelId + "/options", size, ref optionsPosition);
        gui.Popup(ref optionsOpen, () => Options(gui), title: "Problems", position: optionsPosition)
            .Width(size.X).Height(size.Y);
    }

    void Options(Gui gui)
    {
        var (groupBy, treeView, bySeverity, shown, onOpen) =
            (settings.GroupBy, settings.TreeView, settings.BySeverity, settings.Details, settings.AnalyzeOnOpen);
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Enter())
        {
            gui.EnumDropdown(ref groupBy,
                display: static grouping => grouping == ProblemGrouping.File ? "Group by file" : "Group by problem",
                id: PanelId + "/options/group").ExpandWidth();
            gui.Checkbox(ref treeView, "Tree view", id: PanelId + "/options/tree");
            gui.Checkbox(ref bySeverity, "Group by severity", enabled: groupBy == ProblemGrouping.Problem,
                id: PanelId + "/options/severity");
            gui.Checkbox(ref shown, "Details", id: PanelId + "/options/details");
            gui.Checkbox(ref onOpen, "Analyze solution on open", id: PanelId + "/options/onOpen");
        }

        if ((groupBy, treeView, bySeverity, shown, onOpen)
            == (settings.GroupBy, settings.TreeView, settings.BySeverity, settings.Details, settings.AnalyzeOnOpen))
        {
            return;
        }

        (settings.GroupBy, settings.TreeView, settings.BySeverity, settings.Details, settings.AnalyzeOnOpen) =
            (groupBy, treeView, bySeverity, shown, onOpen);
        Save(gui);
    }

    void Keys(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render || !gui.HasFocus(TreeId) || !ControlHeld(gui)
            || !gui.Input.IsKeyPressed(KeyboardKey.C))
        {
            return;
        }

        Copy(gui, ProblemsText.Format(SelectedEntries()));
    }

    static bool ControlHeld(Gui gui) =>
        gui.Input.IsKeyDown(KeyboardKey.LeftControl) || gui.Input.IsKeyDown(KeyboardKey.RightControl)
        || gui.Input.IsKeyDown(KeyboardKey.LeftSuper) || gui.Input.IsKeyDown(KeyboardKey.RightSuper);

    static void Copy(Gui gui, string text)
    {
        if (text.Length > 0)
        {
            gui.Input.SetClipboardText(text);
        }
    }

    IReadOnlyList<ProblemEntry> SelectedEntries() => ProblemsText.Entries(rows, tree.SelectedIds);

    // A right click on a row selects it first, so the menu acts on the selection.
    void ContextMenu(Gui gui) =>
        gui.ContextMenu(ref menuOpen, menu => BuildMenu(gui, menu), id: PanelId + "/menu");

    internal void BuildMenu(Gui gui, ContextMenuBuilder menu)
    {
        var selected = SelectedEntries();
        var single = Selected?.Entry;
        menu.Item("Open", () => Open(single!), single is not null && opener is not null)
            .Item("Show Fixes", () => Open(single!, showFixes: true), single is not null && opener is not null)
            .Item("Copy", () => Copy(gui, ProblemsText.Format(selected)), selected.Count > 0)
            .Item("Copy Message", () => Copy(gui, string.Join(Environment.NewLine,
                selected.Select(static entry => entry.Problem.Message))), selected.Count > 0)
            .Item("Copy Path", () => Copy(gui, string.Join(Environment.NewLine,
                selected.Select(static entry => entry.Path).Distinct())), selected.Count > 0)
            .Item("Copy All", () => Copy(gui, ProblemsText.Format(rows.Select(static row => row.Entry)
                .OfType<ProblemEntry>())), rows.Count > 0)
            .Separator()
            .Item("Expand All", tree.ExpandAll, rows.Count > 0)
            .Item("Collapse All", tree.CollapseAll, rows.Count > 0);
        if (HelpOf(single) is { } help)
        {
            menu.Separator().Item("Open rule help", () => OpenHelp(help));
        }
    }

    // Only web pages: a diagnostic must not be able to start a program.
    static Uri? HelpOf(ProblemEntry? entry) =>
        Uri.TryCreate(entry?.Problem.HelpLink, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri : null;

    void OpenHelp(Uri help)
    {
        try
        {
            browse(help);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Opening {Help} failed", help);
            notifications?.Show(error.Message, StatusKind.Error);
        }
    }

    static void Browse(Uri uri) =>
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose();
}
