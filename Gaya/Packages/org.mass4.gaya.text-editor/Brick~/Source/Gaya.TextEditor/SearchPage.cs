namespace Gaya.TextEditor;

/// <summary>
/// The scrolling list of the files of a search. Only the blocks in view exist, and each editor draws only the rows in
/// view, so the cost of a frame does not grow with the number of matches.
/// </summary>
/// <param name="id">The id of the scrolling node.</param>
/// <param name="preferences">The settings the editors follow.</param>
/// <param name="opener">Opens a file in its own tab, or null when the host cannot.</param>
sealed class SearchPage(string id, TextEditorPreferences preferences, ISourceOpener? opener)
{
    const int ZIndex = 50;
    const int ExtraLines = 10;
    const float LineHeight = 1.45f;

    // Rows drawn beyond the view, which show while the page scrolls until the next frame moves the blocks.
    const int Overscan = 6;

    readonly List<Block> blocks = [];
    TextEditorOptions options = TextEditorOptions.Default;
    (SearchFile File, int Line)? moved;
    SearchFile? focus;
    float rowHeight;
    float total;
    float scrolled;

    // The id the host's scope gave the scrolling node, which is not the one it was created with.
    string scrollId = string.Empty;

    /// <summary>A block in view: its place on the page and the part of its text to draw.</summary>
    readonly record struct Block(SearchFile File, float Top, float TextHeight, float From, float To,
        IReadOnlyList<Edge> Edges);

    /// <summary>A border of an excerpt with hidden lines behind it.</summary>
    readonly record struct Edge(LineExcerpt Excerpt, float Top, bool IsUpper, bool HasLine);

    static ThemeTokens Theme => ThemeTokens.Current;

    static float HeaderHeight => Theme.Scale(28f);

    static float BlockGap => Theme.Scale(Theme.Gap);

    /// <summary>Whether the editor of the next target takes the focus.</summary>
    public bool FocusTarget { get; set; }

    /// <summary>Whether an editor or a button of the page had the focus when it was last drawn.</summary>
    public bool HasFocus { get; private set; }

    /// <summary>Places the blocks; call before the build pass draws them.</summary>
    public void Prepare(Gui gui, SearchDocument search)
    {
        var fontSize = Math.Max(0f, preferences.FontSize);
        if (Math.Abs(options.FontSize - fontSize) > 0.01f || !options.HostScrolls)
        {
            options = new TextEditorOptions
            {
                FontSize = fontSize,
                HostScrolls = true,
                Glyphs = true,
                FoldMarkers = false,
                HighlightCurrentLine = false,
                LineHeight = LineHeight,
            };
        }

        rowHeight = blocks.Select(static block => block.File.State?.RowHeight ?? 0f)
            .FirstOrDefault(static height => height > 0f, rowHeight > 0f ? rowHeight
                : (fontSize > 0f ? fontSize : Theme.Text(Theme.FontSize)) * LineHeight);
        var scroll = gui.GetScrollState(scrollId);
        var view = scroll is { ViewportSize.Y: > 0f } ? scroll.ViewportSize.Y : gui.ScreenRect.H;
        var offset = scroll?.ScrollOffset.Y ?? 0f;
        if (scroll is { ViewportSize.Y: > 0f })
        {
            offset = Reveal(search, offset, view);
        }

        Place(search, offset, view);
        var clamped = Math.Clamp(offset, 0f, Math.Max(0f, total - view));
        if (Math.Abs(clamped - offset) > 0.5f)
        {
            offset = clamped;
            Place(search, offset, view);
        }

        scrolled = offset;
        if (scroll is not null)
        {
            scroll.ScrollOffset = new Vector2(0f, offset);
        }
    }

    /// <summary>Draws the page.</summary>
    /// <returns>What a click asked for, to run before the next frame; or null.</returns>
    public Action? Draw(Gui gui, SearchDocument search)
    {
        Action? action = null;
        using (gui.Node(-1, -1, id).Expand().Direction(Axis.Vertical).Enter())
        {
            scrollId = gui.ScrollY().Id;
            HasFocus = false;
            var bottom = 0f;
            foreach (var block in blocks)
            {
                Space(gui, block.Top - bottom, block.File.Path + "/space");
                bottom = block.Top + HeaderHeight + block.TextHeight;
                action = DrawBlock(gui, search, block) ?? action;
            }

            Space(gui, total - bottom, "end");
        }

        return action;
    }

