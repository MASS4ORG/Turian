namespace Gaya.TextEditor;

/// <summary>
/// Lists the places a request found, grouped by file with the text of each line; a click opens the place through the
/// host's source opener.
/// </summary>
/// <param name="model">What the panel shows.</param>
/// <param name="opener">Opens a file at a position, or null when the host has none.</param>
/// <param name="logger">Where a failed open is reported.</param>
public sealed class ReferencesPanel(ReferencesModel model, ISourceOpener? opener, ILogger logger) : IPanel
{
    /// <summary>The panel's id in the dock layout and the command that shows it.</summary>
    public const string PanelId = "gaya.text.references";

    readonly List<TreeItem> rows = [];
    TreeViewState state = new() { DefaultExpandedDepth = 1 };
    ReferenceSet? shown;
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
            if (model.Set is not { } set)
            {
                return;
            }

            var loading = model.IsLoading ? " (reading files...)" : string.Empty;
            gui.Label(Summary(set) + loading, id: PanelId + "/summary");
            if (openError is { } error)
            {
                gui.Label(error, id: PanelId + "/error");
            }

            if (set.Locations.Count == 0)
            {
                return;
            }

            gui.TreeView(state, rows, OnClick, id: PanelId + "/tree");
        }
    }

    internal static string Summary(ReferenceSet set)
    {
        var files = set.Locations.Select(static location => location.Path).Distinct().Count();
        var subject = set.Symbol.Length > 0 ? $"{set.Title} of '{set.Symbol}'" : set.Title;
        var count = set.Locations.Count;
        return $"{subject}: {count} {(count == 1 ? "result" : "results")} in {files} {(files == 1 ? "file" : "files")}";
    }

    void Prepare()
    {
        CompleteOpen();
        model.Update();
        if (!ReferenceEquals(shown, model.Set))
        {
            shown = model.Set;
            state = new TreeViewState { DefaultExpandedDepth = 1 };
            openError = null;
        }

        rows.Clear();
        for (var group = 0; group < model.Groups.Count; group++)
        {
            var item = model.Groups[group];
            var id = $"{PanelId}/file{group}";
            rows.Add(new TreeItem(id, $"{item.Label} ({item.Entries.Count})", 0, HasChildren: true));
            for (var entry = 0; entry < item.Entries.Count; entry++)
            {
                var place = item.Entries[entry];
                var text = place.Preview.Length > 0 ? $"{place.Line}:{place.Column}  {place.Preview}"
                    : $"{place.Line}:{place.Column}";
                rows.Add(new TreeItem($"{id}/{entry}", text, 1, Tag: new ReferenceLocation(item.Path, place.Line,
                    place.Column)));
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
            logger.LogWarning(error, "Opening a reference failed");
        }
    }
}
