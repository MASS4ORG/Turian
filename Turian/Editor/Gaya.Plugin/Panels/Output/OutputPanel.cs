namespace Gaya.Plugin.Turian;

/// <summary>
/// The console: the tail of the log buffer under a toolbar. A filter box narrows the
/// messages, independent severity toggles control visibility, a Collapse toggle merges consecutive
/// duplicates behind a count badge, and the list follows the tail as long as it is pinned to the
/// bottom. Each entry carries an icon for its severity. The entries list and its message detail sit above
/// and below a drag divider, the detail always visible even with nothing selected. Click, Ctrl+click and
/// Shift+click select entries, Ctrl+C or the context menu's Copy puts the whole text of every selected
/// entry on the clipboard, and a double click jumps to the source. The detail shows the whole message — the
/// stack traces the list only shows a line or two of — wrapped and scrollable, with each frame that names a
/// project file as a link; a drag highlights a run for Ctrl+C. The preferences, Studio messages among
/// them, live in the … menu on the tab strip.
/// </summary>
sealed partial class OutputPanel(
    ILogger log,
    OutputPanelSettings settings,
    OutputLogBridge bridge,
    SettingsService settingsService,
    IFocusTracker focusTracker,
    StudioLocalization localization,
    OutputRevealService? requests = null,
    FileDialogChrome? fileDialogs = null,
    ISourceOpener? sourceOpener = null) : IPanel
{
    const string scrollId = "gaya.turian.output/log";
    const string detailNodeId = "gaya.turian.output/detail";
    const string headerId = "gaya.turian.output/header";
    const string splitId = "gaya.turian.output/split";
    const string filterId = "gaya.turian.output/filter";
    const string clearId = "gaya.turian.output/clear";
    const string toggleId = "gaya.turian.output/toggle";
    const string rowPrefix = "gaya.turian.output/row/";
    const float defaultSplit = 0.68f;

    string filter = "";
    bool collapse;
    bool showErrors = true;
    bool showWarnings = true;
    bool showLog = log.IsEnabled(LogLevel.Debug);
    bool showInformation = true;

    readonly LogSelection selection = new();
    int selectedIndex = -1;
    bool followTail = true;
    float priorTailBottom;
    float split = defaultSplit;
    long lastGeneration;

    Font? monoFont;
    float monoSize;

    // One delegate for the panel's life, so projection options compare equal until the language itself changes.
    readonly Func<LogLine, string?> translateLog = localization.TranslatedLog;

    IReadOnlyList<LogRow> rows = [];
    LogCounts counts;
    readonly LogProjection projection = new();
    long cursor;
    long clearVersion = -1;
    long projectionFirst;
    long dropped;
    LogLine? revealing;
    bool scrollToSelected;

    static ThemeTokens Theme => ThemeTokens.Current;

    // The panel's own text size, proportional to the appearance text size like the rest of the interface.
    float LogSize => settings.TextSize * Theme.FontSize / ThemeTokens.Default.FontSize;

    /// <inheritdoc />
    public void Render(Gui gui)
    {
        if (bridge.Generation != lastGeneration)
        {
            lastGeneration = bridge.Generation;
            ClearSelection();
            followTail = true;
        }

        if (gui.Pass == Pass.Pass1Build)
        {
            if (requests?.Take() is { } wanted)
            {
                PrepareReveal(wanted);
            }

            UpdateProjection(gui);
        }

        Navigate(gui);

        using (gui.Node().Expand().Direction(Axis.Vertical).Gap(4f).Padding(6f, 4f).Enter())
        {
            Header(gui);

            using (gui.Node(-1, -1, splitId).Expand().Direction(Axis.Vertical).Enter())
            {
                Rect above;
                using (gui.Node().ExpandWidth().ExpandHeight(split).Enter())
                {
                    above = gui.CurrentNode.Rect;
                    Entries(gui);
                }

                gui.Splitter(ref split, Axis.Vertical, min: 0.25f).Height(Theme.Gap);

                Rect below;
                using (gui.Node().ExpandWidth().ExpandHeight(1f - split).Enter())
                {
                    below = gui.CurrentNode.Rect;
                    Detail(gui);
                }

                DrawDivider(gui, above, below);
            }
        }
        gui.CascadeMenu(ref menuOpen, menuAt, menu => BuildContextMenu(menu, gui));
    }

    /// <summary>
    /// Paints the strip between the list and the detail as a draggable divider: a window-colored track with a
    /// centered grip, the same thickness as the dividers between docked panels.
    /// </summary>
    static void DrawDivider(Gui gui, Rect above, Rect below)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        var top = above.Y + above.H;
        var track = new Rect(above.X, top, above.W, below.Y - top);
        if (track.H <= 0f)
        {
            return;
        }

        gui.DrawRect(track, Theme.Background);
        var grip = new Vector2(Theme.RowHeight + Theme.Gap, Theme.Spacing / 2f);
        gui.DrawRect(new Rect(track.X + (track.W - grip.X) / 2f, track.Y + (track.H - grip.Y) / 2f, grip.X, grip.Y),
            Theme.InkFaint);
    }

    void ClearSelection()
    {
        selection.Clear();
        selectedIndex = -1;
    }

    /// <summary>
    /// The single-row toolbar contains the filter, severity group and clear action.
    /// </summary>
    void Header(Gui gui)
    {
        var height = Theme.RowHeight + Theme.Spacing;

        using (gui.Node(-1, height, $"{headerId}/filters").ExpandWidth().Direction(Axis.Horizontal).Gap(6f).AlignContentY(0.5f)
                   .Enter())
        {
            gui.CurrentNodeScope.Set(new ILayoutNodeScopeValue[]
            {
                ControlStyles.Value<ControlCompactHeight, float>(Theme.RowHeight),
                ControlStyles.Value<ControlSpacing, float>(Theme.Spacing),
                ControlStyles.Value<ControlFieldHeight, float>(height),
            });
            gui.Toggle(ref collapse, localization.T("Collapse"), id: $"{headerId}/collapse");
            gui.TextInput(ref filter, placeholder: localization.T("Search (category:, source:)"),
                id: filterId).ExpandWidth().Height(height).Padding(5);

            if (dropped > 0)
            {
                gui.DrawText(localization.T("Dropped: {0}", dropped), Theme.FontSizeSmall, Theme.InkDim);
            }

            SeverityGroup(gui, height);

            if (gui.Button(localization.T("Clear"), id: clearId).Width(Theme.LabelWidth).Height(height).Clicked)
            {
                LogBuffer.Clear();
                ClearSelection();
                followTail = true;
            }
        }
    }

    void Entries(Gui gui)
    {
        using (gui.Node(-1, -1, scrollId).Expand().Enter())
        {
            gui.RegisterFocusable(claimsArrowKeys: true);
            if (gui.Focus.HasFocus(scrollId) && gui.Pass == Pass.Pass2Render)
            {
                gui.DrawRectBorder(gui.CurrentNode.Rect, Theme.AccentFill);
            }

            if (gui.Pass == Pass.Pass1Build)
            {
                if (selectedIndex >= rows.Count || selectedIndex >= 0 && !selection.Contains(rows[selectedIndex]))
                {
                    selectedIndex = selection.LastIndex(rows);
                }

                SelectRevealed();
                PlanViewport(gui);
            }

            gui.ScrollY();

            ViewportRows(gui);

            if (gui.Pass == Pass.Pass2Render)
            {
                FollowTail(gui);
                if (scrollToSelected && selectedIndex >= 0)
                {
                    RevealRow(gui, selectedIndex);
                }

                scrollToSelected = false;
            }
        }
    }

    /// <summary>
    /// Keyboard driving of the entries list. Fires only once the Output panel holds the studio focus
    /// and no text field is editing (the filter box), so typing in the filter cannot walk the
    /// selection. Up/Down move by one row, Page up/down by a viewport, Home/End jump to the start or
    /// the newest message, and the selected row is scrolled into view. Selecting the newest message
    /// re-engages the tail-follower; moving away from it disengages it, exactly like dragging the
    /// scrollbar does.
    /// </summary>
    void Navigate(Gui gui)
    {
        if (gui.Pass != Pass.Pass2Render)
        {
            return;
        }

        if (focusTracker.ActivePanelId != GayaPlugin.OutputPanelId)
        {
            return;
        }

        if (gui.Focus.HasAnyFocus && !gui.Focus.HasFocus(scrollId) || menuOpen || headerMenuOpen)
        {
            return;
        }

        if (rows.Count == 0)
        {
            return;
        }

        if (HandleClipboardKeys(gui))
        {
            return;
        }

        if (gui.Input.IsEnterPressed())
        {
            OpenSelectedSource();
            return;
        }

        if (NavigationStep(gui, Math.Max(1, PageSize(gui))) is { } step)
        {
            MoveSelection(step, gui);
        }
    }

    // The selection step a navigation key pressed this frame asks for; null when none was pressed.
    static int? NavigationStep(Gui gui, int page)
    {
        (KeyboardKey Key, int Step)[] keys =
        [
            (KeyboardKey.Up, -1),
            (KeyboardKey.Down, 1),
            (KeyboardKey.PageUp, -page),
            (KeyboardKey.PageDown, page),
            (KeyboardKey.Home, int.MinValue),
            (KeyboardKey.End, int.MaxValue),
        ];
        foreach (var (key, step) in keys)
        {
            if (gui.Input.IsKeyPressed(key))
            {
                return step;
            }
        }

        return null;
    }

    /// <summary>
    /// Moves the selected row by <paramref name="delta"/> rows, or to the first/last row for the
    /// sentinel values, clamping to the list, then scrolls it into view.
    /// </summary>
    void MoveSelection(int delta, Gui gui)
    {
        var target = TargetRow(selectedIndex, delta, rows.Count);
        if (target == selectedIndex)
        {
            return;
        }

        if (Shift(gui))
        {
            selection.Extend(rows, target, additive: false);
        }
        else
        {
            selection.Set(rows, target);
        }

        selectedIndex = target;
        followTail = false;
        RevealRow(gui, selectedIndex);
    }

    // The row a move lands on: the first or last row for the sentinel deltas, else the clamped step from the selection.
    static int TargetRow(int selected, int delta, int count)
    {
        var start = selected < 0 ? (delta > 0 ? -1 : 0) : selected;
        return delta switch
        {
            int.MinValue => 0,
            int.MaxValue => count - 1,
            _ => Math.Clamp(start + delta, 0, count - 1),
        };
    }

    /// <summary>Scrolls the selected row into view, keeping a little breathing room at each edge.</summary>
    void RevealRow(Gui gui, int index)
    {
        var scroll = gui.GetScrollState(scrollId);
        if (scroll is null)
        {
            return;
        }

        var top = Offset(index);

        var bottom = top + RowHeight(rows[index]);
        var offset = scroll.ScrollOffset.Y;

        if (top < offset)
        {
            offset = MathF.Max(0f, top - 4f);
        }
        else if (bottom > offset + scroll.ViewportSize.Y)
        {
            offset = bottom - scroll.ViewportSize.Y + 4f;
        }
        else
        {
            return;
        }

        gui.ScrollBy(scrollId, new Vector2(0f, offset - scroll.ScrollOffset.Y));
        gui.RequestFrame();
    }

    /// <summary>The line's text in the Studio language when it has a translation, else its stored English text.</summary>
    string Shown(LogLine line) => localization.TranslatedLog(line) ?? line.Text;

    /// <summary>The height one list entry occupies: its timestamp/text block, clamped to the minimum row.</summary>
    float RowHeight(LogRow row)
    {
        var size = LogSize;
        var shownLines = 1;
        var lineLimit = Math.Max(1, settings.EntryLines);
        foreach (var character in Shown(row.Line))
        {
            if (shownLines >= lineLimit)
            {
                break;
            }

            if (character == '\n')
            {
                shownLines++;
            }
        }
        return Math.Max(Theme.RowHeight, size * 1.2f * shownLines);
    }

    /// <summary>How many rows a full page of the list shows, for Page up/down.</summary>
    int PageSize(Gui gui)
    {
        var scroll = gui.GetScrollState(scrollId);
        if (scroll is null)
        {
            return 1;
        }

        var row = rows[Math.Clamp(selectedIndex < 0 ? 0 : selectedIndex, 0, rows.Count - 1)];
        return Math.Max(1, (int)(scroll.ViewportSize.Y / Math.Max(1f, RowHeight(row))));
    }

    void Row(Gui gui, LogRow row, int index)
    {
        var size = LogSize;
        var text = LogView.FirstLines(Shown(row.Line), Math.Max(1, settings.EntryLines));
        var shownLines = text.Count(character => character == '\n') + 1;
        var lineHeight = size * 1.2f;
        var height = Math.Max(Theme.RowHeight, lineHeight * shownLines);
        var font = settings.Monospace ? Mono(size) : null;
        var id = $"{rowPrefix}{row.Id}";

        using (gui.Node(-1, height, id).ExpandWidth().Direction(Axis.Horizontal).Gap(6f).AlignContentY(0f).Enter())
        {
            var interactable = gui.GetInteractable();
            var hovered = interactable.OnHover();
            if (selection.Contains(row))
            {
                gui.DrawBackgroundRect(Theme.AccentFill, 2f);
            }
            else if (hovered)
            {
                gui.DrawBackgroundRect(Theme.Hover, 2f);
            }

            using (gui.Node(-1, height).ExpandWidth().Direction(Axis.Horizontal).Gap(6f).AlignContentY(0f).Enter())
            {
                _ = gui.ThemedIcon(LevelIcon(row.Line.Level), size + 3f);

                if (settings.ShowTimestamp)
                {
                    gui.DrawText(
                        row.Line.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                        size, Theme.InkFaint, font);
                }

                using (gui.Node(-1, height).ExpandWidth().Direction(Axis.Vertical).Enter())
                {
                    foreach (var line in text.Split('\n'))
                    {
                        using (gui.Node(-1, lineHeight).ExpandWidth().AlignContentX(0f).Enter())
                        {
                            gui.DrawText(line, size, TextColor(row.Line.Level), font);
                        }
                    }
                }
            }

            if (row.Count > 1)
            {
                CountBadge(gui, row.Count, height);
            }

            if (gui.Pass == Pass.Pass2Render && hovered)
            {
                HandleRowInput(gui, interactable, row, index);
            }
        }
    }

    /// <summary>The number of duplicates a collapsed row stands for, in a small badge over the right edge.</summary>
    static void CountBadge(Gui gui, int count, float height)
    {
        using (gui.Node(Theme.RowHeight, Math.Max(Theme.Gap * 2f, height - Theme.Spacing))
                   .AlignContentX(0.5f).AlignContentY(0.5f).Enter())
        {
            if (gui.Pass == Pass.Pass2Render)
            {
                gui.DrawBackgroundRect(Theme.Chrome, 3f);
            }

            gui.DrawText(count.ToString(CultureInfo.InvariantCulture), Theme.FontSizeTiny, Theme.InkDim);
        }
    }

    /// <summary>
    /// Keeps the list pinned to the newest message as long as it was following the tail: new rows grow
    /// the content, and the following view re-anchors at the bottom. The moment the offset is dragged
    /// above the bottom the tail is lost, and it only comes back once the user scrolls down again.
    /// </summary>
    void FollowTail(Gui gui)
    {
        var state = gui.GetScrollState(scrollId);
        if (state is null)
        {
            return;
        }

        var max = state.MaxScroll.Y;
        if (MathF.Abs(state.ScrollOffset.Y - plannedOffset) > 0.5f)
        {
            gui.RequestFrame();
            if (state.ScrollOffset.Y < plannedOffset - 0.5f)
            {
                followTail = false;
            }
        }
        var atBottom = MathF.Abs(max) < float.Epsilon
            || MathF.Abs(state.ScrollOffset.Y - max) < 1f;

        if (!atBottom && state.ScrollOffset.Y < priorTailBottom - 1f)
        {
            followTail = false;
        }
        else if (atBottom && settings.AutoFollow)
        {
            followTail = true;
        }

        if (followTail && settings.AutoFollow)
        {
            var before = state.ScrollOffset.Y;
            gui.ScrollToBottom(scrollId);
            if (MathF.Abs(before - state.ScrollOffset.Y) > 0.5f)
            {
                gui.RequestFrame();
            }
        }

        priorTailBottom = max;
    }

    /// <summary>The monospaced font for drawing, reused until the size changes.</summary>
    Font Mono(float size)
    {
        if (monoFont is null || MathF.Abs(size - monoSize) > float.Epsilon)
        {
            monoFont?.Dispose();
            monoFont = Font.FromFamilyName("monospace", size);
            monoSize = size;
        }

        return monoFont;
    }

    /// <summary>The icon that marks an entry's severity in the list.</summary>
    internal static string LevelIcon(LogLevel level) => level switch
    {
        LogLevel.Critical or LogLevel.Error => Icons.LogError,
        LogLevel.Warning => Icons.LogWarning,
        LogLevel.Debug or LogLevel.Trace => Icons.LogDebug,
        _ => Icons.LogInfo,
    };

    static GuiColor TextColor(LogLevel level) =>
        level is LogLevel.Debug or LogLevel.Trace ? Theme.InkDim : Theme.Ink;
}