    // Scrolls to the match that was selected or to the caret an editor moved, if it is out of view.
    float Reveal(SearchDocument search, float offset, float view)
    {
        var (target, center) = search.Target is { } selected ? (selected, true) : (moved.GetValueOrDefault(), false);
        if (search.Target is null && moved is null)
        {
            return offset;
        }

        if (center && FocusTarget)
        {
            focus = target.File;
        }

        (search.Target, moved, FocusTarget) = (null, null, false);
        var top = BlockGap;
        foreach (var file in search.Files)
        {
            if (ReferenceEquals(file, target.File))
            {
                break;
            }

            top += HeaderHeight + TextHeight(file) + BlockGap;
        }

        top += HeaderHeight + SearchExcerpts.RowOf(target.File.Excerpts, target.Line) * rowHeight;
        return top >= offset && top + rowHeight <= offset + view ? offset
            : center ? Math.Max(0f, top - view / 2f)
            : top < offset ? top : top + rowHeight - view;
    }

    void Place(SearchDocument search, float offset, float view)
    {
        blocks.Clear();
        var margin = Overscan * rowHeight;
        var top = BlockGap;
        foreach (var file in search.Files)
        {
            var isVisible = top < offset + view + margin
                && top + HeaderHeight + TextHeight(file) > offset - margin;
            if (isVisible && !file.IsCollapsed)
            {
                file.Load();
            }

            var height = TextHeight(file);
            if (isVisible)
            {
                var from = Math.Clamp(offset - margin - top - HeaderHeight, 0f, height);
                var to = Math.Clamp(offset + view + margin - top - HeaderHeight, from, height);
                blocks.Add(new Block(file, top, height, from, to, Edges(file, from, to)));
            }

            top += HeaderHeight + height + BlockGap;
        }

        total = top;
    }

    float TextHeight(SearchFile file) => file.IsCollapsed || (file.State is null && file.Error is not null) ? 0f
        : SearchExcerpts.Rows(file.Excerpts) * rowHeight;

    IReadOnlyList<Edge> Edges(SearchFile file, float from, float to)
    {
        if (file.State is not { } state || to <= from)
        {
            return [];
        }

        var edges = new List<Edge>();
        var row = 0;
        var lines = state.Document.Buffer.LineCount;
        foreach (var excerpt in file.Excerpts)
        {
            var rows = excerpt.Last - excerpt.First + 1;
            Add(new Edge(excerpt, row * rowHeight, IsUpper: true, HasLine: row > 0), excerpt.First > 0);
            Add(new Edge(excerpt, (row + rows - 1) * rowHeight, IsUpper: false, HasLine: false),
                excerpt.Last < lines - 1 && rows > 1);
            row += rows;
        }

        return edges;

        void Add(Edge edge, bool isNeeded)
        {
            if (isNeeded && edge.Top + rowHeight > from && edge.Top < to)
            {
                edges.Add(edge);
            }
        }
    }

    Action? DrawBlock(Gui gui, SearchDocument search, Block block)
    {
        var action = Header(gui, block.File, search.Root);
        if (block.TextHeight <= 0f)
        {
            return action;
        }

        var name = $"{id}/{block.File.Path}";
        using (gui.Node(-1, block.TextHeight, name + "/text").ExpandWidth().Direction(Axis.Vertical).Enter())
        {
            Space(gui, block.From, block.File.Path + "/above");
            if (block.File.State is not { } state || block.To <= block.From)
            {
                return action;
            }

            using (gui.Node(-1, block.To - block.From, name + "/view").ExpandWidth().Enter())
            {
                Text(gui, search, block, state, name + "/editor");
                foreach (var edge in block.Edges)
                {
                    // An absolute node does not scroll along with the block it is in.
                    if (DrawEdge(gui, name, edge, edge.Top - block.From - scrolled))
                    {
                        action = () => block.File.Extend(edge.Excerpt, edge.IsUpper ? ExtraLines : 0,
                            edge.IsUpper ? 0 : ExtraLines);
                    }
                }
            }
        }

        return action;
    }

    void Text(Gui gui, SearchDocument search, Block block, TextEditorState state, string name)
    {
        var before = (state.Document.Version, state.Document.Primary.Caret);
        state.ScrollY = block.From;
        var editor = gui.TextEditor(state, options, id: name);
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        HasFocus |= gui.HasFocus(editor.Node.Id);
        if (ReferenceEquals(focus, block.File))
        {
            focus = null;
            gui.RequestFocus(editor.Node.Id);
        }

        var caret = state.Document.Primary.Caret;
        if (before != (state.Document.Version, caret))
        {
            search.Enter(block.File);
            moved = (block.File, state.Document.Buffer.LineOf(caret));
            gui.RequestFrame();
        }

        if (Math.Abs(state.RowHeight - rowHeight) > 0.01f)
        {
            gui.RequestFrame();
        }
    }

