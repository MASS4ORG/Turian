namespace Gaya.Host;

/// <summary>
/// The Source Control panel. The Changes tab lists the changed files with their state, changed lines and a check box
/// that stages them, above the branch, the sync button and the commit box; the History tab lists the commits. Git runs
/// off the UI thread and the panel only reads the model's snapshots.
/// </summary>
public sealed partial class SourceControlPanel : IPanel
{
    /// <summary>The panel's id in the dock layout.</summary>
    public const string PanelId = GitCommands.SourceControlPanelId;

    readonly GitModel model;
    readonly ISourceOpener? opener;
    readonly ILogger logger;
    readonly IShellLocalization? localization;
    readonly IEditorSettings? store;
    readonly SourceControlSettings settings = new();
    readonly GitDiffTabs diffs;
    readonly GitHistoryList history;
    readonly List<TreeItem> rows = [];
    readonly TreeViewState tree = new() { DefaultExpandedDepth = int.MaxValue };
    readonly GitPanelFrame frame;
    GitTab tab;
    IReadOnlyList<TreeViewColumn> columns = [];
    float columnsScale;
    int builtVersion = -1;
    (string? Root, bool TreeView, GitGrouping GroupBy) built;
    Task<bool>? opening;
    string? openError;

    /// <summary>Creates the panel.</summary>
    /// <param name="model">The Git state and operations of the workspace.</param>
    /// <param name="opener">Opens a changed file; null leaves rows without that action.</param>
    /// <param name="shell">Keeps the panel in view when a diff opens; may be null.</param>
    /// <param name="logger">Where a failed open is reported.</param>
    /// <param name="localization">Translates the panel's text; null leaves it in English.</param>
    /// <param name="diffs">Shows a file's diff as a document; null leaves that action without effect.</param>
    /// <param name="store">Keeps how the list is shown between sessions; may be null.</param>
    public SourceControlPanel(GitModel model, ISourceOpener? opener, IShellHost? shell, ILogger logger,
        IShellLocalization? localization = null, IDiffOpener? diffs = null, IEditorSettings? store = null)
    {
        (this.model, this.opener, this.logger) = (model, opener, logger);
        (this.localization, this.store) = (localization, store);
        this.diffs = new GitDiffTabs(model, diffs, shell);
        history = new GitHistoryList(model, this.diffs, localization);
        frame = new GitPanelFrame(model);
        if (store?.Pages.FirstOrDefault(static page => page.Id == SourceControlSettings.PageId)?.Target
            is SourceControlSettings registered)
        {
            settings = registered;
        }
    }

    static ThemeTokens Theme => ThemeTokens.Current;

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        var snapshot = frame.Read(gui);
        var state = snapshot.State;
        if (gui.Pass == Pass.Pass1Build)
        {
            Prepare(state, snapshot.Version);
        }

        if (state.Phase != GitPhase.Ready || state.Status is not { } status)
        {
            gui.DrawText(PhaseText(state), Theme.Text(12f), Theme.InkDim, centerInRect: false);
            if (state.Phase is GitPhase.Discovering or GitPhase.Ready && state.Message is null)
            {
                gui.RequestFrame();
            }

            return;
        }

