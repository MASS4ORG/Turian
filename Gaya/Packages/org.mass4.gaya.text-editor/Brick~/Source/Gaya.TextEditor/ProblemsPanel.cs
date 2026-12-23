namespace Gaya.TextEditor;

/// <summary>
/// Lists the problems of the open documents grouped by file, each with its severity; a click opens the place through
/// host's source opener.
/// </summary>
/// <param name="model">What the panel shows.</param>
/// <param name="opener">Opens a file at a position, or null when the host has none.</param>
/// <param name="logger">Where a failed open is reported.</param>
public sealed class ProblemsPanel(ProblemsModel model, ISourceOpener? opener, ILogger logger) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = "gaya.text.problems";

    readonly List<TreeItem> rows = [];
    readonly TreeViewState state = new() { DefaultExpandedDepth = 1 };
    IReadOnlyList<ProblemGroup>? shown;
    string? openError;
    Task<bool>? opening;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare();
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            if (model.Groups.Count > 0)
            {
                gui.Label(Summary(model), id: PanelId + "/summary");
            }

            if (openError is { } error)
            {
                gui.Label(error, id: PanelId + "/error");
            }

            if (model.Groups.Count == 0)
            {
                return;
            }

            gui.TreeView(state, rows, OnClick, id: PanelId + "/tree");
        }
    }

    /// <summary>The counts as a sentence, such as <c>2 errors, 1 warning</c>.</summary>
    internal static string Summary(ProblemsModel model) => model.Groups.Count == 0
        ? "No problems"
        : $"{Count(model.Errors, "error")}, {Count(model.Warnings, "warning")}, {model.Infos} info"
          + $" in {Count(model.Groups.Count, "file")}";

    /// <summary>The id of the icon that stands for a severity.</summary>
    internal static string IconOf(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => Icons.LogError,
        DiagnosticSeverity.Warning => Icons.LogWarning,
        _ => Icons.LogInfo,
    };

    static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? string.Empty : "s")}";

    void Prepare()
    {
        CompleteOpen();
        model.Update();
        if (ReferenceEquals(shown, model.Groups))
        {
            return;
        }

        shown = model.Groups;
        rows.Clear();
        for (var group = 0; group < model.Groups.Count; group++)
        {
            var item = model.Groups[group];
            var id = $"{PanelId}/file{group}";
            rows.Add(new TreeItem(id, $"{item.Label} ({item.Problems.Count})", 0, HasChildren: true));
            for (var index = 0; index < item.Problems.Count; index++)
            {
                var problem = item.Problems[index];
                var icon = IconOf(problem.Severity);
                rows.Add(new TreeItem($"{id}/{index}", $"{problem.Line}:{problem.Column}  {problem.Message}", 1,
                    Icon: gui => gui.StyledIcon(icon, ThemeTokens.Current.Scale(14f)),
                    Tag: new ReferenceLocation(item.Path, problem.Line, problem.Column)));
            }
        }
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Button != MouseButton.Left || click.Item.Tag is not ReferenceLocation place || opener is null
            || opening is { IsCompleted: false })
        {
            return;
        }

        openError = null;
        opening = opener.OpenAsync(place.Path, place.Line, place.Column);
    }

    void CompleteOpen()
    {
        if (opening is not { IsCompleted: true } completed)
        {
            return;
        }

        opening = null;
        try
        {
            if (!completed.GetAwaiter().GetResult())
            {
                openError = "The file could not be opened.";
            }
        }
        catch (Exception error)
        {
            openError = error.Message;
            logger.LogWarning(error, "Opening a problem failed");
        }
    }
}

/// <summary>The status bar's problem counts; a click shows the Problems panel.</summary>
/// <param name="model">The problems of the open documents.</param>
/// <param name="shell">Brings the panel forward.</param>
public sealed class ProblemsStatusItem(ProblemsModel model, IShellHost shell) : IChromeItem
{
    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            model.Update();
        }

        using (gui.Node(-1, -1, "statusbar/problems").Expand().Direction(Axis.Horizontal).Gap(6f).Padding(8f, 0f)
                   .AlignContentY(0.5f).Enter())
        {
            if (model.DocumentCount == 0)
            {
                return;
            }

            var theme = ThemeTokens.Current;
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();
            if (gui.Pass == Pass.Pass2Render && hot)
            {
                gui.DrawBackgroundRect(theme.Hover, 3f);
            }

            _ = gui.StyledIcon(Icons.LogError, theme.Scale(14f));
            _ = gui.DrawText(model.Errors.ToString(System.Globalization.CultureInfo.CurrentCulture), theme.Text(12),
                hot ? theme.Ink : theme.InkDim);
            _ = gui.StyledIcon(Icons.LogWarning, theme.Scale(14f));
            _ = gui.DrawText(model.Warnings.ToString(System.Globalization.CultureInfo.CurrentCulture), theme.Text(12),
                hot ? theme.Ink : theme.InkDim);
            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
            {
                shell.ShowPanel(ProblemsPanel.PanelId);
            }
        }
    }
}