    // The arrow in the gutter that shows more lines, and the line between two excerpts.
    bool DrawEdge(Gui gui, string name, Edge edge, float top)
    {
        var key = $"{name}/{(edge.IsUpper ? "up" : "down")}{edge.Excerpt.First}";
        if (edge.HasLine)
        {
            using (gui.Node(Size.Expand(), Theme.Scale(1f), key + "/line").Absolute(0f, top).HitTestVisible(false).Enter())
            {
                gui.SetZIndex(ZIndex);
                gui.DrawBackgroundRect(Theme.Divider);
            }
        }

        var button = gui.Node(rowHeight, rowHeight, key).Absolute(0f, top);
        button.BlockInput();
        using (button.Enter())
        {
            gui.SetZIndex(ZIndex);
            var interactable = gui.GetInteractable();
            if (gui.Pass != Pass.Pass2Render)
            {
                return false;
            }

            var (rect, isHovered) = (button.Rect, interactable.OnHover());
            var center = new Vector2(rect.X + rect.W / 2f, rect.Y + rect.H / 2f);
            var size = rect.W / 5f;
            var tip = edge.IsUpper ? -size : size;
            gui.DrawTriangle(center + new Vector2(0f, tip * 0.7f), center + new Vector2(-size, -tip * 0.5f),
                center + new Vector2(size, -tip * 0.5f), isHovered ? Theme.Ink : Theme.InkFaint);
            return interactable.OnClick();
        }
    }

    Action? Header(Gui gui, SearchFile file, string? root)
    {
        Action? action = null;
        var name = $"{id}/{file.Path}/header";
        var gap = Theme.Scale(Theme.Gap);
        using (gui.Node(-1, HeaderHeight, name).ExpandWidth().Direction(Axis.Horizontal).Gap(gap).Padding(gap, 0f)
                   .AlignContentY(0.5f).Enter())
        {
            gui.CurrentNodeScope.Set(ControlStyles.Value<ControlFieldHeight, float>(Theme.Scale(22f)));
            gui.DrawBackgroundRect(Theme.Chrome, Theme.Scale(Theme.Radius));
            var label = file.IsCollapsed ? "Expand" : "Collapse";
            if (Button(gui, ((Content)gui.ResolveIcon(file.IsCollapsed ? Icons.CaretRight : Icons.CaretDown))
                    .Labeled(label), name + "/collapse"))
            {
                action = () => file.IsCollapsed = !file.IsCollapsed;
            }

            if (file.IsDirty)
            {
                var side = Theme.Scale(7f);
                using (gui.Node(side, side, name + "/dirty").Enter())
                {
                    gui.DrawBackgroundRect(Theme.Info, side / 2f);
                }
            }

            gui.DrawText(Path.GetFileName(file.Path), Theme.Text(Theme.FontSize), Theme.Ink, centerInRect: false);
            using (gui.Node(-1, -1, name + "/folder").Expand().AlignContentY(0.5f).Enter())
            {
                gui.ClipContent();
                gui.DrawText(SourcePaths.Label(Path.GetDirectoryName(file.Path) ?? "", root),
                    Theme.Text(Theme.FontSize), Theme.InkFaint, centerInRect: false);
            }

            action = Problem(gui, file, name) ?? action;
            if (opener is not null && Button(gui, "Open File", name + "/open"))
            {
                action = () => _ = opener.OpenAsync(file.Path, file.CurrentLine());
            }
        }

        return action;
    }

    Action? Problem(Gui gui, SearchFile file, string name)
    {
        Action? action = null;
        if ((file.Source?.Conflict ?? file.Error) is not { } problem)
        {
            return null;
        }

        gui.DrawText(problem, Theme.Text(Theme.FontSizeSmall), Theme.Warning, centerInRect: false);
        if (file.Source?.Conflict is not null)
        {
            if (Button(gui, "Reload", name + "/reload"))
            {
                action = file.Reload;
            }

            if (Button(gui, "Overwrite", name + "/overwrite"))
            {
                action = () => file.Save(overwrite: true);
            }
        }

        return action;
    }

    bool Button(Gui gui, Content content, string name)
    {
        var button = gui.Button(content, classes: ["text"], id: name);
        HasFocus |= gui.HasFocus(button.Id);
        return button.Clicked;
    }

    void Space(Gui gui, float height, string name)
    {
        if (height > 0f)
        {
            using (gui.Node(-1, height, $"{id}/{name}").ExpandWidth().Enter())
            {
            }
        }
    }
}
