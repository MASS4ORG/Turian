using System.Numerics;

namespace Gaya.Host;

/// <summary>
/// Every editor setting in one place, laid out the way an IDE does it: the scope tabs and the
/// categories on the left under a filter box, the chosen page's options on the right. The pages come
/// from <see cref="IEditorSettings"/> — built-in ones and whatever user code contributes — and each
/// page is drawn by reflecting over its object with <see cref="FormBuilder"/>, so contributing
/// settings costs nothing but a class.
/// </summary>
/// <remarks>
/// Edits are never staged: writing a field goes straight to the live object and the file follows a
/// moment later, which is what the rest of the settings-owning programs a user knows do.
/// </remarks>
/// <param name="settings">The registered settings pages and their storage.</param>
/// <param name="log">Receives file and form failures.</param>
/// <param name="localization">Translates the panel's strings; null leaves them in English.</param>
/// <param name="themes">The looks, themes and icon themes available through the appearance dropdowns.</param>
/// <param name="fieldEditors">The custom editors plugins registered for members; null draws every member generically.</param>
/// <param name="browseThemes">
/// Opens the installable bricks of a category, such as <see cref="ThemeCategories.Look"/>; without it the Browse
/// buttons are hidden.
/// </param>
sealed partial class SettingsPanel(IEditorSettings settings, ILogger log, IShellLocalization? localization,
    IThemeService themes, ISettingsFieldEditors? fieldEditors = null, Action<string>? browseThemes = null) : IPanel
{

    readonly TreeViewState categories = new();
    readonly Dictionary<string, FormState> forms = [];

    string filter = "";
    string? selectedId;
    string? frameSelectedId;
    SettingsScope scope = SettingsScope.User;
    SettingsScope? pendingScope;
    float contentWidth = 360f;
    float measuredWidth;

    static ThemeTokens Theme => ThemeTokens.Current;

    bool revertMenuOpen;
    Vector2 revertMenuAt;
    Action? revertMenu;

    string T(string source) => localization?.T(source) ?? source;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        // The empty-scope message uses the content width measured in the previous render pass.
        if (gui.Pass == Pass.Pass1Build)
        {
            contentWidth = measuredWidth;
        }

        if (!Tabs().Contains(scope))
        {
            scope = SettingsScope.User;
        }

        var pages = Visible(gui.Pass);
        if (selectedId is null || pages.All(page => !SameCategory(page, selectedId)))
        {
            Select(pages.FirstOrDefault() is { } first ? TopLevel(first) : null);
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            frameSelectedId = selectedId;
        }

        using (gui.Node().Expand().Direction(Axis.Vertical).Enter())
        {
            ScopeTabs(gui);

            using (gui.Node().Expand().Direction(Axis.Horizontal).Gap(Theme.Gap).Enter())
            {
                using (gui.Node(Theme.FieldWidth).ExpandHeight().Direction(Axis.Vertical)
                           .Gap(4f).Padding(6f).Enter())
                {
                    Categories(gui, pages);
                }

                using (gui.Node().Expand().Direction(Axis.Vertical).Gap(Theme.Spacing / 2f)
                           .Padding(Theme.Padding * 2f, Theme.Padding * 2f).Enter())
                {
                    gui.ScrollY();
                    Category(gui, pages);
                }
            }

            gui.CascadeMenu(ref revertMenuOpen, revertMenuAt, menu => menu.Item(T("Revert"), () => revertMenu?.Invoke()));
        }

        if (pendingScope is { } nextScope)
        {
            scope = nextScope;
            pendingScope = null;
        }
    }

    /// <summary>
    /// The scopes as tabs: what the user carries between projects, what belongs to the open one, and
    /// — once a page lives there — the machine-wide defaults and the user's own values for one
    /// project. The active tab is underlined rather than filled, the way an IDE marks it.
    /// </summary>
    void ScopeTabs(Gui gui)
    {
        var height = Theme.HeaderHeight + Theme.Spacing;

        using (gui.Node(-1, height, "settings/scopes").ExpandWidth().Direction(Axis.Horizontal).Enter())
        {
            gui.DrawBackgroundRect(Theme.Chrome);

            foreach (var tab in Tabs())
            {
                ScopeTab(gui, tab, T(ScopeLabel(tab)), height);
            }
        }
    }

    /// <summary>Global always; Workspace and Personal Workspace once the open project has a file for them.</summary>
    IEnumerable<SettingsScope> Tabs() =>
        new[] { SettingsScope.User, SettingsScope.Workspace, SettingsScope.Personal }
            .Where(tab => tab == SettingsScope.User || settings.PathFor(tab).Length > 0);

    void ScopeTab(Gui gui, SettingsScope target, string label, float height)
    {
        var selected = scope == target;

        using (gui.Node(Theme.FieldWidth, height, $"settings/scope/{target}")
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();

            if (gui.Pass == Pass.Pass2Render)
            {
                if (hot && !selected)
                {
                    gui.DrawBackgroundRect(Theme.Hover);
                }

                if (selected)
                {
                    var rect = gui.CurrentNode.Rect;
                    gui.DrawRect(new Rect(rect.X, rect.Y + rect.H - 2f, rect.W, 2f), Theme.Accent);
                }

                if (hot && interactable.OnClick() && !selected)
                {
                    pendingScope = target;
                }
            }

            gui.DrawText(label, color: selected ? Theme.Ink : Theme.InkDim);
        }
    }

    /// <summary>The filter box, the file this scope is stored in, and the category tree under them.</summary>
    void Categories(Gui gui, IReadOnlyList<SettingsPageDescriptor> pages)
    {
        var rowHeight = Theme.RowHeight + Theme.Spacing;

        gui.TextInput(ref filter, placeholder: T("Search settings"),
            id: "settings/filter").ExpandWidth().Height(rowHeight).Padding(5);

        using (gui.Node(-1, rowHeight, "settings/openJson").ExpandWidth().AlignContentY(0.5f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hot = interactable.OnHover();

            if (gui.Pass == Pass.Pass2Render && hot)
            {
                gui.DrawBackgroundRect(Theme.Hover, 3f);
            }

            gui.DrawText(T("Open settings.json"), Theme.FontSizeSmall, hot ? Theme.Ink : Theme.InkDim,
                centerInRect: false);

            if (gui.Pass == Pass.Pass2Render && hot && interactable.OnClick())
            {
                OpenJson();
            }
        }

        gui.TreeView(categories, Rows(pages), OnCategoryClick);
    }

    /// <summary>Lists each top-level category once; nested sections are rendered with their options.</summary>
    IReadOnlyList<TreeItem> Rows(IReadOnlyList<SettingsPageDescriptor> pages) =>
        [.. pages.Select(TopLevel).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(category => new TreeItem(category, T(category), 0, Tag: category))];

    static string TopLevel(SettingsPageDescriptor page) => Segments(page.Path)[0];

    static bool SameCategory(SettingsPageDescriptor page, string? category) =>
        string.Equals(TopLevel(page), category, StringComparison.OrdinalIgnoreCase);

    void OnCategoryClick(TreeViewEvent clicked)
    {
        if (clicked.Item.Tag is string category)
        {
            Select(category);
        }
    }

    /// <summary>Selects a category, keeping the left-hand highlight on the same row.</summary>
    void Select(string? category)
    {
        selectedId = category;
        categories.SelectedId = category;
    }

    /// <summary>Shows the category's own options and all nested sections in a single scrolling panel.</summary>
    void Category(Gui gui, IReadOnlyList<SettingsPageDescriptor> pages)
    {
        if (gui.Pass == Pass.Pass2Render)
        {
            measuredWidth = Math.Max(120f, gui.CurrentNode.Rect.W - (Theme.RowHeight * 2f));
        }

        if (frameSelectedId is null)
        {
            gui.DrawText(EmptyMessage(), color: Theme.InkDim, wrapWidth: contentWidth,
                centerInRect: false);
            return;
        }

        var rootDescription = pages.FirstOrDefault(page =>
            string.Equals(TopLevel(page), frameSelectedId, StringComparison.OrdinalIgnoreCase))?.Description;
        Heading(gui, frameSelectedId, frameSelectedId, 0, rootDescription);
        var headings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var page in pages.Where(page => SameCategory(page, frameSelectedId))
                     .OrderBy(page => page.Path, StringComparer.OrdinalIgnoreCase))
        {
            var segments = Segments(page.Path);
            for (var depth = 1; depth < segments.Length; depth++)
            {
                var path = string.Join('/', segments[..(depth + 1)]);
                if (headings.Add(path))
                {
                    Heading(gui, path, segments[depth], depth,
                        depth == segments.Length - 1 ? page.Description : null);
                }
            }
            Page(gui, page);
        }
    }

    void Heading(Gui gui, string path, string title, int depth, string? description = null)
    {
        using (gui.Node(-1, Theme.MenuHeight, "settings/heading/" + path)
                   .ExpandWidth().Margin(0, depth == 0 ? 0 : 8f).AlignContentY(0.5f).Enter())
        {
            gui.DrawText(T(title), depth switch
            {
                0 => Theme.FontSizeDisplay,
                1 => Theme.FontSizeTitle,
                2 => Theme.FontSizeSubtitle,
                _ => Theme.FontSizeLarge,
            }, Theme.Ink, centerInRect: false);
            if (description is { Length: > 0 })
            {
                gui.Tooltip(gui.CurrentNode, T(description), maxWidth: 320);
            }
        }
    }

    /// <summary>Renders a contributed page's description and options beneath its section heading.</summary>
    void Page(Gui gui, SettingsPageDescriptor page)
    {
        var model = Form(page, gui.Pass);
        var shown = model.Sections.SelectMany(section => section.BodyFields)
            .Where(field => MatchesFilter(page, field)).ToList();
        if (shown.Count == 0)
        {
            return;
        }

        foreach (var field in shown)
        {
            field.Label = T(Title(field));
        }

        // The label column fits the page's longest translated title, so a longer language never runs into the editors.
        var labelWidth = Math.Clamp(
            shown.Max(field => gui.MeasureTextWidth(field.Label)) + Theme.Gap * 2f,
            Theme.LabelWidth, Theme.MenuWidth);
        using (gui.Node().ExpandWidth().Enter())
        {
            SettingsStyle.ApplyFormStyle(gui, labelWidth);
            var section = new FormSection(page.Path, model.Target, shown);
            gui.FormBody(section, $"settings/{page.Id}/body", forms[page.Id].Context);
        }
    }

    /// <summary>The title a member is shown under: its setting path, or the form's label.</summary>
    static string Title(FormField field) => field.Attribute<EditorSettingAttribute>() is { Path.Length: > 0 } setting
        ? setting.Path : field.Metadata?.Label ?? field.Name;

    /// <summary>Why the right-hand side is empty.</summary>
    string EmptyMessage() =>
        filter.Length > 0 ? T("No setting matches the filter.") : T("Nothing is registered in this scope.");

    /// <summary>
    /// Wraps a page's field row: a value the selected scope overrides offers Revert on right-click, and hovering
    /// shows the description and where the value comes from. A custom editor replaces the row's own.
    /// </summary>
    void Option(Gui gui, SettingsPageDescriptor page, FormField field, string id, Action draw)
    {
        var custom = EditorOf(page, field);
        if (custom is { FullWidth: true })
        {
            CustomEditor(gui, page, field, id, custom);
            return;
        }

        var source = SourceOf(page, field);
        var modified = source == scope;
        var description = field.Attribute<EditorSettingAttribute>()?.Description ?? "";
        using (gui.Node().ExpandWidth().Enter())
        {
            if (gui.Pass == Pass.Pass2Render && modified && gui.GetInteractable().OnClick(MouseButton.Right))
            {
                revertMenu = () => Revert(page, field);
                revertMenuAt = gui.Input.MousePosition;
                revertMenuOpen = true;
            }

            gui.Tooltip(gui.CurrentNode, $"{(description.Length > 0 ? T(description) + "\n" : "")}{SourceLabel(source)}",
                maxWidth: 320);
            if (custom is null)
            {
                draw();
                return;
            }

            var rows = custom is DictionaryFieldEditor map
                ? map.RowCount(page.Id, field.Name, field.GetValue()) * (Theme.RowHeight + 4f)
                : Theme.RowHeight * custom.Rows;
            FormControls.Row(gui, field.Label, id, () => CustomEditor(gui, page, field, id, custom), modified,
                height: rows);
        }
    }

    /// <summary>
    /// The scope that decides a member's value as seen from the selected one, or <see cref="SettingsScope.None"/>
    /// for the declared default. A page without layers has only its own value, so it is modified when it differs.
    /// </summary>
    SettingsScope SourceOf(SettingsPageDescriptor page, FormField field)
    {
        if (!page.IsLayered)
        {
            return page.Defaults.TryGetValue(field.Name, out var original) && !Equals(field.GetValue(), original)
                ? scope : SettingsScope.None;
        }

        var inherited = page.Defaults.GetValueOrDefault(field.Name);
        var source = SettingsScope.None;
        foreach (var layer in page.Layers.TakeWhile(layer => layer != scope))
        {
            if (settings.TryRead(page.Id, field.Name, layer, out var value))
            {
                inherited = value;
                source = layer;
            }
        }

        // A file may hold a member at the value the levels below already give it; that overrides nothing.
        return settings.TryRead(page.Id, field.Name, scope, out var own) && !SameJson(page, field.Name, own, inherited)
            ? scope : source;
    }

    static bool SameJson(SettingsPageDescriptor page, string member, object? first, object? second)
    {
        try
        {
            var type = page.Target.GetType();
            return JsonNode.DeepEquals(StudioSettingsStore.ToNode(type, member, first),
                StudioSettingsStore.ToNode(type, member, second));
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    string SourceLabel(SettingsScope source) => source == scope ? $"{T("Overridden in")} {T(ScopeLabel(scope))}"
        : source == SettingsScope.None ? T("Default") : $"{T("Inherited from")} {T(ScopeLabel(source))}";

    void Revert(SettingsPageDescriptor page, FormField field)
    {
        if (page.IsLayered)
        {
            var change = settings.Reset(page.Id, field.Name, scope);
            if (!change.Succeeded)
            {
                log.LogWarning("Settings: {Page}.{Member}: {Error}", page.Id, field.Name, change.Error);
            }

            forms.Remove(page.Id);
            return;
        }

        if (!page.Defaults.TryGetValue(field.Name, out var original))
        {
            return;
        }

        field.SetValue(original);
        settings.NotifyChanged(page.Id);
    }

    /// <summary>
    /// The form for a page, rebuilt when the page's object is replaced — which is what a recompile
    /// does to every user-code page at once.
    /// </summary>
    FormModel Form(SettingsPageDescriptor page, Pass pass)
    {
        if (forms.TryGetValue(page.Id, out var cached) && ReferenceEquals(cached.Target, page.Target)
            && cached.Scope == scope)
        {
            if (page.IsLayered && pass == Pass.Pass1Build)
            {
                RefreshProjection(page, cached.Projection, cached.Baseline);
            }

            return cached.Model;
        }

        var pageId = page.Id;
        var projected = page.IsLayered;
        var target = projected ? Projection(page) : page.Target;
        var baseline = SettingsDefaults.Capture(target).ToDictionary(pair => pair.Key, pair => pair.Value,
            StringComparer.Ordinal);
        var model = FormBuilder.Build(target, new FormOptions
        {
            MutationNotifier = _ =>
            {
                if (projected)
                {
                    WriteProjection(page, target, baseline, forms[pageId].Model);
                }
                else
                {
                    settings.NotifyChanged(pageId);
                }
            },
            FailureReporter = ReportFailure,
        });
        if (target is AppearanceSettings appearance)
        {
            appearance.Themes = themes;
            appearance.Browse = browseThemes;
        }

        var context = new FormRenderContext
        {
            Translate = T,
            Drawers = fieldEditors?.Drawers ?? FormDrawers.Default,
            IsModified = field => ReferenceEquals(field.Target, target) && SourceOf(page, field) == scope,
            FieldDecorator = (gui, field, id, draw) =>
            {
                if (ReferenceEquals(field.Target, target))
                {
                    Option(gui, page, field, id, draw);
                }
                else
                {
                    draw();
                }
            },
        };
        forms[page.Id] = new FormState(page.Target, scope, target, baseline, model, context);
        return model;
    }

    /// <summary>A failing action is an error the user should see in the log; a failing getter or setter is noise.</summary>
    void ReportFailure(FormFailure failure)
    {
        if (failure.Kind == FormFailureKind.Action)
        {
            log.LogError(failure.Exception, "Settings: {Member} failed on {Target}", failure.Member,
                failure.Target.GetType().Name);
        }
        else
        {
            log.LogDebug(failure.Exception, "Settings: {Kind} of {Member} failed on {Target}", failure.Kind,
                failure.Member, failure.Target.GetType().Name);
        }
    }

    /// <summary>
    /// The pages of the chosen scope that the filter leaves. A page matches on its own path, and also
    /// on any option whose title or description mentions the text — searching for "speed" has to find
    /// the page holding it.
    /// </summary>
    IReadOnlyList<SettingsPageDescriptor> Visible(Pass pass)
    {
        var inScope = settings.Pages.Where(static page => !page.Hidden && page.VisibleWhen?.Invoke() != false)
            .Where(page => page.IsLayered ? page.Allows(scope) : page.Scope == scope).ToList();
        if (filter.Length == 0)
        {
            return inScope;
        }

        return [.. inScope.Where(page => Contains(page.Path) || Contains(page.Description)
            || Form(page, pass).Sections.SelectMany(section => section.BodyFields).Any(Matches))];
    }

    /// <summary>Whether one option survives the filter: a page matched by name shows all of them.</summary>
    bool MatchesFilter(SettingsPageDescriptor page, FormField field) =>
        filter.Length == 0 || Contains(page.Path) || Matches(field);

    bool Matches(FormField field)
    {
        var setting = field.Attribute<EditorSettingAttribute>();
        return Contains(field.Metadata?.Label ?? field.Name) || Contains(setting?.Path ?? "") || Contains(setting?.Description ?? "");
    }

    bool Contains(string text) => text.Contains(filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Hands the scope's file to whatever the desktop opens JSON with. Everything is written first,
    /// because a scope that has never been edited has no file yet.
    /// </summary>
    void OpenJson()
    {
        settings.Save();

        var path = settings.PathFor(scope);
        if (!File.Exists(path))
        {
            log.LogWarning("Settings: {Scope} scope has no file to open", scope);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            log.LogWarning(ex, "Settings: {Path} could not be opened", path);
        }
    }

    static string[] Segments(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return segments.Length > 0 ? segments : ["Settings"];
    }
}
