namespace Gaya.Plugin.Turian;

/// <summary>What rows of the package tree carry when dragged: files, or a folder rule.</summary>
/// <param name="Files">The dragged files.</param>
/// <param name="Folder">The dragged folder rule.</param>
sealed record PackageRowDrag(IReadOnlyList<Guid> Files, string? Folder = null);

sealed partial class AssetPackagesPanel
{
    const float sizeWidth = 68f;

    readonly TreeViewState state = new() { MultiSelect = true, DefaultExpandedDepth = 1 };
    readonly TreeViewState searchState = new() { MultiSelect = true, DefaultExpandedDepth = int.MaxValue };
    readonly List<TreeItem> items = [];
    readonly Dictionary<string, AssetPackageRow> rows = [];
    IReadOnlyList<TreeViewColumn>? columns;
    float whyWidth = 140f;
    string search = string.Empty;
    string builtSearch = string.Empty;
    string builtLocale = string.Empty;
    bool rowsStale = true;
    float split = 0.65f;

    TreeViewState ActiveState => builtSearch.Length == 0 ? state : searchState;

    void Tree(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            BuildRows();
        }

        if (gui.Pass == Pass.Pass2Render)
        {
            pointer = gui.Input.MousePosition;
        }

        // The reason column gives way to names in a narrow window.
        var width = gui.CurrentNode.Rect.W;
        if (gui.Pass == Pass.Pass1Build && width > 0f)
        {
            var wanted = MathF.Round(Math.Clamp(width * 0.23f, Theme.Scale(108f), Theme.Scale(170f)));
            if (MathF.Abs(wanted - whyWidth) > 1f)
            {
                whyWidth = wanted;
                columns = null;
            }
        }

        Header(gui);
        columns ??=
        [
            new TreeViewColumn("why", WhyCell) { Width = whyWidth },
            new TreeViewColumn("size", SizeCell) { Width = Theme.Scale(sizeWidth) },
        ];
        var active = ActiveState;
        gui.TreeView(active, items, OnClick, DragPayload, CommitRename, OnEmptyClick, AcceptsDrop, OnDrop, columns,
            id: "assetPackages/tree");

