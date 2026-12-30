using System.Text.Json;

namespace Gaya.Plugin.Turian;

/// <summary>
/// Shows the Bricks panel's selection in the Turian inspector: the selected brick or registry, and the project's
/// brick settings, as forms with their actions.
/// </summary>
sealed class TurianBrickInspector : IBrickInspector
{
    readonly NodeInspectorController inspector;
    readonly SettingsService settings;
    readonly StudioLocalization text;
    BricksController? lastController;

    /// <summary>Creates the inspector bridge.</summary>
    /// <param name="inspector">The inspector the forms are selected into.</param>
    /// <param name="settings">The open project's settings, whose brick settings the settings form edits.</param>
    /// <param name="localization">Translates what the forms say; null means English.</param>
    public TurianBrickInspector(NodeInspectorController inspector, SettingsService settings,
        StudioLocalization? localization = null)
    {
        this.inspector = inspector;
        this.settings = settings;
        text = localization ?? new StudioLocalization();
        text.LocaleChanged += OnLocaleChanged;
    }

    /// <inheritdoc />
    public void ShowSelection(BricksController controller)
    {
        lastController = controller;
        inspector.Select(BrickInspections.Selection(controller, text));
    }

    /// <inheritdoc />
    public void ShowSettings(BricksController controller)
    {
        lastController = controller;
        inspector.Select(InspectSettings(controller));
    }

    /// <inheritdoc />
    public void Refresh(BricksController controller)
    {
        lastController = controller;

        // A registry being edited keeps its unsaved values until it is saved, removed or another is selected.
        if (inspector.SelectedObject is not FormInspection inspection)
        {
            return;
        }

        if (IsCurrentRegistry(controller, inspection))
        {
            return;
        }

        if (inspection.Key == "bricks-settings")
        {
            if (!Equals(inspection.Context, controller.WorkspaceRoot))
            {
                inspector.Select(InspectSettings(controller));
            }

            return;
        }

        inspector.Select(BrickInspections.Selection(controller, text));
    }

    /// <summary>The open project's declared brick settings, with save and reload actions; none for studio bricks.</summary>
    /// <param name="controller">The panel's controller.</param>
    /// <returns>The form, or <c>null</c>.</returns>
    public FormInspection? InspectSettings(BricksController controller) =>
        controller.Scope == BrickScope.Project && settings.Settings is { } project
            ? BrickInspections.Settings(controller, project.Bricks, text)
            : null;

    // The forms hold button labels and values built in the language of the moment they were made.
    void OnLocaleChanged(string locale)
    {
        if (lastController is { } controller && inspector.SelectedObject is FormInspection { Key: not "bricks-settings" } form
            && !IsCurrentRegistry(controller, form))
        {
            inspector.Select(BrickInspections.Selection(controller, text));
        }
    }

    static bool IsCurrentRegistry(BricksController controller, FormInspection inspection) =>
        Equals(inspection.Context, controller.WorkspaceRoot)
        && inspection.Target is ScopedRegistry
        && inspection.Key == $"registry:{controller.SelectedRegistry}"
        && controller.Tab == BricksTab.Registries;
}

/// <summary>Composes manifest forms with the actions and calculated values of the active workspace.</summary>
static class BrickInspections
{
    /// <summary>Builds an inspection for the controller's selected brick or registry.</summary>
    /// <param name="controller">The panel's controller.</param>
    /// <param name="text">Translates the form's words; null means English.</param>
    /// <returns>The inspection, or <c>null</c> when nothing is selected.</returns>
    public static FormInspection? Selection(BricksController controller, StudioLocalization? text = null)
    {
        text ??= new StudioLocalization();
        if (controller.Tab == BricksTab.Registries)
        {
            return Registry(controller, text);
        }

        var brick = controller.Catalog.FirstOrDefault(b => b.Id == controller.Selected);
        return brick is null ? null : Brick(controller, brick, controller.Installed.FirstOrDefault(p => p.Id == brick.Id), text);
    }

