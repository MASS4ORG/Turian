using System.Globalization;

namespace Gaya.TextEditor;

/// <summary>The row with the tabs and, right aligned, the filters and actions.</summary>
public sealed partial class ProblemsPanel
{
    bool running;

    void Toolbar(Gui gui)
    {
        var height = Theme.Scale(Theme.RowHeight + 4f);
        using (gui.Node(-1, height, PanelId + "/toolbar").ExpandWidth().Direction(Axis.Horizontal)
                   .Gap(Theme.Scale(Theme.Gap)).AlignContentY(0.5f).Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
            using (gui.Node().ExpandWidth().Enter())
            {
                Tabs(gui);
            }

            Severities(gui);
            if (ToolButton(gui, Icons.ExpandAll, "Expand all", "expand"))
            {
                tree.ExpandAll();
                gui.RequestFrame();
            }

            if (ToolButton(gui, Icons.CollapseAll, "Collapse all", "collapse"))
            {
                tree.CollapseAll();
                gui.RequestFrame();
            }

            if (shownScope == ProblemScope.Solution)
            {
                AnalyzeButton(gui);
            }

            if (ToolButton(gui, Icons.Details, shownDetails ? "Hide details" : "Show details", "toggleDetails"))
            {
                settings.Details = !shownDetails;
                Save(gui);
            }
        }
    }

    void Tabs(Gui gui)
    {
        var picked = (int)scope;
        string[] titles =
        [
            string.Create(CultureInfo.CurrentCulture, $"File {model.ActiveFile?.Problems.Count ?? 0}"),
            string.Create(CultureInfo.CurrentCulture, $"Solution {model.Counts.Total}"),
            string.Create(CultureInfo.CurrentCulture, $"Build {compiler.Counts.Total}"),
        ];
        if (gui.TabBar(ref picked, [titles[0], titles[1], titles[2]], showBorder: false, id: PanelId + "/tabs").Changed)
        {
            // Shown from the next frame on, so both passes of this one draw the same tab.
            scope = (ProblemScope)picked;
            gui.RequestFrame();
        }
    }

    // The counts are of every problem of the tab, listed or not.
    void Severities(Gui gui)
    {
        var counts = shownScope switch
        {
            ProblemScope.Solution => model.Counts,
            ProblemScope.Build => compiler.Counts,
            _ => model.ActiveFile?.Counts ?? default,
        };
        HashSet<int> on = [];
        bool[] shown = [settings.ShowErrors, settings.ShowWarnings, settings.ShowSuggestions];
        for (var i = 0; i < shown.Length; i++)
        {
            if (shown[i])
            {
                on.Add(i);
            }
        }

        if (!gui.ButtonGroup(on,
            [
                Severity(gui, "errors", "Errors", DiagnosticSeverity.Error, counts.Errors),
                Severity(gui, "warnings", "Warnings", DiagnosticSeverity.Warning, counts.Warnings),
                Severity(gui, "suggestions", "Suggestions", DiagnosticSeverity.Information, counts.Suggestions),
            ], id: PanelId + "/severity").Changed)
        {
            return;
        }

        (settings.ShowErrors, settings.ShowWarnings, settings.ShowSuggestions) =
            (on.Contains(0), on.Contains(1), on.Contains(2));
        Save(gui);
    }

    static ButtonGroupItem Severity(Gui gui, string key, string label, DiagnosticSeverity severity, int count)
    {
        var name = string.Create(CultureInfo.CurrentCulture, $"{label} {count}");
        return new ButtonGroupItem(Content.Build(() =>
        {
            using (gui.Node(-1, -1, $"{PanelId}/severity/{key}").Direction(Axis.Horizontal).Gap(Theme.Scale(3f))
                       .AlignContentY(0.5f).Enter())
            {
                var row = gui.CurrentNode;
                _ = gui.StyledIcon(IconOf(severity), Theme.Scale(13f));
                gui.DrawText(count.ToString(CultureInfo.CurrentCulture), Theme.Text(10f), Theme.Ink);
                gui.Tooltip(row, name, id: $"{PanelId}/severity/{key}/tip");
            }
        }).Labeled(name), Id: key);
    }

    void AnalyzeButton(Gui gui)
    {
        var label = running ? "Stop analysis" : "Analyze solution";
        var icon = running ? Icons.PlayStop : Icons.PlayStart;
        if (ToolButton(gui, icon, label, "analyze", running || model.Analysis.CanAnalyze))
        {
            if (running)
            {
                model.Analysis.Stop();
            }
            else
            {
                model.Analysis.Start();
            }

            gui.RequestFrame();
        }
    }

    static bool ToolButton(Gui gui, string icon, string label, string key, bool enabled = true)
    {
        var id = $"{PanelId}/{key}";
        var button = gui.Button(((Content)gui.ResolveIcon(icon)).Labeled(label), enabled, id: id);
        gui.Tooltip(button, label, id: id + "/tip");
        return button.Clicked;
    }

    // Takes effect in the next frame, when the list is built again.
    void Save(Gui gui)
    {
        store?.NotifyChanged(ProblemsSettings.PageId);
        gui.RequestFrame();
    }
}
