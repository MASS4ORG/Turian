namespace Gaya.Plugin.Turian;

sealed partial class AssetBrowserPanel
{
    const string searchId = "assets/search";
    string search = "";
    IReadOnlyList<string> filterTypes = [];
    IReadOnlyList<string> filterLabels = [];
    bool favoritesOnly;
    bool searchFocusRequested;
    AssetFilter frameFilter = new();
    IReadOnlyList<BreadcrumbItem> breadcrumbs = [];
    IReadOnlyList<string> typeOptions = [];
    IReadOnlyList<string> labelOptions = [];
    float toolbarWidth = 800;
    bool compactToolbar;
    bool toolbarDataDirty = true;
    bool breadcrumbsDirty = true;

    void Toolbar(Gui gui)
    {
        PrepareToolbar(gui);
        using (gui.Node(-1, ThemeTokens.Current.Scale(26), "assets/toolbar").ExpandWidth()
                   .Direction(Axis.Horizontal).AlignContentY(0.5f).Gap(4).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                toolbarWidth = gui.CurrentNode.Rect.W;
            }

            NavigationToolbar(gui);
            if (!compactToolbar) { ToolsToolbar(gui); }
        }
        if (compactToolbar)
        {
            FiltersToolbar(gui);
        }

        SnapshotFilters(gui);
    }

    void PrepareToolbar(Gui gui)
    {
        var theme = ThemeTokens.Current;
        if (gui.Pass == Pass.Pass1Build)
        {
            compactToolbar = toolbarWidth < theme.Scale(850);
            if (breadcrumbsDirty) { breadcrumbs = BuildBreadcrumbs(); breadcrumbsDirty = false; }
            if (toolbarDataDirty)
            {
                typeOptions = [AssetQuery.FolderType, .. types.Types.Select(static type => type.Id), AssetQuery.OtherType];
                labelOptions = AssetLabelService.Collect(entries);
                toolbarDataDirty = false;
            }
        }
    }

    void NavigationToolbar(Gui gui)
    {
        var theme = ThemeTokens.Current;
        var width = compactToolbar ? Size.Expand() : Size.Pixels(Math.Min(toolbarWidth * 0.3f, theme.Scale(400)));
        using (gui.Node(-1, theme.Scale(24), "assets/navigation").Width(width).Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Gap(2).Enter())
        {
            NavButton(gui, "←", "back", navigation.CanBack, () => { navigation.Back(); NavigationChanged(); });
            NavButton(gui, "→", "forward", navigation.CanForward, () => { navigation.Forward(); NavigationChanged(); });
            var parent = navigation.Current is { } current ? ParentOf(current) : null;
            NavButton(gui, "↑", "up", parent is not null, () => NavigateTo(parent!));
            using (gui.Node().Expand().Enter())
            {
                gui.ClipContent();
                gui.Breadcrumb(breadcrumbs, id: "assets/breadcrumb").ExpandWidth().Height(theme.Scale(24));
            }
        }
    }

    void ToolsToolbar(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(-1, theme.Scale(26), "assets/tools").ExpandWidth().Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Gap(4).Enter())
        {
            ToolsContents(gui);
        }
    }

    void FiltersToolbar(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(-1, theme.Scale(26), "assets/filters").ExpandWidth().Direction(Axis.Horizontal)
                   .AlignContentY(0.5f).Gap(4).Enter())
        {
            ToolsContents(gui);
        }
    }

    void ToolsContents(Gui gui)
    {
        SearchControl(gui);
        if (StudioControls.SmallTextButton(gui, "×", "assets/clearFilters", ThemeTokens.Current.Scale(22),
                T("Clear filters")))
        {
            ClearFilters(gui);
        }

        FilterGroup(gui);
    }

    void FilterGroup(Gui gui)
    {
        FilterControls(gui);
        FavoriteControl(gui);
    }

    void SnapshotFilters(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build && queryDirty)
        {
            frameFilter = new AssetFilter
            {
                Name = search.Trim(),
                Types = filterTypes.ToHashSet(),
                Labels = filterLabels.ToHashSet(),
                FavoritesOnly = favoritesOnly,
            };
        }
    }

    void SearchControl(Gui gui)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(0, theme.Scale(24), "assets/searchField").ExpandWidth().Enter())
        {
            var next = search;
            gui.TextInput(ref next, placeholder: T("Search (type:, label:, is:favorite)"),
                id: searchId, grabFocus: searchFocusRequested).ExpandWidth().Height(theme.Scale(24));
            if (next != search) { search = next; QueryChanged(gui); }
            if (gui.Pass == Pass.Pass2Render && searchFocusRequested)
            {
                searchFocusRequested = false;
            }
            if (gui.Pass == Pass.Pass2Render && gui.HasFocusWithin("assets/searchField") && gui.Input.IsKeyPressed(KeyboardKey.Escape))
            {
                ClearFilters(gui);
                gui.ClearFocus();
            }
        }
    }

    void FavoriteControl(Gui gui)
    {
        var value = favoritesOnly;
        gui.Checkbox(ref value, T("Fav"));
        if (value != favoritesOnly) { favoritesOnly = value; QueryChanged(gui); }
    }

    void FilterControls(Gui gui)
    {
        var theme = ThemeTokens.Current;
        var width = compactToolbar ? Math.Clamp((toolbarWidth - theme.Scale(140)) / 2, theme.Scale(60),
            theme.Scale(90)) : theme.Scale(90);
        gui.MultiDropdown(typeOptions, filterTypes,
            out var kinds, display: id => TypeName(id), placeholder: T("Type")).Width(width).Height(theme.Scale(24));
        if (kinds.Changed) { filterTypes = kinds.Selected; QueryChanged(gui); }
        gui.MultiDropdown(labelOptions, filterLabels,
            out var labels, placeholder: T("Labels")).Width(width).Height(theme.Scale(24));
        if (labels.Changed) { filterLabels = labels.Selected; QueryChanged(gui); }
    }

    // A kind's name is authored English in the catalog (or a brick); the table translates the ones it knows.
    string TypeName(string id) => id switch
    {
        AssetQuery.FolderType => T("Folder"),
        AssetQuery.OtherType => T("Other"),
        _ => T(types.Types.FirstOrDefault(type => type.Id == id)?.DisplayName ?? id),
    };

    void SetZoom(int zoom)
    {
        browserSettings.GridZoom = Math.Clamp(zoom, 32, 256);
        editorSettings.NotifyChanged(AssetBrowserSettings.PageId);
    }

    static void NavButton(Gui gui, string text, string id, bool enabled, Action action)
    {
        var theme = ThemeTokens.Current;
        using (gui.Node(theme.Scale(22), theme.Scale(22), "assets/" + id).BlockInput().AlignContent(0.5f, 0.5f).Enter())
        {
            gui.DrawText(text, theme.Text(12), enabled ? theme.Ink : theme.InkFaint);
            if (gui.Pass != Pass.Pass2Render || !enabled)
            {
                return;
            }

            gui.RegisterFocusable();
            if (gui.GetInteractable().OnClick())
            {
                action();
            }
        }
    }

    IReadOnlyList<BreadcrumbItem> BuildBreadcrumbs() => navigation.Current is { } current
        ? [.. AssetPathSegments.Build(current, entries).Select(segment => new BreadcrumbItem(segment.Name,
            () => NavigateTo(segment.Path), IsCurrent: segment.Path == current,
            Children: [.. ChildrenOf(segment.Path).Where(entry => entry.IsDirectory)
                .Select(entry => new BreadcrumbItem(Path.GetFileName(entry.AbsolutePath), () => NavigateTo(entry.AbsolutePath)))]))]
        : [];

    void NavigateTo(string folder)
    {
        navigation.Visit(folder);
        NavigationChanged();
    }

    void NavigationChanged()
    {
        breadcrumbsDirty = true;
        queryDirty = true;
        detailsDirty = true;
        gridReset = true;
        if (navigation.Current is not { } current)
        {
            return;
        }

        for (var path = current; path is not null; path = ParentOf(path))
        {
            state.SetExpanded(path, true);
        }
    }

    void QueryChanged(Gui? gui = null)
    {
        queryDirty = true;
        detailsDirty = true;
        gridReset = true;
        gui?.RequestFrame();
    }

    /// <summary>Clears all browser filters and returns to the current folder.</summary>
    public void ClearFilters(Gui? gui = null)
    {
        search = "";
        filterTypes = [];
        filterLabels = [];
        favoritesOnly = false;
        QueryChanged(gui);
    }

    /// <summary>Focuses the search box on the next render pass.</summary>
    public void FocusSearch() => searchFocusRequested = true;
}
