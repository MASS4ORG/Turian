namespace Gaya.TextEditor;

/// <summary>Which files the Problems panel lists.</summary>
public enum ProblemScope
{
    /// <summary>The file of the active document.</summary>
    File,

    /// <summary>Every file of the workspace.</summary>
    Solution,

    /// <summary>What the newest build, run or test printed.</summary>
    Build,
}

/// <summary>
/// Lists the problems of the active file, of the whole solution or of the last build, grouped by file or by rule; a
/// double click opens the place through the host's source opener.
/// </summary>
public sealed partial class ProblemsPanel : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = "gaya.text.problems";

    const string TreeId = PanelId + "/tree";

    readonly ProblemsModel model;
    readonly BuildProblems compiler;
    readonly ProblemsSettings settings;
    readonly ISourceOpener? opener;
    readonly ILogger logger;
    readonly IEditorSettings? store;
    readonly INotifications? notifications;
    readonly OpenTextDocuments? documents;
    readonly ProblemDetails details;
    readonly Action<Uri> browse;
    readonly TreeViewState tree = new() { MultiSelect = true, DefaultExpandedDepth = int.MaxValue };
    readonly List<TreeItem> items = [];
    IReadOnlyList<ProblemRow> rows = [];
    (int Version, int Compiled, ProblemScope Scope, ProblemsViewOptions Options)? built;
    ProblemScope scope;
    ProblemScope shownScope;
    bool shownDetails;
    float split = 0.6f;
    Task<bool>? opening;
    string? fixing;

    /// <summary>Creates the panel.</summary>
    /// <param name="model">The problems shown.</param>
    /// <param name="opener">Opens a file at a position, or null when the host has none.</param>
    /// <param name="logger">Where a failed open is logged.</param>
    /// <param name="settings">How the list is shown; null uses the defaults.</param>
    /// <param name="store">Keeps the settings between sessions; may be null.</param>
    /// <param name="notifications">Where a failed open is told; may be null.</param>
    /// <param name="documents">The open documents, whose text the details show.</param>
    /// <param name="preferences">The code font of the details.</param>
    /// <param name="browse">Opens a rule's help page; null uses the system's browser.</param>
    /// <param name="compiler">What the last build printed; null lists nothing on its tab.</param>
    public ProblemsPanel(ProblemsModel model, ISourceOpener? opener, ILogger logger, ProblemsSettings? settings = null,
        IEditorSettings? store = null, INotifications? notifications = null, OpenTextDocuments? documents = null,
        TextEditorPreferences? preferences = null, Action<Uri>? browse = null, BuildProblems? compiler = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        (this.model, this.opener, this.logger) = (model, opener, logger);
        (this.store, this.notifications, this.documents) = (store, notifications, documents);
        this.settings = settings ?? new ProblemsSettings();
        this.compiler = compiler ?? new BuildProblems();
        this.browse = browse ?? Browse;
        details = new ProblemDetails(documents, preferences ?? new TextEditorPreferences());
    }

    static ThemeTokens Theme => ThemeTokens.Current;

    /// <summary>The rows of the last frame.</summary>
    internal IReadOnlyList<ProblemRow> Rows => rows;

    /// <summary>What is selected and folded.</summary>
    internal TreeViewState Tree => tree;

    /// <summary>The id of the icon that stands for a severity.</summary>
    internal static string IconOf(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => Icons.LogError,
        DiagnosticSeverity.Warning => Icons.LogWarning,
        _ => Icons.LogSuggestion,
    };

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(gui);
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            Toolbar(gui);
            using (gui.Node(-1, -1, PanelId + "/body").Expand().Direction(Axis.Horizontal).Enter())
            {
                Body(gui);
            }
        }

        ContextMenu(gui);
        if (model.Analysis.State == AnalysisState.Running)
        {
            gui.RequestFrameIn(0.2f);
        }
    }

    void Body(Gui gui)
    {
        if (!shownDetails)
        {
            List(gui, 1f);
            return;
        }

        List(gui, split);
        gui.Splitter(ref split, Axis.Horizontal, min: 0.25f).Width(Theme.Scale(Theme.Gap));
        using (gui.Node(-1, -1, PanelId + "/details").ExpandWidth(1f - split).ExpandHeight().Enter())
        {
            details.Draw(gui);
        }
    }

    void List(Gui gui, float share)
    {
        using (gui.Node(-1, -1, PanelId + "/list").ExpandWidth(share).ExpandHeight().Enter())
        {
            if (items.Count == 0)
            {
                return;
            }

            Keys(gui);
            gui.TreeView(tree, items, OnClick, onEmptyClick: _ => menuOpen = true, id: TreeId);
        }
    }

    void Prepare(Gui gui)
    {
        CompleteOpen();
        model.Update();
        compiler.Update();
        if (scope != shownScope)
        {
            shownScope = scope;
            if (scope == ProblemScope.Solution)
            {
                model.Analysis.StartOnce();
            }
        }

        shownDetails = settings.Details;
        running = model.Analysis.State == AnalysisState.Running;
        var wanted = (model.Version, compiler.Version, shownScope, settings.Options);
        if (wanted != built)
        {
            built = wanted;
            BuildRows();
        }

        if (shownDetails)
        {
            details.Prepare(gui, Selected?.Entry, model.Version + compiler.Version);
        }
    }

    void BuildRows()
    {
        rows = ProblemsView.Build(Scoped(shownScope), settings.Options);
        items.Clear();
        foreach (var row in rows)
        {
            items.Add(new TreeItem(row.Id, row.Label, row.Depth, row.HasChildren, IconFor(row.Severity), row,
                Detail: row.Detail));
        }

        var kept = rows.Select(static row => row.Id).ToHashSet(StringComparer.Ordinal);
        if (!tree.SelectedIds.All(kept.Contains))
        {
            tree.SetSelection(tree.SelectedIds.Where(kept.Contains), tree.SelectedId);
        }
    }

    IReadOnlyList<ProblemGroup> Scoped(ProblemScope which) => which switch
    {
        ProblemScope.Solution => model.Groups,
        ProblemScope.Build => compiler.Groups,
        _ => model.ActiveFile is { } file ? [file] : [],
    };

    static Action<Gui>? IconFor(DiagnosticSeverity? severity)
    {
        if (severity is not { } value)
        {
            return null;
        }

        var icon = IconOf(value);
        return gui => gui.StyledIcon(icon, Theme.Scale(14f));
    }

    ProblemRow? Selected => rows.FirstOrDefault(row => row.Id == tree.SelectedId);

    void OnClick(TreeViewEvent click)
    {
        if (click.Item.Tag is not ProblemRow row)
        {
            return;
        }

        if (click.Button == MouseButton.Right)
        {
            if (!tree.SelectedIds.Contains(row.Id))
            {
                tree.SetSelection([row.Id], row.Id);
            }

            menuOpen = true;
        }
        else if (click is { Button: MouseButton.Left, ClickCount: >= 2 } && row.Entry is { } entry)
        {
            Open(entry);
        }
    }

    void Open(ProblemEntry entry, bool showFixes = false)
    {
        if (opener is null || opening is { IsCompleted: false })
        {
            return;
        }

        fixing = showFixes ? entry.Path : null;
        opening = opener.OpenAsync(entry.Path, entry.Problem.Line, entry.Problem.Column);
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
                notifications?.Show("The file could not be opened.", StatusKind.Error);
            }
            else if (fixing is { } path)
            {
                documents?.FindByPath(path)?.ShowFixes();
            }
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Opening a problem failed");
            notifications?.Show(error.Message, StatusKind.Error);
        }
    }
}
