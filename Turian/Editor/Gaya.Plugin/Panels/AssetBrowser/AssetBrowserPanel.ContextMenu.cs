namespace Gaya.Plugin.Turian;

sealed partial class AssetBrowserPanel
{
    void BuildContextMenu(FlyoutBuilder menu)
    {
        var entry = menuEntry;

        var selection = entry is null ? [] : SelectedEntries.ToArray();
        var destination = entries.FirstOrDefault(candidate => candidate.AbsolutePath == DirectoryFor(entry));
        var rules = AssetContextMenu.Rules(selection, destination, CanPaste,
            path => importer?.ImporterFor(path) is not null);
        BuildOpenMenu(menu, entry, selection, rules, destination is not null);
        BuildTransferMenu(menu, entry, rules);
        BuildMetadataMenu(menu, selection, rules);
        BuildCreationMenu(menu, entry);
        menu.Item(T("Import…"), () => ImportFile(DirectoryFor(entry)!), enabled: rules.CanCreate && fileDialogs is not null);
        menu.Item(T("Reimport"), () => Reimport(selection), enabled: rules.CanReimport);
        menu.Item(T("Refresh thumbnails"), () => thumbnailDirty = true);
        menu.Item(T("Refresh"), Refresh);
    }

    void BuildOpenMenu(FlyoutBuilder menu, AssetEntry? entry, IReadOnlyList<AssetEntry> selection, AssetMenuRules rules,
        bool hasDestination)
    {
        menu.Item(selection.Count > 1 ? T("Open all selected") : T("Open"), () =>
        {
            foreach (var selected in selection)
            {
                Activate(selected);
            }
        }, enabled: rules.HasSelection);
        menu.Item(T("Open externally"), () =>
        {
            foreach (var selected in selection)
            {
                opener.OpenExternally(selected.AbsolutePath);
            }
        }, enabled: rules.CanOpen);
        var showPath = entry?.AbsolutePath ?? navigation.Current!;
        menu.Item(T("Show in file manager"), () => opener.ShowInFileManager(showPath),
            enabled: hasDestination);
        if (terminals is not null)
        {
            menu.Item(T("Open Terminal Here"), () => terminals.Open(folder: DirectoryFor(entry)),
                enabled: hasDestination);
        }

        menu.Item(T("Reveal in browser"), () => RevealEntry(entry), enabled: rules.Single);
        menu.Separator();
    }

    void BuildTransferMenu(FlyoutBuilder menu, AssetEntry? entry, AssetMenuRules rules)
    {
        menu.Item(T("Rename"), () => BeginRename(entry), "F2", rules.CanRename);
        menu.Item(T("Delete"), DeleteSelected, "Del", rules.Writable);
        menu.Item(T("Duplicate"), DuplicateSelected, "Ctrl+D", rules.Writable);
        menu.Separator();
        menu.Item(T("Cut"), CutSelected, "Ctrl+X", rules.Writable);
        menu.Item(T("Copy"), CopySelected, "Ctrl+C", rules.HasSelection);
        menu.Item(T("Paste"), () => PasteSelection(entry), "Ctrl+V", rules.CanPaste);
        menu.Item(T("Select all"), SelectAll, "Ctrl+A");
        menu.Separator();
    }

    void BuildMetadataMenu(FlyoutBuilder menu, IReadOnlyList<AssetEntry> selection, AssetMenuRules rules)
    {
        menu.Item(T("Copy Name"), () => CopyText(selection.Select(selected => Path.GetFileName(selected.AbsolutePath))),
            enabled: rules.HasSelection);
        menu.Item(T("Copy Path"), () => CopyText(selection.Select(selected => selected.AbsolutePath)),
            "Ctrl+Alt+C", rules.HasSelection);
        menu.Item(T("Copy Relative Path"), () => CopyText(selection.Select(selected =>
            Path.GetRelativePath(favoritesProject!, selected.AbsolutePath).Replace('\\', '/'))),
            "Ctrl+Alt+Shift+C", rules.HasSelection);
        menu.Item(T("Copy Asset ID"), () => CopyText(selection.Select(selected => selected.AssetMetadata!.Id.ToString())),
            enabled: rules.HasSelection && selection.All(selected => selected.AssetMetadata is not null));
        menu.Separator();
        menu.Submenu(T("Labels"), submenu => BuildLabelMenu(submenu, selection), enabled: rules.CanLabel && labelService is not null);
        var allFavorite = selection.Count > 0 && selection.All(selected => favorites!.Paths.Contains(selected.AbsolutePath));
        menu.Item(allFavorite ? T("Remove Favorite") : T("Add Favorite"), () => SetFavorites(selection, !allFavorite),
            enabled: rules.HasSelection);
    }

