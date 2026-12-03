namespace Gaya.Plugin.Turian;

sealed partial class OutputPanel
{
    bool menuOpen;
    Vector2 menuAt;
    LogLine? contextLine;
    string contextCopy = "";

    void HandleRowInput(Gui gui, InteractableElement interaction, LogRow row, int index)
    {
        if (interaction.OnClick(MouseButton.Right))
        {
            if (!selection.Contains(row))
            {
                selection.Set(rows, index);
            }

            selectedIndex = index;
            FocusRow(gui, index);
            OpenMenu(gui, row.Line, selection.Text(rows));
        }
        if (!interaction.OnClick(out var clicks))
        {
            return;
        }

        Select(gui, index);
        FocusRow(gui, index);
        if (clicks >= 2)
        {
            OpenSource(row.Line);
        }
    }

    void FocusRow(Gui gui, int index)
    {
        if (index < rows.Count - 1)
        {
            followTail = false;
        }

        gui.RequestFocus(scrollId, FocusReason.Mouse);
        gui.RequestFrame();
    }

    /// <summary>
    /// Applies a plain click, Ctrl+click (toggle) or Shift+click (range from the anchor, added to the selection
    /// with Ctrl) to the clicked row.
    /// </summary>
    void Select(Gui gui, int index)
    {
        if (Shift(gui))
        {
            selection.Extend(rows, index, additive: Control(gui));
        }
        else if (Control(gui))
        {
            selection.Toggle(rows, index);
        }
        else
        {
            selection.Set(rows, index);
        }

        selectedIndex = selection.Contains(rows[index]) ? index : selection.LastIndex(rows);
    }

    /// <summary>
    /// Ctrl+A selects every entry; Ctrl+C copies the selected entries.
    /// </summary>
    bool HandleClipboardKeys(Gui gui)
    {
        if (!Control(gui))
        {
            return false;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.A))
        {
            selection.SelectAll(rows);
            selectedIndex = rows.Count - 1;
            return true;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.C))
        {
            gui.Input.SetClipboardText(selection.Text(rows));
            return true;
        }

        return false;
    }

    bool HandleDetailClipboardKeys(Gui gui)
    {
        if (!Control(gui))
        {
            return false;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.A))
        {
            detailState?.SelectAll();
            return true;
        }

        if (gui.Input.IsKeyPressed(KeyboardKey.C))
        {
            gui.Input.SetClipboardText(detailState is { HasSelection: true } highlighted
                ? highlighted.SelectedText
                : detailState?.Text ?? string.Empty);
            return true;
        }

        return false;
    }

    void OpenMenu(Gui gui, LogLine line, string copy)
    {
        contextLine = line;
        contextCopy = copy;
        menuAt = gui.Input.MousePosition;
        menuOpen = true;
    }

    void BuildContextMenu(FlyoutBuilder menu, Gui gui)
    {
        if (contextLine is not { } line)
        {
            return;
        }

        menu.Item(localization.T("Open"), () => OpenSource(line),
            enabled: LogSource.ResolvePath(LogSource.LocationMessage(line),
                settingsService.Settings?.ProjectAbsoluteDir) is not null);
        menu.Item(localization.T("Copy"), () => gui.Input.SetClipboardText(contextCopy));
        menu.Item(localization.T("Copy Line"), () => gui.Input.SetClipboardText(line.Text.Split('\n')[0].TrimEnd('\r')));
        menu.Item(localization.T("Copy All"), () => gui.Input.SetClipboardText(
            string.Join(Environment.NewLine, rows.Select(row => row.Line.Text))));
    }

    void OpenSource(LogLine line) => OpenSourceMessage(LogSource.LocationMessage(line));

    void OpenSourceMessage(string message)
    {
        if (LogSource.Locate(message) is { } source
            && LogSource.ResolvePath(message, settingsService.Settings?.ProjectAbsoluteDir) is { } path
            && settingsService.Settings is not null && codeOpener is not null)
        {
            _ = codeOpener.OpenAsync(path, source.Line, source.Column);
            return;
        }

        LogSource.Open(message, log, settingsService.Settings?.ProjectAbsoluteDir);
    }

    void OpenSelectedSource()
    {
        if (selectedIndex >= 0 && selectedIndex < rows.Count)
        {
            OpenSource(rows[selectedIndex].Line);
        }
    }

    static bool Control(Gui gui) =>
        gui.Input.IsKeyDown(KeyboardKey.LeftControl) || gui.Input.IsKeyDown(KeyboardKey.RightControl);

    static bool Shift(Gui gui) =>
        gui.Input.IsKeyDown(KeyboardKey.LeftShift) || gui.Input.IsKeyDown(KeyboardKey.RightShift);
}