    /// <summary>
    /// Builds a brick's form: its status, version and actions first, then its versions, forms and downloads, then the
    /// details a user chooses by, such as its description and dependencies. Packaging internals, such as excluded
    /// files and bake settings, stay in its manifest. Enabling, disabling and version changes are staged for the
    /// panel's Apply.
    /// </summary>
    /// <param name="controller">The panel's controller.</param>
    /// <param name="brick">The brick to show.</param>
    /// <param name="resolved">The brick as the workspace resolved it, or null when it is not in use.</param>
    /// <param name="text">Translates the form's words; null means English.</param>
    /// <returns>The inspection.</returns>
    public static FormInspection Brick(BricksController controller, CatalogBrick brick, ResolvedPackage? resolved,
        StudioLocalization? text = null)
    {
        text ??= new StudioLocalization();
        var manifest = Manifest(brick, resolved);
        var model = InspectorForms.Build(manifest, readOnly: true);
        var pending = controller.PendingFor(brick.Id);

        // The section title is the English source; the inspector translates it where it draws it.
        var summary = new FormSection($"Brick '{brick.DisplayName ?? brick.Id}'", manifest,
        [
            FormField.Display("Status", manifest, () => Status(brick, resolved, text)),
            FormField.Display("Version", manifest, () => Version(brick, manifest, text)),
            FormField.Display("Id", manifest, () => brick.Id),
            .. Text("Installs In", manifest, InstallsIn(controller, brick, text)),
            .. Text("Pending", manifest, pending is null ? null : PendingText(pending, text)),
            .. Text("Also Disables", manifest, string.Join(", ", controller.Pending.Where(c => c.Because == brick.Id).Select(static c => c.Id))),
            .. Text("Linked To", manifest, brick.Link),
        ])
        { Buttons = pending is null ? Actions(controller, brick, resolved, text) : PendingActions(controller, brick, text) };
        var details = new FormSection("Details", manifest,
        [
            .. Text("Description", manifest, manifest.Description),
            .. Text("Author", manifest, manifest.Author),
            .. Text("License", manifest, manifest.License),
            .. Text("Keywords", manifest, string.Join(", ", manifest.Keywords)),
            .. Text("Dependencies", manifest, string.Join(", ", manifest.Dependencies.Keys)),
            .. Text("Needed By", manifest, string.Join(", ", controller.RequiredBy(brick.Id))),
            .. Text("Origin", manifest, brick.Origin),
            .. Text("Installed At", manifest, resolved?.RootPath),
        ]);
        List<FormSection> sections = [summary];
        if (controller.PresentationFor(brick, resolved) is { } presentation)
        {
            sections.Add(new FormSection("Presentation", manifest, [FormField.Display("Presentation", manifest, () => presentation)]));
        }

        if (Versions(controller, brick, manifest, text) is { } versions)
        {
            sections.Add(versions);
        }

        sections.Add(details);
        return new FormInspection(manifest, model with { Sections = [.. sections] }, $"brick:{brick.Id}", controller.WorkspaceRoot);
    }

    // The staged version transition, with the brick it follows from when it was not chosen directly.
    static string PendingText(BrickChange change, StudioLocalization text) =>
        change.Because is null
            ? change.TransitionIn(text)
            : text.T("{0}, because it needs {1}", change.TransitionIn(text), change.Because);

    /// <summary>The title of the registry form's section of signing keys, which starts folded.</summary>
    public const string SigningTitle = "Signing Keys";

