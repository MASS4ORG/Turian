namespace Gaya.Plugin.Turian;

sealed partial class SceneTreePanel
{
    const float ActionCellWidth = 20f;
    readonly SceneViewSettings view;
    readonly SceneTreeAdornmentCatalog adornments;
    IReadOnlyList<TreeViewColumn> columns = [];
    SceneTreeAdornmentCatalog.Entry[] frameAdornments = [];
    int adornmentRevision = -1;
    HashSet<Node> included = [];
    HashSet<Node> matches = [];
    string search = "";
    string frameSearch = "";
    bool searchFocusRequested;
    TreeViewState ActiveState => frameSearch.Length == 0 ? state : searchState;

    /// <summary>Moves keyboard focus to the hierarchy search field.</summary>
    public void FocusSearch() => searchFocusRequested = true;

    void SearchBar(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(0, theme.HeaderHeight, "sceneTree/searchBar").ExpandWidth().Direction(Axis.Horizontal).Enter())
        {
            var next = search;
            gui.TextInput(ref next, placeholder: localization.T("Search scene"), id: "sceneTree/search",
                grabFocus: searchFocusRequested).ExpandWidth().Height(theme.HeaderHeight);
            if (next != search) { search = next; stale = true; syncedNodes = []; gui.RequestFrame(); }
            if (StudioControls.SmallTextButton(gui, "×", "sceneTree/clearSearch",
                tooltip: localization.T("Clear search"))) { search = ""; stale = true; syncedNodes = []; gui.RequestFrame(); }
        }
        if (gui.Pass == Pass.Pass2Render) { searchFocusRequested = false; }
    }

    IReadOnlyList<TreeViewColumn> CreateColumns()
    {
        var result = new List<TreeViewColumn>
        {
            new("visibility", VisibilityCell) { Interactive = true, Width = ActionCellWidth },
            new("lock", LockCell) { Interactive = true, Width = ActionCellWidth },
        };
        foreach (var entry in frameAdornments)
        {
            if (entry.Adornment.Icon is null && entry.Adornment.Controls is null) { continue; }
            var id = entry.Id;
            result.Add(new TreeViewColumn(id, (gui, item) => AdornmentCell(gui, item, id))
            { Interactive = true, Width = entry.Adornment.Width });
        }
        return result;
    }

    void VisibilityCell(Gui gui, TreeItem item)
    {
        PositionLeadingCell(gui, 0, reserveName: true);
        if (gui.Pass == Pass.Pass2Render && gui.CurrentNode.Parent is { } row)
        {
            // The column provides one callback per visible row. The target and indicator cover the row itself.
            using (row.Enter()) { DrawRowDrop(gui, item); }
        }
        if (item.Tag is not Node node) { return; }
        var inherited = view.IsLocallyVisible(node) && !view.IsVisible(node);
        var icon = view.IsVisible(node) ? Icons.Visible : Icons.Hidden;
        var button = gui.Button(Content.Build(() => gui.ThemedIcon(icon, ThemeTokens.Current.FontSizeLarge))
            .Labeled(localization.T("Toggle visibility")), enabled: !inherited, classes: ["scene-tree-action"], id: "visibility");
        gui.Tooltip(button, inherited ? localization.T("Hidden by parent") : view.IsLocallyVisible(node)
            ? localization.T("Hide in Scene view") : localization.T("Show in Scene view"));
        if (button)
        {
            view.SetVisible(node, !view.IsLocallyVisible(node));
        }
    }

    void LockCell(Gui gui, TreeItem item)
    {
        PositionLeadingCell(gui, ActionCellWidth, reserveName: false);
        if (item.Tag is not Node node) { return; }
        var inherited = !view.IsLocallyLocked(node) && view.IsLocked(node);
        var icon = view.IsLocked(node) ? Icons.Lock : Icons.Unlock;
        var button = gui.Button(Content.Build(() => gui.ThemedIcon(icon, ThemeTokens.Current.FontSizeLarge))
            .Labeled(localization.T("Toggle lock")), enabled: !inherited, classes: ["scene-tree-action"], id: "lock");
        gui.Tooltip(button, inherited ? localization.T("Locked by parent") : view.IsLocallyLocked(node)
            ? localization.T("Unlock node") : localization.T("Lock node"));
        if (button)
        {
            view.SetLocked(node, !view.IsLocallyLocked(node));
        }
    }

    static void PositionLeadingCell(Gui gui, float x, bool reserveName)
    {
        if (gui.Pass != Pass.Pass1Build) { return; }
        var cell = gui.CurrentNode;
        cell.Absolute(x, 0);
        if (reserveName && cell.Parent is { } row && row.Children.Count > 0)
        {
            var name = row.Children[0];
            name.PaddingLeft(name.Style.PaddingLeft + (2 * ActionCellWidth));
        }
    }

    void AdornmentCell(Gui gui, TreeItem item, string id)
    {
        if (item.Tag is not Node node) { return; }
        var adornment = frameAdornments.FirstOrDefault(entry => entry.Id == id)?.Adornment;
        if (adornment is null) { return; }
        try
        {
            adornment.Icon?.Invoke(gui, node);
            adornment.Controls?.Invoke(gui, node);
        }
        catch (Exception exception)
        {
            Log.Logger.LogDebug(exception, "A scene tree adornment failed");
        }
    }

    GuiColor? AdornmentColor(Node node)
    {
        foreach (var entry in frameAdornments)
        {
            try
            {
                if (entry.Adornment.Color?.Invoke(node) is { } color) { return color; }
            }
            catch (Exception exception)
            {
                Log.Logger.LogDebug(exception, "A scene tree color provider failed");
            }
        }
        return null;
    }
}