        if (gui.Pass == Pass.Pass2Render)
        {
            typing = gui.Focus.IsTextInputFocused;
        }
    }

    void BuildRows()
    {
        var wanted = search.Trim();
        if (!rowsStale && wanted == builtSearch && builtLocale == text.ActiveLocale)
        {
            return;
        }

        rowsStale = false;
        builtSearch = wanted;
        builtLocale = text.ActiveLocale;
        items.Clear();
        rows.Clear();
        foreach (var row in model!.Rows(wanted))
        {
            rows[row.Key] = row;
            items.Add(new TreeItem(row.Key, Label(row), row.Depth, row.HasChildren, Icon: Icon(row),
                Tint: row.Why == AssetPackageWhy.Needed ? Theme.Error : null));
        }

        // What an edit moved away is no longer selected.
        state.SetSelection(state.SelectedIds.Where(rows.ContainsKey).ToList(), state.SelectedId);
        searchState.SetSelection(searchState.SelectedIds.Where(rows.ContainsKey).ToList(), searchState.SelectedId);
    }

    string Label(AssetPackageRow row) => row.Kind switch
    {
        AssetPackageRowKind.Pulled => text.T("Pulled in automatically ({0})", row.Count),
        AssetPackageRowKind.Unused => text.T("Not used by anything ({0})", row.Count),
        AssetPackageRowKind.LeftOut => text.T("Left out of the build ({0})", row.Count),
        _ => row.Name,
    };

    Action<Gui> Icon(AssetPackageRow row)
    {
        var id = row.Kind switch
        {
            AssetPackageRowKind.Package => Icons.AssetData,
            AssetPackageRowKind.FolderRule => Icons.AssetFolder,
            AssetPackageRowKind.LabelRule => Icons.Filter,
            AssetPackageRowKind.Pulled => Icons.Attach,
            AssetPackageRowKind.Unused => Icons.LogWarning,
            AssetPackageRowKind.LeftOut => Icons.Hidden,
            _ => fileIcons?.ForFile(row.Name) ?? Icons.AssetFile,
        };
        return gui => gui.ThemedIcon(id, Theme.Text(11f));
    }

    void Header(Gui gui)
    {
        using (gui.Node(-1, Theme.Scale(Theme.RowHeight), "assetPackages/header").ExpandWidth()
                   .Direction(Axis.Horizontal).Padding(8f, 0f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Chrome, 3f);
            }

            using (gui.Node().Expand().AlignContentY(0.5f).Enter())
            {
                gui.DrawText(T("Name"), Theme.Text(11f), Theme.InkDim, centerInRect: false);
            }

            using (gui.Node(whyWidth, -1).ExpandHeight().Padding(0f, 0f, 0f, 8f).AlignContentY(0.5f).Enter())
            {
                gui.DrawText(T("Why"), Theme.Text(11f), Theme.InkDim, centerInRect: false);
            }

            using (gui.Node(Theme.Scale(sizeWidth), -1).ExpandHeight().AlignContentY(0.5f).AlignContentX(1f).Enter())
            {
                gui.DrawText(T("Size"), Theme.Text(11f), Theme.InkDim, centerInRect: false);
            }
        }
    }

    void WhyCell(Gui gui, TreeItem item)
    {
        if (!rows.TryGetValue(item.Id, out var row))
        {
            return;
        }

        var value = row.Kind switch
        {
            AssetPackageRowKind.Package => model!.DefaultPackage == row.Package
                ? text.T("Default · {0, plural, one {# asset} other {# assets}}", row.Count)
                : text.T("{0, plural, one {# asset} other {# assets}}", row.Count),
            AssetPackageRowKind.FolderRule => T("Folder rule"),
            AssetPackageRowKind.LabelRule => T("Label rule"),
            AssetPackageRowKind.Unused => model!.ShipsUnused
                ? text.T("Ships in {0}.oap", model.DefaultPackage)
                : T("Left out"),
            AssetPackageRowKind.File => WhyText(row),
            _ => string.Empty,
        };
        using (gui.Node().Expand().Padding(0f, 0f, 0f, 8f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(value, Theme.Text(11f), row.Why == AssetPackageWhy.Needed ? Theme.Error : Secondary(item),
                centerInRect: false);
        }
    }

    string WhyText(AssetPackageRow row) => row.Why switch
    {
        AssetPackageWhy.Assigned => T("Assigned"),
        AssetPackageWhy.Always => T("Always included"),
        AssetPackageWhy.Startup => T("Startup"),
        AssetPackageWhy.Folder or AssetPackageWhy.Label => string.Empty,
        AssetPackageWhy.Script => T("Used by a script"),
        AssetPackageWhy.Dependency => row.NeededBy == Guid.Empty
            ? string.Empty
            : text.T("Used by {0}", Path.GetFileNameWithoutExtension(model!.Files[row.NeededBy].Path)),
        AssetPackageWhy.Unused => T("Not used"),
        AssetPackageWhy.LeftOut => T("Left out by you"),
        _ => T("Needed by the build!"),
    };

    void SizeCell(Gui gui, TreeItem item)
    {
        if (!rows.TryGetValue(item.Id, out var row))
        {
            return;
        }

        using (gui.Node().Expand().AlignContentY(0.5f).AlignContentX(1f).Enter())
        {
            gui.DrawText(AssetPackageModel.Size(row.Bytes, row.Estimated), Theme.Text(11f), Secondary(item),
                centerInRect: false);
        }
    }

    // Dimmed text is unreadable on the selection fill.
    GuiColor Secondary(TreeItem item) => ActiveState.SelectedIds.Contains(item.Id) ? Theme.Ink : Theme.InkDim;

    void OnClick(TreeViewEvent e)
    {
        notice = null;
        if (e.Button != MouseButton.Right)
        {
            return;
        }

        if (!ActiveState.SelectedIds.Contains(e.Item.Id))
        {
            ActiveState.SelectedId = e.Item.Id;
        }

        menuOnRow = true;
        menuAt = pointer;
        menuOpen = true;
    }

    void OnEmptyClick(MouseButton button)
    {
        if (button != MouseButton.Right)
        {
            return;
        }

        menuOnRow = false;
        menuAt = pointer;
        menuOpen = true;
    }

    IReadOnlyList<AssetPackageRow> Selected =>
        [.. ActiveState.SelectedIds.Select(id => rows.GetValueOrDefault(id)).OfType<AssetPackageRow>()];

    static Guid[] FilesOf(IReadOnlyList<AssetPackageRow> selection) =>
        [.. selection.Where(static r => r.Kind == AssetPackageRowKind.File).Select(static r => r.File).Distinct()];

    object? DragPayload(TreeItem item)
    {
        if (!rows.TryGetValue(item.Id, out var row))
        {
            return null;
        }

        if (row.Kind == AssetPackageRowKind.FolderRule)
        {
            return new PackageRowDrag([], row.Name);
        }

        if (row.Kind != AssetPackageRowKind.File)
        {
            return null;
        }

        return new PackageRowDrag(ActiveState.SelectedIds.Contains(item.Id) ? FilesOf(Selected) : [row.File]);
    }

    static bool AcceptsDrop(object payload) =>
        payload is PackageRowDrag or ReferenceDragPayload { AssetPath: not null };

    /// <summary>A drop goes to the package the row sits in, or leaves the files out on the left out group.</summary>
    void OnDrop(TreeItem item, object payload)
    {
        if (!rows.TryGetValue(item.Id, out var row) || settings.Settings is not { } project)
        {
            return;
        }

        (IReadOnlyList<Guid> Files, string[] Folders, string[] Refused) dropped = payload switch
        {
            PackageRowDrag drag => (drag.Files, drag.Folder is null ? [] : [drag.Folder], []),
            ReferenceDragPayload reference => Dropped(reference, project),
            _ => ([], [], []),
        };
        var (files, folders, refused) = dropped;

        // Set after the edit, which clears the previous notice.
        var warning = refused.Length > 0
            ? text.T("Not something a package can hold: {0}. Scripts are compiled into the game instead.",
                string.Join(", ", refused.Take(3)))
            : null;
        if (files.Count == 0 && folders.Length == 0)
        {
            notice = warning;
            return;
        }

        pending = () =>
        {
            switch (row.Section)
            {
                case AssetPackageRowKind.LeftOut:
                    LeaveOut([.. files, .. folders.SelectMany(FilesIn)]);
                    break;
                case AssetPackageRowKind.Unused:
                    MakeAutomatic(files, folders);
                    break;
                default:
                    Assign(files, folders, row.Package!);
                    break;
            }

            notice ??= warning;
        };
    }

    IEnumerable<Guid> FilesIn(string folder) => model!.Files.Values
        .Where(f => f.Packable && f.Path.StartsWith(folder + "/", StringComparison.Ordinal)).Select(static f => f.Id);

    // The files and folders of an Assets panel drag that can go in a package.
    (IReadOnlyList<Guid> Files, string[] Folders, string[] Refused) Dropped(ReferenceDragPayload payload, AppSettings project)
    {
        IReadOnlyList<(Guid Id, string Path, bool Folder)> entries = payload.Entries.Count > 0
            ? [.. payload.Entries.Select(static e =>
                (e.AssetMetadata?.Id ?? Guid.Empty, e.AbsolutePath, e.IsDirectory))]
            : [(payload.Id, payload.AssetPath!, payload.IsDirectory)];
        var files = new List<Guid>();
        var folders = new List<string>();
        var refused = new List<string>();
        foreach (var (id, path, isFolder) in entries)
        {
            var relative = Path.GetRelativePath(project.ProjectAbsoluteDir, path).Replace('\\', '/');
            if (isFolder && relative.StartsWith("Assets/", StringComparison.Ordinal))
            {
                folders.Add(relative);
            }
            else if (!isFolder && model!.Files.TryGetValue(model.FileOf(id), out var file) && file.Packable)
            {
                files.Add(file.Id);
            }
            else
            {
                refused.Add(Path.GetFileName(path));
            }
        }

        return (files, [.. folders], [.. refused]);
    }
}
