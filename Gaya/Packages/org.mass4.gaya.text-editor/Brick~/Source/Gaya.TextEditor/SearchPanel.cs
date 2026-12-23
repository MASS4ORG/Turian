using Modifiers = Guinevere.KeyModifiers;

namespace Gaya.TextEditor;

/// <summary>The panel of a search tab: the query with its options, the replacement, the filters and the files.</summary>
/// <param name="documents">The open documents.</param>
/// <param name="preferences">The settings the editors follow.</param>
/// <param name="opener">Opens a file in its own tab, or null when the host cannot.</param>
/// <param name="documentId">The id of the panel's document.</param>
sealed class SearchPanel(OpenTextDocuments documents, TextEditorPreferences preferences, ISourceOpener? opener,
    string documentId) : IPanel
{
    readonly string id = $"gaya.text.search/{documentId}";
    readonly SearchPage page = new($"gaya.text.search/{documentId}/page", preferences, opener);
    SearchDocument? document;
    Action? pending;
    string count = string.Empty;
    bool hasFocus;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        ArgumentNullException.ThrowIfNull(gui);

        // Both passes draw the same document, whatever happens to the tab between them.
        if (gui.Pass == Pass.Pass1Build)
        {
            CodeFont.Apply(gui.Fonts, preferences.CodeFontFamily);
            BeginFrame(gui);
        }

        using (gui.Node(-1, -1, id).Expand().Direction(Axis.Vertical).Enter())
        {
            if (document is not { } search)
            {
                return;
            }

            hasFocus = false;
            Bar(gui, search);
            if (page.Draw(gui, search) is { } action)
            {
                Later(gui, action);
            }

            Keys(gui, search);
        }
    }

    // What a click asked for runs here, between the two passes of two frames, never in the middle of drawing.
    void BeginFrame(Gui gui)
    {
        var action = pending;
        pending = null;
        action?.Invoke();

        document = documents.FindSearch(documentId) is { IsDisposed: false } open ? open : null;
        if (document is null)
        {
            return;
        }

        document.Update();
        if (document.IsWaiting)
        {
            gui.RequestFrameIn(0.05);
        }

        page.Prepare(gui, document);
        count = Count(document);
    }

    // Shows nothing until there is an answer.
    static string Count(SearchDocument search)
    {
        var total = search.Total;
        return total > 0 || search.Files.Count > 0
            ? $"{search.CurrentIndex()}/{total}{(search.IsCut ? "+" : string.Empty)}"
            : search.IsWaiting || search.Shown is null or { Text.Length: 0 } || search.Message is not null
                ? string.Empty : "No results";
    }

    void Bar(Gui gui, SearchDocument search)
    {
        var theme = ThemeTokens.Current;
        var gap = theme.Scale(theme.Gap);
        using (gui.Node(Size.Expand(), Size.FitContent(), id + "/bar").Direction(Axis.Vertical).Gap(gap)
                   .Padding(gap).Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(theme.Scale(24f)));
            QueryRow(gui, search);
            if (search.ShowsReplace)
            {
                ReplaceRow(gui, search);
            }

            if (search.ShowsFilters)
            {
                FilterRow(gui, search);
            }

            if (search.Message is { } message)
            {
                DocumentBanners.Banner(gui, StatusKind.Error, message, "search");
            }
        }
    }

    void QueryRow(Gui gui, SearchDocument search)
    {
        var theme = ThemeTokens.Current;
        using var row = Row(gui, "query");
        var query = search.Query;
        var collapsed = search.Files.Count > 0 && search.Files.All(static file => file.IsCollapsed);
        Button(gui, gui.ResolveIcon(collapsed ? Icons.CaretRight : Icons.CaretDown), "collapse",
            collapsed ? "Expand all" : "Collapse all", () =>
            {
                foreach (var file in search.Files)
                {
                    file.IsCollapsed = !collapsed;
                }
            }, enabled: search.Files.Count > 0);

        var text = query.Text;
        var field = gui.TextInput(ref text, "Search in files", grabFocus: search.FocusRequested, id: id + "/query/input");
        Stretch(gui, field);
        if (gui.Pass == Pass.Pass2Render)
        {
            search.FocusRequested = false;
            if (text != query.Text)
            {
                Later(gui, () => search.Query = search.Query with { Text = text });
            }
            else if (field.Submitted)
            {
                var forward = !gui.Input.IsKeyDown(KeyboardKey.LeftShift) && !gui.Input.IsKeyDown(KeyboardKey.RightShift);
                Later(gui, () => Submit(search, forward));
            }
        }

        Button(gui, "Aa", "case", "Match case",
            () => search.Query = search.Query with { MatchCase = !query.MatchCase }, query.MatchCase);
        Button(gui, "wd", "word", "Match whole words",
            () => search.Query = search.Query with { WholeWord = !query.WholeWord }, query.WholeWord);
        Button(gui, ".*", "regex", "Use a regular expression",
            () => search.Query = search.Query with { UseRegex = !query.UseRegex }, query.UseRegex);
        Button(gui, gui.ResolveIcon(Icons.Filter), "filters", "Filter files",
            () => search.ShowsFilters = !search.ShowsFilters, search.ShowsFilters);
        Button(gui, gui.ResolveIcon(Icons.Replace), "replace", "Replace",
            () => search.ShowsReplace = !search.ShowsReplace, search.ShowsReplace);
        Button(gui, "<", "previous", "Previous match (Shift+F3)", () => Go(search, false), enabled: search.Total > 0);
        Button(gui, ">", "next", "Next match (F3)", () => Go(search, true), enabled: search.Total > 0);
        using (gui.Node(Size.FitContent(), Size.FitContent(), id + "/count").Enter())
        {
            gui.DrawText(count, theme.Text(theme.FontSize), theme.InkDim, centerInRect: false);
        }
    }

    void ReplaceRow(Gui gui, SearchDocument search)
    {
        using var row = Row(gui, "replacement");
        var text = search.Replacement;
        var field = gui.TextInput(ref text, "Replace in files", id: id + "/replacement/input");
        Stretch(gui, field);
        if (gui.Pass == Pass.Pass2Render)
        {
            search.Replacement = text;
            if (field.Submitted)
            {
                Later(gui, search.ReplaceNext);
            }
        }

        Button(gui, "Replace", "replace-next", "Replace the selected match and go to the next one", search.ReplaceNext,
            enabled: search.CanReplace);
        Button(gui, "Replace All", "replace-all", "Replace every match in every file", search.ReplaceAll,
            enabled: search.CanReplace);
    }

    void FilterRow(Gui gui, SearchDocument search)
    {
        using var row = Row(gui, "filters");
        var (include, exclude) = (search.Query.Include, search.Query.Exclude);
        Stretch(gui, gui.TextInput(ref include, "Include: src/**/*.cs, *.md", id: id + "/filters/include"));
        Stretch(gui, gui.TextInput(ref exclude, "Exclude: vendor, *.lock", id: id + "/filters/exclude"));
        if (gui.Pass == Pass.Pass2Render && (include != search.Query.Include || exclude != search.Query.Exclude))
        {
            Later(gui, () => search.Query = search.Query with { Include = include, Exclude = exclude });
        }
    }

    void Stretch(Gui gui, LayoutNode field)
    {
        field.Width(Size.Expand());
        hasFocus |= gui.HasFocus(field.Id);
    }

    IDisposable Row(Gui gui, string name) =>
        gui.Node(Size.Expand(), Size.FitContent(), $"{id}/{name}").Direction(Axis.Horizontal)
            .Gap(ThemeTokens.Current.Scale(ThemeTokens.Current.Gap / 2f)).AlignContentY(0.5f).Enter();

    void Button(Gui gui, Content content, string name, string label, Action action, bool isOn = false,
        bool enabled = true)
    {
        var button = gui.Button(content.Labeled(label), enabled, [isOn ? "primary" : "text"], $"{id}/{name}");
        gui.Tooltip(button, label);
        hasFocus |= gui.HasFocus(button.Id);
        if (button.Clicked)
        {
            Later(gui, action);
        }
    }

    void Keys(Gui gui, SearchDocument search)
    {
        if (gui.Pass == Pass.Pass2Render && gui.Input.IsKeyPressed(KeyboardKey.F3)
            && (hasFocus || page.HasFocus || !gui.Focus.HasAnyFocus))
        {
            var forward = (KeyChord.Held(gui.Input) & Modifiers.Shift) == 0;
            Later(gui, () => Go(search, forward));
        }
    }

    // Enter searches for a query that was not looked for yet and else goes through its matches.
    void Submit(SearchDocument search, bool forward)
    {
        if (search.Shown != search.Query)
        {
            search.Start();
        }
        else
        {
            search.Go(forward);
        }
    }

    // The caret goes along, so that typing edits the match in view rather than one that scrolled away.
    void Go(SearchDocument search, bool forward)
    {
        page.FocusTarget = page.HasFocus;
        search.Go(forward);
    }

    void Later(Gui gui, Action action)
    {
        pending = action;
        gui.RequestFrame();
    }
}