    /// <summary>
    /// The versions a registry lists, to use any one of them; the form in use and the forms published; and the copies
    /// on this machine, with the old ones removable. Null when there is nothing to show.
    /// </summary>
    static FormSection? Versions(BricksController controller, CatalogBrick brick, PackageManifest manifest,
        StudioLocalization text)
    {
        var choice = brick.Versions.Count > 0 ? new BrickVersionChoice(brick) : null;
        var unused = controller.UnusedDownloads(brick);
        var forms = PublishedForms(brick).ToList();
        var used = brick.UsedVariant is { } variant && (variant != PackageVariant.Source || forms.Count > 0)
            ? FormName(variant, text) : null;
        FormField[] fields =
        [
            .. choice is null ? [] : (FormField[])[Available(choice, text)],
            .. Text("Form", manifest, used),
            .. Text("Forms Published", manifest, string.Join(", ", forms.Select(form => FormName(form, text)))),
            .. Text("Downloads", manifest, Downloads(brick, text)),
        ];
        if (fields.Length == 0)
        {
            return null;
        }

        List<Button> buttons = [];
        if (choice is not null)
        {
            buttons.Add(Staged(controller, text.T("Use Selected Version"),
                () => controller.StageVersion(brick, choice.Picked!),
                () => choice.Picked is { } picked && !(brick.IsInstalled && picked == brick.InstalledVersion)));
        }

        if (unused.Count > 0)
        {
            buttons.Add(Action(controller,
                text.T("{0, plural, one {Remove # Old Download} other {Remove # Old Downloads}}", unused.Count),
                () => controller.RemoveUnusedDownloadsAsync(brick)));
        }

        return new FormSection("Versions", manifest, fields) { Buttons = buttons };
    }

    // The dropdown of the versions; picking one writes the choice, not the read-only manifest.
    static FormField Available(BrickVersionChoice choice, StudioLocalization text) =>
        FormField.ForAccessors("Available", typeof(string), choice, () => choice.Picked, value =>
        {
            choice.Picked = (string?)value;
            return true;
        }).ValueDropdown((BrickVersionChoice own) => own.Options(mark => text.T(mark)));

    // The forms of the version in use, or of the newest, that the registry publishes or this machine holds.
    static IEnumerable<string> PublishedForms(CatalogBrick brick)
    {
        var version = brick.IsInstalled ? brick.InstalledVersion : brick.LatestVersion;
        var listed = brick.Versions.FirstOrDefault(v => v.Version == version)?.Variants ?? [];
        var stored = brick.Downloads.Where(d => d.Version == version).Select(static d => d.Variant);
        var forms = listed.Concat(stored).Distinct(StringComparer.Ordinal)
            .OrderBy(static f => f != PackageVariant.Source).ThenBy(static f => f, StringComparer.Ordinal).ToList();
        return forms.Count > 1 || forms.Any(static f => f != PackageVariant.Source) ? forms : [];
    }

    static string FormName(string variant, StudioLocalization text) => variant switch
    {
        PackageVariant.Source => text.T("Source"),
        "bake" => text.T("Baked twin"),
        _ => text.T("Baked for {0}", variant),
    };

    static string? Downloads(CatalogBrick brick, StudioLocalization text)
    {
        if (brick.Downloads.Count == 0)
        {
            return null;
        }

        var versions = brick.Downloads.Select(static d => d.Version).Distinct(StringComparer.Ordinal)
            .OrderByDescending(static v => SemanticVersion.TryParse(v, out var parsed) ? parsed : null).ToList();
        var size = BricksController.FormatSize(brick.Downloads.Sum(BricksController.SizeOf));
        return text.T("{0} on this machine ({1}): {2}", brick.Downloads.Count, size, string.Join(", ", versions));
    }

    // Where a brick of the other scope goes when it is enabled from here.
    static string? InstallsIn(BricksController controller, CatalogBrick brick, StudioLocalization text) =>
        controller.Workspace is { } workspace && !brick.Accepts(workspace.Scope)
            ? controller.ScopeFor(brick) == BrickScope.Studio ? text.T("Studio, for every project") : text.T("The open project")
            : null;

    // A detail row only when there is something to show.
    static IEnumerable<FormField> Text(string label, PackageManifest manifest, string? value) =>
        string.IsNullOrWhiteSpace(value) ? [] : [FormField.Display(label, manifest, () => value)];

    // The version in use or on offer, and the newer one when there is an update.
    static string Version(CatalogBrick brick, PackageManifest manifest, StudioLocalization text)
    {
        var current = brick.InstalledVersion ?? manifest.Version?.ToString() ?? brick.LatestVersion ?? "";
        return brick.HasUpdate ? text.T("{0} ({1} available)", current, brick.LatestVersion) : current;
    }

