namespace Gaya.Plugin.Turian;

sealed partial class OutputPanel
{
    TextEditState? detailState;
    RichText? detailRich;
    long detailRichId = -1;
    string detailVisibleText = "";
    string? detailLocale;
    LogRow? detailRowSnapshot;
    long detailSnapshotId = -1;
    bool detailResetPending;

    /// <summary>
    /// The message pane under the entries list. It shows the raw message and useful structured metadata as one
    /// selectable document, with source locations linked inline. Changing entries resets its scroll and selection.
    /// </summary>
    void Detail(Gui gui)
    {
        if (gui.Pass == Pass.Pass1Build)
        {
            detailRowSnapshot = selectedIndex >= 0 && selectedIndex < rows.Count ? rows[selectedIndex] : null;
            var nextId = detailRowSnapshot?.Line.Id ?? -1;
            if (nextId != detailSnapshotId)
            {
                detailSnapshotId = nextId;
                detailResetPending = true;
                detailState = null;
            }
        }

        var size = Theme.Text(settings.TextSize + 1);
        var id = detailNodeId;

        using (gui.Node(-1, -1, id).Expand().Enter())
        {
            gui.RegisterFocusable(canReceiveFocus: true, isInteractable: true);
            if (detailResetPending && gui.GetScrollState(id) is { } scroll)
            {
                scroll.ScrollOffset = Vector2.Zero;
            }

            gui.ScrollY();
            if (detailRowSnapshot is not { } row)
            {
                detailResetPending = false;
                return;
            }

            var viewport = gui.CurrentNode.InnerRect;
            using (gui.Node().ExpandWidth().Enter())
            {
                var richText = DetailText(row);
                var result = gui.DrawRichText(richText, TextLayoutOptions.FillWidth, size, Theme.Ink,
                    settings.Monospace ? Mono(size) : null);
                _ = result.Node.ExpandWidth();
                var state = TextEditor.State(gui, $"{id}/text", detailVisibleText);
                detailState = state;
                if (detailResetPending)
                {
                    state.MoveTo(0, extend: false);
                    state.IsSelecting = false;
                }
                if (gui.Pass == Pass.Pass2Render)
                {
                    HandleDetailInput(gui, result, row, state, viewport);
                }
            }

            detailResetPending = false;
        }
    }

    /// <summary>
    /// The visible document as rich text, rebuilt only when its row or content changes. Source checks run only
    /// during that rebuild so rendering does not repeatedly probe the filesystem.
    /// </summary>
    RichText DetailText(LogRow row)
    {
        if (detailRich is not null && detailRichId == row.Id && detailLocale == localization.ActiveLocale)
        {
            return detailRich;
        }

        var visibleText = VisibleDetailText(row.Line);
        detailRichId = row.Id;
        detailLocale = localization.ActiveLocale;
        detailVisibleText = visibleText;
        var detailLinks = LogSource.Links(visibleText, settingsService.Settings?.ProjectAbsoluteDir);
        var rich = new RichText();
        var linkStyle = new TextSpanStyle { Color = Theme.Info, Decoration = TextDecoration.Underline };
        var position = 0;
        foreach (var link in detailLinks)
        {
            _ = rich.Append(visibleText[position..link.Start]);
            _ = rich.AppendLink(visibleText.Substring(link.Start, link.Length), link.Line, linkStyle);
            position = link.Start + link.Length;
        }

        _ = rich.Append(visibleText[position..]);
        return detailRich = rich;
    }

    string VisibleDetailText(LogLine line)
    {
        var translated = localization.TranslatedLog(line);
        var raw = translated ?? line.Text;
        List<string> metadata = [];
        AddLineFields(metadata, line);
        if (translated is not null && !string.Equals(translated, line.Text, StringComparison.Ordinal))
        {
            // The English message stays reachable for support and bug reports.
            metadata.Add(localization.T("Original: {0}", line.Message));
        }

        AddIfMissing(metadata, raw, line.ExceptionType);
        AddIfMissing(metadata, raw, line.ExceptionMessage);
        foreach (var frame in line.ExceptionFrames)
        {
            if (string.IsNullOrWhiteSpace(frame.File) || frame.Line <= 0
                || raw.Contains(frame.File, StringComparison.OrdinalIgnoreCase)
                    && raw.Contains(frame.Line.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
            {
                continue;
            }

            metadata.Add($"at {frame.Method}\n  {frame.File}({frame.Line}"
                + (frame.Column > 0 ? $",{frame.Column}" : "") + "): ");
        }

        return metadata.Count == 0 ? raw : $"{raw}\n\n{string.Join("\n", metadata)}";
    }

    // The category, event, timestamp, level and properties of a log line, each on its own metadata line.
    void AddLineFields(List<string> metadata, LogLine line)
    {
        if (!string.IsNullOrWhiteSpace(line.Category))
        {
            metadata.Add(localization.T("Category: {0}", line.Category));
        }

        if (line.EventId.Id != 0 || !string.IsNullOrWhiteSpace(line.EventId.Name))
        {
            metadata.Add(localization.T("Event: {0}", line.EventId.ToString()));
        }

        metadata.Add(localization.T("Timestamp: {0}", line.Timestamp.ToString("O", CultureInfo.InvariantCulture)));
        metadata.Add(localization.T("Level: {0}", localization.T(StudioEnumText.Name(line.Level))));
        foreach (var property in line.Properties)
        {
            metadata.Add($"{property.Name}: {property.Value}");
        }
    }

    static void AddIfMissing(List<string> metadata, string raw, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value) && !raw.Contains(value, StringComparison.Ordinal))
        {
            metadata.Add(value);
        }
    }

    /// <summary>
    /// A press on a link opens its file; any other press inside the pane anchors a text selection that a drag
    /// extends and a release ends; a right press opens the Copy menu. The selection is highlighted over the text.
    /// </summary>
    void HandleDetailInput(Gui gui, RichTextResult result, LogRow row, TextEditState state, Rect viewport)
    {
        if (gui.Focus.HasFocus(detailNodeId) && !menuOpen && !headerMenuOpen)
        {
            _ = HandleDetailClipboardKeys(gui);
        }

        var inner = result.Node.InnerRect;
        var origin = new Vector2(inner.X, inner.Y);
        var at = result.Layout.OffsetAt(gui.LocalMousePosition - origin);

        if (result.Clicked is { } link)
        {
            gui.RequestFocus(detailNodeId, FocusReason.Mouse);
            OpenSourceMessage(link.Target);
        }
        else if (gui.Input.IsMouseButtonPressed(MouseButton.Left) && gui.IsPointerIn(viewport))
        {
            gui.RequestFocus(detailNodeId, FocusReason.Mouse);
            state.MoveTo(at, extend: false);
            state.IsSelecting = true;
        }
        else if (state.IsSelecting && gui.Input.IsMouseButtonDown(MouseButton.Left))
        {
            state.MoveTo(at, extend: true);
        }
        else if (state.IsSelecting)
        {
            state.IsSelecting = false;
        }

        if (gui.Input.IsMouseButtonPressed(MouseButton.Right) && gui.IsPointerIn(viewport))
        {
            OpenMenu(gui, row.Line, state.HasSelection ? state.SelectedText : row.Line.Text);
        }

        if (!state.HasSelection)
        {
            return;
        }

        foreach (var rect in result.Layout.RangeBounds(state.SelectionStart, state.SelectionEnd))
        {
            gui.DrawRect(new Rect(origin.X + rect.X, origin.Y + rect.Y, rect.W, rect.H), Theme.Selection);
        }
    }
}
