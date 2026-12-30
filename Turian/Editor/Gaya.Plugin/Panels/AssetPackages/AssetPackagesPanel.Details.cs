namespace Gaya.Plugin.Turian;

sealed partial class AssetPackagesPanel
{
    const int linkLimit = 30;

    string labelsDraft = string.Empty;
    string budgetDraft = string.Empty;
    string draftsFor = string.Empty;

    void Details(Gui gui)
    {
        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(6f).Padding(8f, 4f).Enter())
        {
            gui.ScrollY();
            var selection = Selected;
            var files = FilesOf(selection);
            if (files.Length == 1)
            {
                FileDetails(gui, model!.Files[files[0]]);
            }
            else if (files.Length > 1)
            {
                Several(gui, files);
            }
            else if (selection is [var row, ..])
            {
                switch (row.Kind)
                {
                    case AssetPackageRowKind.Package:
                        Package(gui, model!.Packages.First(p => p.Id == row.Package));
                        break;
                    case AssetPackageRowKind.Unused or AssetPackageRowKind.LeftOut:
                        UnusedChoice(gui, row.Kind);
                        break;
                    case AssetPackageRowKind.FolderRule or AssetPackageRowKind.LabelRule:
                        Rule(gui, row);
                        break;
                    default:
                        Title(gui, T("Pulled in automatically"));
                        Note(gui, T("Something here needs these assets, so they come with it. Assign one elsewhere to move it."));
                        break;
                }
            }
            else
            {
                Overview(gui);
            }
        }
    }

    static void Title(Gui gui, string value) =>
        gui.DrawText(value, Theme.FontSizeLarge, Theme.Ink, centerInRect: false, wrapWidth: TextLayoutOptions.FillWidth);

    static void Note(Gui gui, string value) =>
        gui.DrawText(value, Theme.FontSizeSmall, Theme.InkDim, centerInRect: false,
            wrapWidth: TextLayoutOptions.FillWidth);

    static void Heading(Gui gui, string value)
    {
        using (gui.Node().ExpandWidth().Padding(4f, 0f, 0f, 0f).Enter())
        {
            gui.DrawText(value, color: Theme.Ink, centerInRect: false);
        }
    }

    void Overview(Gui gui)
    {
        var shipped = model!.Shipped.ToArray();
        Title(gui, text.T("{0, plural, one {# asset} other {# assets}} · {1}", shipped.Length,
            AssetPackageModel.Size(shipped.Sum(static f => f.Bytes), shipped.Any(static f => f.Estimated))));
        Note(gui, T("Drag assets or folders from the Assets panel onto a package."));
        Note(gui, T("Everything an asset needs comes with it."));
        Note(gui, text.T("Unassigned assets go to the default package, {0}.oap.", model.DefaultPackage));
        if (shipped.Any(static f => f.Estimated))
        {
            Note(gui, T("Sizes marked ~ are estimates until the profile is built."));
        }
    }

    void FileDetails(Gui gui, AssetPackageFile file)
    {
        Title(gui, file.Name);
        Note(gui, file.Folder);
        Note(gui, $"{T(file.Type)} · {AssetPackageModel.Size(file.Bytes, file.Estimated)}");

        var placements = model!.PlacementsOf(file.Id).ToArray();
        PackagePicker(gui, [file.Id], model.AssignedTo(file.Id));
        var excluded = model.IsExcluded(file.Id);

        Heading(gui, placements.Length > 0 ? T("Why it ships") : T("Why it is not in the build"));
        if (placements.Length == 0)
        {
            Note(gui, excluded ? T("You left it out.") : T("Nothing uses it, and unused assets are left out."));
        }
        else
        {
            foreach (var (package, why) in placements)
            {
                Note(gui, text.T("{0}.oap: {1}", package, Sentence(why)));
            }

            var chain = model.Chain(file.Id);
            for (var i = 0; chain.Count > 1 && i < chain.Count; i++)
            {
                Link(gui, chain[i], $"chain{i}", i, chain[i] != file.Id);
            }
        }

        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).Enter())
        {
            if (gui.Button(T("Show in Assets"), id: "assetPackages/file/show").Clicked)
            {
                pending = () => ShowInAssets(file.Id);
            }

            if (excluded)
            {
                if (gui.Button(T("Include again"), id: "assetPackages/file/include").Clicked)
                {
                    pending = () => IncludeAgain([file.Id]);
                }
            }
            else if (gui.Button(T("Leave out"), id: "assetPackages/file/leaveOut").Clicked)
            {
                pending = () => LeaveOut([file.Id]);
            }
        }

        Links(gui, T("Used by"), file.UsedBy, "usedBy");
        Links(gui, T("Uses"), file.Uses, "uses");
    }

    string Sentence(AssetPackageWhy why) => why switch
    {
        AssetPackageWhy.Assigned => T("you assigned it"),
        AssetPackageWhy.Always => T("always included"),
        AssetPackageWhy.Startup => T("loaded at startup"),
        AssetPackageWhy.Folder => T("its folder is a rule of the package"),
        AssetPackageWhy.Label => T("its label is a rule of the package"),
        AssetPackageWhy.Script => T("a script refers to it"),
        AssetPackageWhy.Unused => T("nothing uses it, but unused assets are included"),
        _ => T("something in the package needs it"),
    };

    // "Automatic" means no assignment: dependencies, rules and the default package decide.
    void PackagePicker(Gui gui, IReadOnlyList<Guid> files, string? assigned)
    {
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(8f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(T("Package"), Theme.FontSizeSmall, Theme.InkDim, centerInRect: false);
            var index = model!.Packages.ToList().FindIndex(p => p.Id == assigned) + 1;
            var before = index;
            gui.Dropdown([T("Automatic"), .. model.Packages.Select(static p => p.Id + ".oap")], ref index,
                id: "assetPackages/file/package").ExpandWidth();
            if (index == before)
            {
                return;
            }

            var target = index == 0 ? null : model.Packages[index - 1].Id;
            pending = target is null ? () => MakeAutomatic(files, []) : () => Assign(files, [], target);
        }
    }

    void Links(Gui gui, string label, HashSet<Guid> ids, string part)
    {
        if (ids.Count == 0)
        {
            return;
        }

        Heading(gui, $"{label} ({ids.Count})");
        var sorted = ids.OrderBy(id => model!.Files[id].Path, StringComparer.OrdinalIgnoreCase).ToArray();
        for (var i = 0; i < Math.Min(sorted.Length, linkLimit); i++)
        {
            Link(gui, sorted[i], $"{part}{i}", 0, true);
        }

        if (sorted.Length > linkLimit)
        {
            Note(gui, text.T("and {0} more", sorted.Length - linkLimit));
        }
    }

    // A link selects the file in the tree; a script, which no package holds, is shown in the Assets panel.
    void Link(Gui gui, Guid id, string part, int level, bool clickable)
    {
        var file = model!.Files[id];
        using (gui.Node(-1, Theme.RowHeight - (Theme.Spacing / 2f), $"assetPackages/link/{part}").ExpandWidth()
                   .Padding(0f, 0f, 0f, (Theme.Padding * 2f) * level).AlignContentY(0.5f).Enter())
        {
            gui.ClipContent();
            var interactable = gui.GetInteractable();
            var hot = clickable && interactable.OnHover();
            if (hot && gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            gui.DrawText(file.Name, Theme.FontSizeSmall, clickable ? Theme.Ink : Theme.InkDim,
                centerInRect: false);
            gui.Tooltip(gui.CurrentNode, file.Path, maxWidth: 420);
            if (hot && gui.Pass == Pass.Pass2Render && interactable.OnClick())
            {
                pending = file.Packable ? () => Select(id) : () => ShowInAssets(id);
            }
        }
    }

    void Several(Gui gui, Guid[] files)
    {
        var chosen = files.Select(id => model!.Files[id]).ToArray();
        Title(gui, text.T("{0} assets selected · {1}", files.Length,
            AssetPackageModel.Size(chosen.Sum(static f => f.Bytes), chosen.Any(static f => f.Estimated))));
        var assigned = files.Select(model!.AssignedTo).Distinct().ToArray();
        PackagePicker(gui, files, assigned is [var one] ? one : null);
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(4f).Enter())
        {
            if (gui.Button(T("New Package from Selection"), id: "assetPackages/files/new").Clicked)
            {
                pending = () => NewPackage(files);
            }

            if (gui.Button(T("Always Include"), id: "assetPackages/files/keep").Clicked)
            {
                pending = () => Keep(files);
            }

            if (gui.Button(T("Leave Out of Build"), id: "assetPackages/files/leaveOut").Clicked)
            {
                pending = () => LeaveOut(files);
            }
        }
    }

    void Rule(Gui gui, AssetPackageRow row)
    {
        Title(gui, row.Name);
        Note(gui, row.Kind == AssetPackageRowKind.FolderRule
            ? text.T("Everything in this folder goes to {0}.oap, including assets added later.", row.Package)
            : text.T("Every asset with this label goes to {0}.oap.", row.Package));
        if (gui.Button(T("Remove Rule"), id: "assetPackages/rule/remove").Clicked)
        {
            pending = DeleteSelected;
        }
    }

    void UnusedChoice(Gui gui, AssetPackageRowKind kind)
    {
        Title(gui, kind == AssetPackageRowKind.Unused ? T("Not used by anything") : T("Left out of the build"));
        Note(gui, T("Nothing refers to unused assets. Keep them if your game loads them by name, else leave them out."));
        var ship = text.T("Ship them in {0}.oap", model!.DefaultPackage);
        var leave = T("Leave them all out");
        var choice = model.ShipsUnused ? 0 : 1;
        using (gui.Node().ExpandWidth().Direction(Axis.Vertical).Gap(4f).Enter())
        {
            var picked = gui.RadioButton(ref choice, 0, ship, id: "assetPackages/unused/ship").Changed;
            picked |= gui.RadioButton(ref choice, 1, leave, id: "assetPackages/unused/leave").Changed;
            if (picked)
            {
                var ships = choice == 0;
                pending = () => ShipUnused(ships);
            }
        }
    }

    void Package(Gui gui, AssetPackageInfo package)
    {
        var definition = package.Definition;
        var id = package.Id;
        Title(gui, id + ".oap");
        Note(gui, text.T("{0, plural, one {# asset} other {# assets}} · {1}", package.Count,
            AssetPackageModel.Size(package.Bytes, package.Estimated)));
        if (package.IsDefault && model!.Unused.Count > 0)
        {
            Note(gui, text.T("Also ships {0, plural, one {# unused asset} other {# unused assets}}, listed below.",
                model.Unused.Count));
        }

        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(8f).Enter())
        {
            if (gui.Button(T("Rename"), id: "assetPackages/package/rename").Clicked)
            {
                pending = RenameSelected;
            }
        }

        var isDefault = package.IsDefault;
        if (gui.Toggle(ref isDefault, T("Default package"), enabled: !package.IsDefault,
                id: "assetPackages/package/default").Changed && isDefault)
        {
            pending = () => Edit("Set Default Package", policy => policy.SetDefault(id));
        }

        Note(gui, T("The default package takes startup assets, settings and everything not assigned elsewhere."));

        Heading(gui, T("Folder rules"));
        if (definition.Folders.Count == 0)
        {
            Note(gui, T("Drag a folder onto the package to add one."));
        }

        for (var i = 0; i < definition.Folders.Count; i++)
        {
            var folder = definition.Folders[i];
            using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f).Enter())
            {
                using (gui.Node().ExpandWidth().Enter())
                {
                    gui.ClipContent();
                    gui.DrawText(folder, Theme.FontSizeSmall, Theme.InkDim, centerInRect: false);
                }

                if (gui.Button(T("Remove"), id: $"assetPackages/package/folder{i}").Clicked)
                {
                    pending = () => Edit("Remove Rule", policy => policy.RemoveFolder(folder));
                }
            }
        }

        Rules(gui, package);
    }

    // Typed values are drafts until applied, and follow the policy when it changes.
    void Rules(Gui gui, AssetPackageInfo package)
    {
        var id = package.Id;
        var labels = string.Join(", ", package.Definition.Labels);
        var budget = delivery.Budgets.Packages.TryGetValue(id, out var bytes)
            ? (bytes / (1024d * 1024d)).ToString("0.###", CultureInfo.CurrentCulture)
            : string.Empty;
        if (gui.Pass == Pass.Pass1Build && draftsFor != $"{id}\n{labels}\n{budget}")
        {
            draftsFor = $"{id}\n{labels}\n{budget}";
            labelsDraft = labels;
            budgetDraft = budget;
        }

        Heading(gui, T("Labels"));
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).Enter())
        {
            gui.TextInput(ref labelsDraft, placeholder: T("Comma separated"), id: "assetPackages/package/labels")
                .ExpandWidth();
            if (labelsDraft != labels && gui.Button(T("Apply"), id: "assetPackages/package/labels/apply").Clicked)
            {
                var wanted = labelsDraft.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Distinct(StringComparer.Ordinal).ToList();
                pending = () => EditPackage("Set Labels", id, (_, target) => target.Labels = wanted);
            }
        }

        Heading(gui, T("Size budget (MiB)"));
        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(6f).Enter())
        {
            gui.TextInput(ref budgetDraft, placeholder: T("No limit"), id: "assetPackages/package/budget")
                .ExpandWidth();
            if (budgetDraft != budget && gui.Button(T("Apply"), id: "assetPackages/package/budget/apply").Clicked)
            {
                var typed = budgetDraft.Trim();
                pending = () => SetBudget(id, typed);
            }
        }

        using (gui.Node().ExpandWidth().Direction(Axis.Horizontal).Gap(8f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(T("When over budget"), Theme.FontSizeSmall, Theme.InkDim, centerInRect: false);
            var index = delivery.Gate == BuildValidationGate.Fail ? 1 : 0;
            var before = index;
            gui.Dropdown([T("Warn"), T("Fail the build")], ref index, id: "assetPackages/package/gate").ExpandWidth();
            if (index != before)
            {
                var gate = index == 1 ? BuildValidationGate.Fail : BuildValidationGate.Warn;
                pending = () => Edit("Set Budget Action", policy => policy.Gate = gate);
            }
        }
    }

    void SetBudget(string id, string typed)
    {
        double size = 0;
        if (typed.Length > 0 && !(double.TryParse(typed, CultureInfo.CurrentCulture, out size) && size > 0))
        {
            notice = T("Enter a size in MiB, or leave it empty for no limit.");
            return;
        }

        EditPackage("Set Size Budget", id, (policy, _) =>
        {
            if (typed.Length == 0)
            {
                policy.Budgets.Packages.Remove(id);
            }
            else
            {
                policy.Budgets.Packages[id] = (long)(size * 1024 * 1024);
            }
        });
    }

    // The implicit default package only exists in the policy once something is set on it.
    void EditPackage(string label, string id, Action<BuildDelivery, BuildPackageDefinition> change) =>
        Edit(label, policy =>
        {
            if (policy.Packages.Count == 0)
            {
                policy.AddPackage(id);
                policy.DefaultPackage = id;
            }

            change(policy, policy.Packages.First(p => p.Id == id));
        });
}