    static PackageManifest Manifest(CatalogBrick brick, ResolvedPackage? resolved) =>
        resolved?.Manifest ?? brick.Manifest ?? new PackageManifest
        {
            Name = brick.Id,
            DisplayName = brick.DisplayName,
            Description = brick.Description,
            Author = brick.Author,
            Version = SemanticVersion.TryParse(brick.LatestVersion ?? "", out var version) ? version : null,
        };

    static string Status(CatalogBrick brick, ResolvedPackage? resolved, StudioLocalization text) => brick.State switch
    {
        BrickState.Enabled when resolved?.Origin == PackageOrigin.Embedded => text.T("In use, local to the project"),
        BrickState.Enabled => text.T("In use"),
        BrickState.Installed => text.T("Downloaded, not in use"),
        _ => text.T("Available"),
    };

    static IReadOnlyList<Button> Actions(BricksController controller, CatalogBrick brick, ResolvedPackage? resolved,
        StudioLocalization text) =>
    [
        .. FormActions(controller, brick, resolved, text),
        .. StandardActions(controller, brick, resolved, text),
        .. brick.Link is null ? [] : (Button[])[Action(controller, text.T("Remove Link"), () => controller.UnlinkAsync(brick.Id))],
    ];

    static IReadOnlyList<Button> FormActions(BricksController controller, CatalogBrick brick, ResolvedPackage? resolved,
        StudioLocalization text)
    {
        if (controller.Workspace is not IBrickTwinWorkspace || brick.State != BrickState.Enabled)
        {
            return [];
        }

        return resolved switch
        {
            { Origin: PackageOrigin.Registry, Manifest.BakeOf: not null } =>
                [Action(controller, text.T("Edit Source"), () => controller.SwapAsync(brick.Id, toSource: true))],
            { Origin: PackageOrigin.Embedded, Manifest: { Upstream: not null, AllowsTwins: true } } =>
                [Action(controller, text.T("Use Baked Twin"), () => controller.SwapAsync(brick.Id, toSource: false))],
            _ => [],
        };
    }

    static IReadOnlyList<Button> StandardActions(BricksController controller, CatalogBrick brick,
        ResolvedPackage? resolved, StudioLocalization text) => brick.State switch
        {
            BrickState.Available => [Staged(controller, text.T("Enable"), () => controller.Toggle(brick))],
            BrickState.Installed =>
            [
                Staged(controller, text.T("Enable"), () => controller.Toggle(brick)),
                Action(controller, text.T("Uninstall"), () => controller.UninstallAsync(brick.Id)),
            ],
            _ when resolved?.Origin == PackageOrigin.Embedded =>
            [
                .. brick.HasUpdate && resolved.Manifest.Upstream is not null
                    ? (Button[])[Action(controller, text.T("Revert And Update"), () => RevertAndUpdateAsync(controller, brick))]
                    : [],
                Action(controller, text.T("Revert To Global"), () => controller.RevertAsync(brick.Id)),
                Action(controller, text.T("Uninstall"), () => controller.UninstallAsync(brick.Id)),
            ],
            _ when controller.Workspace?.SupportsForks != true || controller.ScopeFor(brick) != controller.Scope =>
            [
                Staged(controller, text.T("Disable"), () => controller.Toggle(brick)),
                Staged(controller, text.T("Update"), () => controller.StageUpdate(brick)),
            ],
            _ =>
            [
                Staged(controller, text.T("Disable"), () => controller.Toggle(brick)),
                Staged(controller, text.T("Update"), () => controller.StageUpdate(brick)),
                Action(controller, text.T("Make Local"), () => controller.EmbedAsync(brick.Id)),
            ],
        };

    // A local copy decides its own version, so it has to go before the registry's newest one can be used.
    static async Task<bool> RevertAndUpdateAsync(BricksController controller, CatalogBrick brick)
    {
        if (!await controller.RevertAsync(brick.Id).ConfigureAwait(false))
        {
            return false;
        }

        controller.StageUpdate(brick);
        return true;
    }

