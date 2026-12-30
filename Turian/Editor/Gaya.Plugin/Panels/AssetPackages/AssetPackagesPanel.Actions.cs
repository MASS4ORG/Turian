namespace Gaya.Plugin.Turian;

sealed partial class AssetPackagesPanel
{
    bool menuOpen;
    bool menuOnRow;
    bool typing;
    Vector2 menuAt;
    Vector2 pointer;

    /// <summary>Whether <see cref="DeleteSelected"/> would remove an assignment or a rule.</summary>
    internal bool CanDelete => !typing && ActiveState.EditingId is null && model is not null &&
        Selected.Any(r => r.Kind is AssetPackageRowKind.FolderRule or AssetPackageRowKind.LabelRule ||
            r.Kind == AssetPackageRowKind.File && model.AssignedTo(r.File) is not null);

    /// <summary>Whether a package row is selected, so it can be renamed.</summary>
    internal bool CanRename => ActiveState.EditingId is null &&
        Selected is [{ Kind: AssetPackageRowKind.Package }];

    /// <summary>Makes the selected assignments automatic again and removes the selected rules.</summary>
    internal void DeleteSelected()
    {
        if (!CanDelete)
        {
            return;
        }

        var selection = Selected;
        var files = FilesOf(selection);
        Edit("Remove from Package", policy =>
        {
            policy.MakeAutomatic(Parts(policy, files));
            foreach (var row in selection)
            {
                var package = policy.Packages.FirstOrDefault(p => p.Id == row.Package);
                if (row.Kind == AssetPackageRowKind.FolderRule)
                {
                    package?.Folders.Remove(row.Name);
                }
                else if (row.Kind == AssetPackageRowKind.LabelRule)
                {
                    package?.Labels.Remove(row.Name);
                }
            }
        });
    }

    /// <summary>Starts renaming the selected package in its row.</summary>
    internal void RenameSelected()
    {
        if (CanRename && Selected[0].Package is { } id)
        {
            ActiveState.BeginRename(AssetPackageModel.PackageKey(id), id);
        }
    }

    // A choice about a file also replaces what the policy says about one of its imported parts.
    IReadOnlyList<Guid> Parts(BuildDelivery policy, IReadOnlyCollection<Guid> files)
    {
        var chosen = files.ToHashSet();
        return [.. policy.Packages.SelectMany(static p => p.Roots).Concat(policy.Exclude)
            .Concat(policy.AlwaysInclude).Where(id => chosen.Contains(model!.FileOf(id))).Concat(files).Distinct()];
    }

    /// <summary>Applies one change to the profile's packages, undoable and saved, and shows the result.</summary>
    bool Edit(string label, Action<BuildDelivery> change)
    {
        notice = null;
        try
        {
            if (!deliveries.Edit(selectedProfile, label, change))
            {
                notice = T("The build profile could not be saved.");
                return false;
            }
        }
        catch (ArgumentException error)
        {
            notice = error.Message;
            return false;
        }

        if (settings.Settings is { } project)
        {
            Sync(project);
            BuildRows();
        }

        return true;
    }

    void Assign(IReadOnlyList<Guid> files, IReadOnlyList<string> folders, string package) =>
        Edit("Assign to Package", policy =>
        {
            if (files.Count > 0)
            {
                policy.MakeAutomatic(Parts(policy, files));
                policy.Assign(files, package);
            }

            foreach (var folder in folders)
            {
                policy.AssignFolder(folder, package);
            }
        });

    void MakeAutomatic(IReadOnlyList<Guid> files, IReadOnlyList<string> folders) =>
        Edit("Assign Automatically", policy =>
        {
            policy.MakeAutomatic(Parts(policy, files));
            foreach (var folder in folders)
            {
                policy.RemoveFolder(folder);
            }
        });

    void LeaveOut(IReadOnlyList<Guid> files) => Edit("Leave Out of Build", policy =>
    {
        policy.MakeAutomatic(Parts(policy, files));
        policy.LeaveOut(files);
    });

    void Keep(IReadOnlyList<Guid> files) => Edit("Always Include", policy => policy.Keep(files));

    void IncludeAgain(IReadOnlyList<Guid> files) => Edit("Include in Build", policy =>
    {
        var chosen = files.ToHashSet();
        policy.Exclude.RemoveAll(id => chosen.Contains(model!.FileOf(id)) || chosen.Contains(id));
    });