        var shown = tab;
        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(Theme.Scale(Theme.Gap)).Enter())
        {
            Tabs(gui);
            if (shown == GitTab.History)
            {
                history.Render(gui, snapshot);
            }
            else
            {
                Changes(gui, status);
            }
        }

        Menus(gui);
        Dialogs(gui, state);
        if (snapshot.Activity is not null)
        {
            gui.RequestFrame();
        }
    }

    void Tabs(Gui gui)
    {
        using (gui.Node().ExpandWidth().Enter())
        {
            // As tall as the buttons below.
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
            var picked = (int)tab;
            if (gui.TabBar(ref picked, [T(L("Changes")), T(L("History"))], id: PanelId + "/tabs").Changed)
            {
                // Shown from the next frame on, so both passes of this one draw the same tab.
                tab = (GitTab)picked;
                gui.RequestFrame();
            }
        }
    }

    void Changes(Gui gui, GitStatus status)
    {
        Summary(gui, status);
        OperationRow(gui, status);
        using (gui.Node(-1, -1, PanelId + "/list").Expand().Enter())
        {
            Keys(gui);
            gui.TreeView(tree, rows, OnClick, columns: columns, id: PanelId + "/tree");
        }

        Notice(gui);
        BranchRow(gui, status);
        CommitBox(gui);
    }

    string PhaseText(GitState state) => state.Phase switch
    {
        GitPhase.GitMissing => T(L("Git was not found. Install Git and make it available on the path.")),
        GitPhase.Failed => state.Message ?? T(L("Git could not open the folder.")),
        _ => state.Message ?? string.Empty,
    };

    void Prepare(GitState state, int current)
    {
        CompleteOpen();
        tab = model.TakeTabRequest() ?? tab;
        if (columns.Count == 0 || MathF.Abs(columnsScale - Theme.Scale(1f)) > 0.001f)
        {
            columnsScale = Theme.Scale(1f);
            columns = [GitPanelParts.LinesColumn(static item => (item.Tag as GitChangeRow)?.Lines),
                new TreeViewColumn("staged", StagedCell) { Width = Theme.Scale(24f), Classes = ["center"], Interactive = true }];
        }

        var wanted = (state.Root, settings.TreeView, settings.GroupBy);
        if (current == builtVersion && wanted == built)
        {
            return;
        }

        (builtVersion, built) = (current, wanted);
        rows.Clear();
        if (state.Status is not { } status)
        {
            return;
        }

        rows.AddRange(GitChangeTree.Build(status, settings.GroupBy, settings.TreeView, T).Select(row => new TreeItem(
            row.Id, row.Label, row.Depth, row.Path is null, IconOf(row), row,
            row.Kind == GitChangeKind.Deleted ? Theme.InkDim : null)));
        if (tree.SelectedId is { } selected && !rows.Exists(row => row.Id == selected))
        {
            tree.SelectedId = null;
        }
    }

    static Action<Gui>? IconOf(GitChangeRow row)
    {
        var id = row.IsFolder ? Icons.AssetFolder : row.Path is null ? null : GitPanelParts.IconOf(row.Kind);
        return id is null ? null : gui => gui.Icon(gui.ResolveIcon(id));
    }

    // Checked when everything in the row is staged, mixed when a part of it is.
    void StagedCell(Gui gui, TreeItem item)
    {
        if (item.Tag is not GitChangeRow row)
        {
            return;
        }

        var staged = row.Staging == GitStaging.All;
        if (gui.Checkbox(ref staged, mixed: row.Staging == GitStaging.Partial,
                enabled: frame.Read(gui).Activity is null, id: $"{PanelId}/check/{row.Id}"))
        {
            ToggleStaged(row);
        }
    }

    void ToggleStaged(GitChangeRow row)
    {
        if (model.State.Root is not { } root)
        {
            return;
        }

        var unstage = row.Staging == GitStaging.All;
        var selection = new GitSelection(root,
            [.. row.Changes.Where(change => (change.Area == GitArea.Staged) == unstage)]);
        _ = unstage ? model.UnstageAsync(selection) : model.StageAsync(selection);
    }

    void OnClick(TreeViewEvent click)
    {
        if (click.Item.Tag is not GitChangeRow row)
        {
            return;
        }

        if (click.Button == MouseButton.Right)
        {
            tree.SelectedId = row.Id;
            (menuRow, menuOpen) = (row, true);
        }
        else if (click.Button == MouseButton.Left)
        {
            var kept = click.ClickCount >= 2;
            if (kept && settings.DoubleClick == GitDoubleClick.File && row.Path is { } path
                && row.Kind != GitChangeKind.Deleted)
            {
                Open(path);
            }
            else
            {
                OpenDiff(row, kept);
            }
        }
    }

    void OpenDiff(GitChangeRow row, bool keep, GitDiffSource? source = null)
    {
        if (row.Diff is { } target)
        {
            openError = diffs.Open(source is { } other ? target with { Source = other } : target, PanelId, keep)
                is { } error ? T(error) : null;
        }
    }

    // Enter and the arrows belong to the tree itself.
    void Keys(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render || !gui.HasFocus(PanelId + "/tree") || frame.Read(gui).Activity is not null
            || rows.Find(item => item.Id == tree.SelectedId).Tag is not GitChangeRow row)
        {
            return;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.Space))
        {
            ToggleStaged(row);
        }
        else if (gui.Input.IsKeyPressed(KeyboardKey.Delete) && row.Changes.All(CanDiscard))
        {
            AskDiscard(row);
        }
    }

    void Open(string relative)
    {
        if (opener is null || opening is { IsCompleted: false } || model.AbsolutePath(relative) is not { } path)
        {
            return;
        }

        openError = null;
        opening = opener.OpenAsync(path);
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
                openError = T(L("The file could not be opened."));
            }
        }
        catch (Exception error)
        {
            openError = error.Message;
            logger.LogWarning(error, "Opening a changed file from source control failed");
        }
    }
}