    // A brick with a change waiting offers to apply every waiting change, or to drop its own.
    static IReadOnlyList<Button> PendingActions(BricksController controller, CatalogBrick brick, StudioLocalization text) =>
    [
        Action(controller,
            text.T("{0, plural, one {Apply Change} other {Apply # Changes}}", controller.Pending.Count),
            controller.ApplyPendingAsync),
        Staged(controller, text.T("Undo Change"), () => controller.Unstage(brick.Id)),
    ];

    static FormInspection? Registry(BricksController controller, StudioLocalization text)
    {
        if (controller.SelectedRegistry is not { } name)
        {
            return null;
        }

        var registry = name.Length == 0 ? new ScopedRegistry() : controller.Registries.FirstOrDefault(r => r.Name == name);
        if (registry is null)
        {
            return null;
        }

        var readOnly = name == controller.Workspace?.PublicRegistry?.Name;
        var draft = JsonSerializer.Deserialize<ScopedRegistry>(JsonSerializer.Serialize(registry, PackageJson.Options),
            PackageJson.Options)!;
        var model = InspectorForms.Build(draft, readOnly: readOnly);
        var savedName = name.Length == 0 ? null : name;
        var title = savedName is null ? "New registry" : $"Registry '{savedName}'";
        var fields = model.Sections[0].Fields;
        static bool IsSigning(FormField field) => field.Name is nameof(ScopedRegistry.Keys) or nameof(ScopedRegistry.AllowUnsigned);
        var section = new FormSection(title, draft, [.. fields.Where(field => !IsSigning(field))])
        {
            Buttons = readOnly ? [] :
            [
                Action(controller, text.T("Save"), () => controller.SaveRegistryAsync(savedName, draft)),
                .. savedName is null ? [] : (Button[])[Action(controller, text.T("Remove"), () => controller.RemoveRegistryAsync(savedName))],
            ],
        };

        // The keys are for people who run their own registry; they start folded under their own heading.
        var signing = new FormSection(SigningTitle, draft, [.. fields.Where(IsSigning)]);
        return new FormInspection(draft, model with { Sections = [section, signing] }, $"registry:{name}", controller.WorkspaceRoot);
    }

    /// <summary>Builds the project's brick settings form with explicit persistence actions.</summary>
    /// <param name="controller">The panel's controller.</param>
    /// <param name="settings">The project's brick settings.</param>
    /// <param name="text">Translates the form's words; null means English.</param>
    /// <returns>The inspection.</returns>
    public static FormInspection Settings(BricksController controller, BricksSettings settings,
        StudioLocalization? text = null)
    {
        text ??= new StudioLocalization();
        var model = InspectorForms.Build(settings);
        var project = controller.WorkspaceRoot;
        bool CanReload() => project is not null && controller.WorkspaceRoot == project && !controller.IsBusy;
        var section = new FormSection("Bricks Settings", settings, model.Sections[0].Fields)
        {
            Buttons =
            [
                Action(controller, text.T("Save"), () => controller.SaveSettingsAsync(settings)),
                new Button(text.T("Reload"), () => { if (CanReload()) { settings.Reload(); } }, CanReload),
            ],
        };
        return new FormInspection(settings, model with { Sections = [section] }, "bricks-settings", controller.WorkspaceRoot);
    }

    static Button Action(BricksController controller, string label, Func<Task<bool>> action)
    {
        var project = controller.WorkspaceRoot;
        bool Enabled() => project is not null && controller.WorkspaceRoot == project && !controller.IsBusy;
        return new Button(label, () => { if (Enabled()) { _ = action(); } }, Enabled);
    }

    // A button that stages or drops a change for the panel's Apply rather than running it.
    static Button Staged(BricksController controller, string label, Action stage, Func<bool>? allowed = null)
    {
        var project = controller.WorkspaceRoot;
        bool Enabled() => project is not null && controller.WorkspaceRoot == project && !controller.IsBusy
                           && (allowed?.Invoke() ?? true);
        return new Button(label, () => { if (Enabled()) { stage(); } }, Enabled);
    }
}