    void BuildCreationMenu(FlyoutBuilder menu, AssetEntry? entry)
    {
        menu.Submenu(T("Create"), submenu => BuildNewMenu(submenu, creation.Kinds, depth: 0),
            enabled: entries.Any(candidate => candidate.AbsolutePath == DirectoryFor(entry) && !candidate.IsReadOnly));

        if (entry is { IsDirectory: false, IsReadOnly: false } prefab
            && string.Equals(Path.GetExtension(prefab.AbsolutePath), ".prefab", StringComparison.OrdinalIgnoreCase))
        {
            menu.Item(T("Create Prefab Variant"), () => CreateVariant(prefab));
        }
    }

    void CreateVariant(AssetEntry prefab)
    {
        if (prefabs.CreateVariant(prefab.AbsolutePath) is null)
        {
            Log.Logger.LogWarning("Could not create a variant of {Prefab}", prefab.AbsolutePath);
        }

        Refresh();
    }

    /// <summary>
    /// Emits one level of the Create menu: kinds whose path ends here become items, and the rest are
    /// gathered by their next path segment into a submenu that recurses.
    /// </summary>
    void BuildNewMenu(FlyoutBuilder menu, IReadOnlyList<AssetCreationKind> kinds, int depth)
    {
        foreach (var kind in kinds.Where(k => Segments(k).Length == depth + 1))
        {
            var created = kind;
            var glyph = types.PresentationFor(kind.PayloadType)?.Glyph;
            var name = T(Segments(kind)[depth]);
            var label = glyph is null ? name : $"{glyph} {name}";
            menu.Item(label, () => Create(created));
        }

        foreach (var group in kinds.Where(k => Segments(k).Length > depth + 1)
                     .GroupBy(k => Segments(k)[depth], StringComparer.Ordinal))
        {
            var nested = group.ToList();
            menu.Submenu(T(group.Key), sub => BuildNewMenu(sub, nested, depth + 1));
        }
    }

    static string[] Segments(AssetCreationKind kind) =>
        kind.MenuPath.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    void RevealEntry(AssetEntry? entry)
    {
        if (entry is null)
        {
            return;
        }

        NavigateTo(entry.IsDirectory ? entry.AbsolutePath : entry.ParentPath!);
        ClearFilters();
        state.SelectedId = entry.AbsolutePath;
        state.Reveal();
        gridReveal = true;
    }

    void Reimport(IEnumerable<AssetEntry> selection)
    {
        foreach (var entry in selection)
        {
            importer?.ForceReimport(entry.AbsolutePath);
        }

        Refresh();
    }

    void ImportFile(string directory) => fileDialogs?.Show(new FileDialogRequest
    {
        Mode = FileDialogMode.OpenFile,
        Title = T("Import asset"),
        ConfirmLabel = T("Import"),
        StartPath = directory,
        Validate = path => importer?.ImporterFor(path) is null ? T("No importer supports this file.") : null,
        OnComplete = path =>
        {
            if (path is null)
            {
                return;
            }

            var copied = operations.Duplicate(path, directory, isDirectory: false);
            if (copied is not null)
            {
                importer?.ReimportNow(copied);
            }

            Refresh();
        },
    });

    void CopyText(IEnumerable<string> values) => systemClipboard?.SetClipboardText(string.Join(Environment.NewLine, values));

    void SetFavorites(IEnumerable<AssetEntry> selection, bool value)
    {
        foreach (var entry in selection)
        {
            favorites!.Set(entry.AbsolutePath, value);
        }

        QueryChanged();
        treeDirty = true;
    }

    void BuildLabelMenu(FlyoutBuilder menu, IReadOnlyList<AssetEntry> selection)
    {
        foreach (var label in AssetLabelService.Collect(entries))
        {
            menu.CheckItem(label, () => selection.All(entry => entry.AssetMetadata?.Labels.Contains(label) == true),
                present => SetLabel(selection, label, present));
        }

        menu.Item(T("New label…"), () => { labelSelection = selection; newLabel = ""; labelPromptOpen = true; });
    }

    void SetLabel(IReadOnlyList<AssetEntry> selection, string label, bool present)
    {
        labelService?.Set(selection, label, present);
        Refresh();
    }

    bool labelPromptOpen;
    string newLabel = "";
    IReadOnlyList<AssetEntry> labelSelection = [];

    void LabelPrompt(Gui gui) => gui.Popup(ref labelPromptOpen, () =>
    {
        gui.TextInput(ref newLabel, placeholder: T("Label name"), id: "assets/newLabel").ExpandWidth();
        if (StudioControls.SmallTextButton(gui, T("Add label"), "assets/addLabel", 100))
        {
            SetLabel(labelSelection, newLabel, true);
            labelPromptOpen = false;
        }
    }, title: T("Asset label")).Width(280).Height(90);

}
