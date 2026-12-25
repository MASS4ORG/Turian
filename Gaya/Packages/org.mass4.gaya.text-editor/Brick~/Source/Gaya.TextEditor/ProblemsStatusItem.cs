using System.Globalization;

namespace Gaya.TextEditor;

/// <summary>The status bar's problem counts, with the progress of an analysis in the tooltip; a click shows the Problems panel.</summary>
/// <param name="model">The problems.</param>
/// <param name="shell">Brings the panel forward.</param>
public sealed class ProblemsStatusItem(ProblemsModel model, IShellHost shell) : IChromeItem
{
    bool running;
    bool visible;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            model.Update();
            var analysis = model.Analysis;
            running = analysis.State == AnalysisState.Running;
            visible = running || model.DocumentCount > 0 || analysis.HasResults;
        }

        using (gui.Node(-1, -1, "statusbar/problems").Expand().Direction(Axis.Horizontal).Gap(6f).Padding(8f, 0f)
                   .AlignContentY(0.5f).Enter())
        {
            if (visible)
            {
                Counts(gui);
            }
        }
    }

    void Counts(Gui gui)
    {
        var theme = ThemeTokens.Current;
        var node = gui.CurrentNode;
        var interactable = gui.GetInteractable();
        var hot = interactable.OnHover();
        if (gui.Pass == Pass.Pass2Render && hot)
        {
            gui.DrawBackgroundRect(theme.Hover, 3f);
        }

        var counts = model.Counts;
        var color = hot ? theme.Ink : theme.InkDim;
        Count(gui, Icons.LogError, counts.Errors, color);
        Count(gui, Icons.LogWarning, counts.Warnings, color);
        Count(gui, Icons.LogSuggestion, counts.Suggestions, color);
        if (running)
        {
            gui.RequestFrameIn(0.2f);
        }

        // The progress is only in the tooltip: a host that lists background work already shows it in the status bar.
        var progress = running ? $" · {model.Analysis.Progress}".TrimEnd(' ', '·') : string.Empty;
        gui.Tooltip(node, string.Create(CultureInfo.CurrentCulture,
                $"Errors {counts.Errors}, warnings {counts.Warnings}, suggestions {counts.Suggestions}{progress}"),
            id: "statusbar/problems/tip");
        if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
        {
            shell.ShowPanel(ProblemsPanel.PanelId);
        }
    }

    static void Count(Gui gui, string icon, int count, Color color)
    {
        var theme = ThemeTokens.Current;
        _ = gui.StyledIcon(icon, theme.Scale(14f));
        _ = gui.DrawText(count.ToString(CultureInfo.CurrentCulture), theme.Text(12), color);
    }
}