    void ShipUnused(bool ship) =>
        Edit(ship ? "Include Unused Assets" : "Leave Out Unused Assets",
            policy => policy.LegacyShipUntracked = ship);

    /// <summary>Adds the next free <c>package-N</c> and starts renaming it at once.</summary>
    void NewPackage(IReadOnlyList<Guid> files)
    {
        if (model is null || settings.Settings is not { } project)
        {
            return;
        }

        var taken = model.Packages.Select(static p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var name = Enumerable.Range(1, int.MaxValue).Select(static n => "package-" + n).First(n => !taken.Contains(n));
        search = string.Empty;
        if (!Edit("New Package", policy =>
            {
                policy.AddPackage(name, project.TitleToPathFriendly);
                if (files.Count > 0)
                {
                    policy.Assign(files, name);
                }
            }))
        {
            return;
        }

        var key = AssetPackageModel.PackageKey(name);
        state.SelectedId = key;
        state.SetExpanded(key, true);
        state.BeginRename(key, name);
        state.Reveal();
    }

    void CommitRename(TreeItem item, string name)
    {
        if (!rows.TryGetValue(item.Id, out var row) || row.Package is not { } old)
        {
            return;
        }

        name = name.Trim();
        if (name.EndsWith(".oap", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^4];
        }

        if (name == old)
        {
            return;
        }

        pending = () =>
        {
            if (delivery.PackageNameError(name, old) is { } error)
            {
                notice = T(error);
            }
            else if (Edit("Rename Package", policy => policy.RenamePackage(old, name)))
            {
                state.SelectedId = AssetPackageModel.PackageKey(name);
            }
        };
    }

    /// <summary>Selects a file's row, opening what hides it.</summary>
    void Select(Guid file)
    {
        search = string.Empty;
        rowsStale = true;
        BuildRows();
        var index = items.FindIndex(i => rows[i.Id] is { Kind: AssetPackageRowKind.File } row && row.File == file);
        if (index < 0)
        {
            return;
        }

        var depth = items[index].Depth;
        for (var i = index - 1; i >= 0 && depth > 0; i--)
        {
            if (items[i].Depth < depth)
            {
                depth = items[i].Depth;
                state.SetExpanded(items[i].Id, true);
            }
        }

        state.SelectedId = items[index].Id;
        state.Reveal();
    }

    void ShowInAssets(Guid file)
    {
        showPanel(GayaPlugin.AssetsPanelId);
        reveal.Reveal(file);
    }

    void PopulateMenu(FlyoutBuilder menu)
    {
        var selection = menuOnRow ? Selected : [];
        var files = FilesOf(selection);
        if (selection is [{ Kind: AssetPackageRowKind.Package, Package: { } id }])
        {
            menu.Item(T("Rename"), () => pending = RenameSelected, "F2");
            menu.Item(T("Set as Default Package"),
                () => pending = () => Edit("Set Default Package", policy => policy.SetDefault(id)),
                enabled: model!.DefaultPackage != id);
            menu.Item(T("Delete Package"),
                () => pending = () => Edit("Delete Package", policy => policy.RemovePackage(id)),
                enabled: delivery.Packages.Count > 0);
            menu.Separator();
        }

        if (files.Length > 0)
        {
            menu.Submenu(T("Move to"), move =>
            {
                foreach (var package in model!.Packages)
                {
                    move.Item(package.Id + ".oap", () => pending = () => Assign(files, [], package.Id));
                }
            });
            menu.Item(T("New Package from Selection"), () => pending = () => NewPackage(files));
            menu.Item(T("Always Include"), () => pending = () => Keep(files));
            menu.Item(T("Leave Out of Build"), () => pending = () => LeaveOut(files));
            menu.Item(T("Automatic (remove assignment)"), () => pending = () => MakeAutomatic(files, []));
            menu.Item(T("Show in Assets"), () => pending = () => ShowInAssets(files[0]), enabled: files.Length == 1);
            menu.Separator();
        }

        if (selection is [{ Kind: AssetPackageRowKind.FolderRule or AssetPackageRowKind.LabelRule }])
        {
            menu.Item(T("Remove Rule"), () => pending = DeleteSelected);
            menu.Separator();
        }

        menu.Item(T("New Package"), () => pending = () => NewPackage([]));
    }
}
